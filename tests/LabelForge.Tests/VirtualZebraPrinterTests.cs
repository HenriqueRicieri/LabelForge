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
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        int expectedCount = 3;

        printer.JobCaptured += (_, job) =>
        {
            captured.Enqueue(job);
            if (captured.Count >= expectedCount)
            {
                tcs.TrySetResult(true);
            }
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

        // 3. Multiple ^XA blocks in one connection.
        const string job2 = "^XA^FO20,20^A0N,30,30^FDBlock A^FS^XZ\n^XA^FO20,20^A0N,30,30^FDBlock B^FS^XZ";
        await RawNetworkPrinter.SendAsync("127.0.0.1", printer.BoundPort, job2);

        // 4. Raw Latin-1 legacy bytes preserved verbatim without UTF-8 corruption.
        byte[] legacyBytes = Encoding.Latin1.GetBytes("^XA^FO20,20^A0N,30,30^FDProdução^FS^XZ");
        using (var client = new TcpClient())
        {
            await client.ConnectAsync("127.0.0.1", printer.BoundPort);
            await client.GetStream().WriteAsync(legacyBytes);
            await client.GetStream().FlushAsync();
        }

        Task completed = await Task.WhenAny(tcs.Task, Task.Delay(TimeSpan.FromSeconds(5)));
        Assert.Same(tcs.Task, completed);

        CapturedPrintJob[] jobs = captured.ToArray();
        Assert.Equal(3, jobs.Length);
        Assert.Equal(job1, jobs[0].Decode().Text);
        Assert.Equal(job2, jobs[1].Decode().Text);
        Assert.Equal(legacyBytes, jobs[2].RawBytes);

        ZplTextRead decodedLegacy = jobs[2].Decode();
        Assert.True(decodedLegacy.Recovered);
        Assert.Equal("Latin-1", decodedLegacy.EncodingName);
        Assert.Contains("Produção", decodedLegacy.Text);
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
