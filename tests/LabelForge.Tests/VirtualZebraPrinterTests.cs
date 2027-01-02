using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using LabelForge.Core.Io;
using LabelForge.Core.Printing;
using Xunit;

namespace LabelForge.Tests;

public class VirtualZebraPrinterTests
{
    [Fact]
    public async Task CapturesSingleMultiBlockSequentialJobsAndAnswersStatusAndIdentity()
    {
        using var printer = new VirtualZebraPrinter();
        var captured = new ConcurrentQueue<CapturedPrintJob>();
        using var arrived = new SemaphoreSlim(0);

        printer.JobCaptured += (_, job) =>
        {
            captured.Enqueue(job);
            arrived.Release();
        };

        printer.Start(port: 0, allowLan: false);
        Assert.True(printer.IsListening);
        Assert.True(printer.BoundPort > 0);

        // 1. ~HI query alone produces identity and does not create a spurious capture.
        PrinterIdentity id = await RawNetworkPrinter.QueryIdentityAsync("127.0.0.1", printer.BoundPort);
        Assert.Equal("LabelForge-Virtual", id.Model);
        Assert.Equal(8, id.Dpmm);

        // 2. Single label sent with ~HS status before and after (real SendWithStatusAsync flow).
        const string job1 = "^XA^PW800^LL480^FO20,20^A0N,30,30^FDJob 1^FS^XZ";
        NetworkPrintResult sendResult = await RawNetworkPrinter.SendWithStatusAsync("127.0.0.1", printer.BoundPort, job1);
        Assert.Equal(PrintDelivery.Sent, sendResult.Delivery);
        Assert.True(sendResult.Before?.IsReady);
        Assert.True(sendResult.After?.IsReady);
        Assert.True(await arrived.WaitAsync(TimeSpan.FromSeconds(5)));

        // 3. Multiple ^XA blocks in one connection.
        const string job2 = "^XA^FO20,20^A0N,30,30^FDBlock A^FS^XZ\n^XA^FO20,20^A0N,30,30^FDBlock B^FS^XZ";
        await RawNetworkPrinter.SendAsync("127.0.0.1", printer.BoundPort, job2);
        Assert.True(await arrived.WaitAsync(TimeSpan.FromSeconds(5)));

        // 4. Raw Latin-1 legacy bytes preserved verbatim without UTF-8 corruption.
        byte[] legacyBytes = Encoding.Latin1.GetBytes("^XA^FO20,20^A0N,30,30^FDProdução^FS^XZ");
        using (var client = new TcpClient())
        {
            await client.ConnectAsync("127.0.0.1", printer.BoundPort);
            await client.GetStream().WriteAsync(legacyBytes);
            await client.GetStream().FlushAsync();
        }

        Assert.True(await arrived.WaitAsync(TimeSpan.FromSeconds(5)));

        CapturedPrintJob[] jobs = captured.ToArray();
        Assert.Equal(3, jobs.Length);
        Assert.All(jobs, job => Assert.Equal(CaptureEnding.Complete, job.Ending));
        Assert.Equal(job1, jobs[0].Decode().Text);
        Assert.Equal(job2, jobs[1].Decode().Text);
        Assert.Equal(legacyBytes, jobs[2].RawBytes);

        ZplTextRead decodedLegacy = jobs[2].Decode();
        Assert.True(decodedLegacy.Recovered);
        Assert.Equal("Latin-1", decodedLegacy.EncodingName);
        Assert.Contains("Produção", decodedLegacy.Text);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AJobCutOffBeforeTheSenderFinishedIsMarkedInterrupted(bool stopListening)
    {
        using var printer = new VirtualZebraPrinter();
        using var client = new TcpClient();
        CapturedPrintJob job = await CaptureAsync(printer, async () =>
        {
            await SendAndConfirmAsync(client, printer, "^XA^FO20,20^FDPartial");
            if (stopListening)
            {
                printer.Stop();
            }
            else
            {
                // TcpClient.Close shuts the stream down first, which reads as a clean end.
                client.Client.Close(0);
            }
        });

        Assert.Equal("^XA^FO20,20^FDPartial", job.Decode().Text);
        Assert.Equal(CaptureEnding.Interrupted, job.Ending);
    }

    [Theory]
    [InlineData("0123456789", CaptureEnding.Complete)]
    [InlineData("0123456789A", CaptureEnding.Truncated)]
    [InlineData("0123456789~", CaptureEnding.Truncated)]
    public async Task AJobLargerThanTheLimitIsMarkedTruncated(string sent, CaptureEnding expected)
    {
        using var printer = new VirtualZebraPrinter(maxJobBytes: 10);
        CapturedPrintJob job = await CaptureAsync(printer, async () =>
        {
            using var client = new TcpClient();
            await client.ConnectAsync("127.0.0.1", printer.BoundPort);
            await client.GetStream().WriteAsync(Encoding.ASCII.GetBytes(sent));
        });

        Assert.Equal("0123456789", job.Decode().Text);
        Assert.Equal(expected, job.Ending);
    }

    private static async Task<CapturedPrintJob> CaptureAsync(VirtualZebraPrinter printer, Func<Task> send)
    {
        var arrived = new TaskCompletionSource<CapturedPrintJob>(TaskCreationOptions.RunContinuationsAsynchronously);
        printer.JobCaptured += (_, job) => arrived.TrySetResult(job);
        printer.Start(port: 0);
        await send();
        return await arrived.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    /// <summary>The status reply proves the printer has read everything sent before it.</summary>
    private static async Task SendAndConfirmAsync(TcpClient client, VirtualZebraPrinter printer, string partial)
    {
        await client.ConnectAsync("127.0.0.1", printer.BoundPort);
        NetworkStream stream = client.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes(partial + "~HS"));
        byte[] reply = new byte[256];
        int received = 0;
        while (reply.Take(received).Count(b => b == 3) < 3)
        {
            int read = await stream.ReadAsync(reply.AsMemory(received)).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.NotEqual(0, read);
            received += read;
        }
    }

    [Fact]
    public void StoreKeepsHowACaptureEndedAndReadsOlderIndexesAsComplete()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"lf-vp-test-{Guid.NewGuid():N}");
        try
        {
            var store = new VirtualPrinterStore(dir);
            foreach (CaptureEnding ending in Enum.GetValues<CaptureEnding>())
            {
                store.Save(new CapturedPrintJob($"job-{ending}", DateTimeOffset.UtcNow, "127.0.0.1", 3, "^XA"u8.ToArray(), ending));
            }

            Assert.Equal(
                [CaptureEnding.Interrupted, CaptureEnding.Truncated, CaptureEnding.Complete],
                store.LoadAll().Select(j => j.Ending));

            File.WriteAllText(Path.Combine(dir, "index.json"),
                """[{"Id":"job-Complete","ReceivedAtUtc":"2026-12-01T12:00:00+00:00","RemoteAddress":"127.0.0.1","ByteCount":3}]""");
            Assert.Equal(CaptureEnding.Complete, Assert.Single(store.LoadAll()).Ending);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void StorePersistsRawBytesAndEnforcesCountCap()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"lf-vp-test-{Guid.NewGuid():N}");
        try
        {
            var store = new VirtualPrinterStore(dir, maxCaptures: 2, maxTotalBytes: 1024 * 1024);
            for (int i = 1; i <= 4; i++)
            {
                byte[] raw = Encoding.UTF8.GetBytes($"^XA^FDJob {i}^FS^XZ");
                store.Save(new CapturedPrintJob($"job-{i}", DateTimeOffset.UtcNow.AddSeconds(i), "127.0.0.1", raw.Length, raw));
            }

            var loaded = store.LoadAll();
            Assert.Equal(2, loaded.Count);
            Assert.Equal("job-4", loaded[0].Id);
            Assert.Equal("job-3", loaded[1].Id);

            store.Clear();
            Assert.Empty(store.LoadAll());
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }
}
