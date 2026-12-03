using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using LabelForge.Core.Checks;
using LabelForge.Core.Model;
using LabelForge.Core.Printers;
using LabelForge.Core.Printing;
using Xunit;

namespace LabelForge.Tests;

public class PrinterFirmwareTests
{
    [Theory]
    [InlineData("V53.17.16Z", 53, 17, 16, 0, true, true)]
    [InlineData("V60.14.1Z", 60, 14, 1, 0, true, false)]
    [InlineData("V50.14.0", 50, 14, 0, 0, true, false)]
    [InlineData("V60.13.0.12ZB", 60, 13, 0, 12, false, false)]
    [InlineData("V56.11.4", 56, 11, 4, 0, false, false)]
    [InlineData("V72.20.01Z", 72, 20, 1, 0, true, true)]
    [InlineData("V84.20.23Z", 84, 20, 23, 0, true, true)]
    [InlineData("V93.21.14Z", 93, 21, 14, 0, true, true)]
    public void ParsesRealZebraFirmwareStrings(
        string raw, int platform, int major, int minor, int patch, bool atLeast14, bool atLeast16)
    {
        PrinterFirmwareVersion? parsed = PrinterFirmwareVersion.TryParse(raw);
        Assert.NotNull(parsed);
        Assert.Equal(platform, parsed!.Platform);
        Assert.Equal(major, parsed.Major);
        Assert.Equal(minor, parsed.Minor);
        Assert.Equal(patch, parsed.Patch);
        Assert.Equal(atLeast14, parsed.IsAtLeast(14));
        Assert.Equal(atLeast16, parsed.IsAtLeast(16));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("unknown")]
    [InlineData("Link-OS")]
    [InlineData("V60")]
    public void UnknownFirmwareNeverClaimsModern(string? raw)
    {
        Assert.Null(PrinterFirmwareVersion.TryParse(raw));
        var profile = new PrinterProfile("u1", "Mystery", 203, 8, 104, Firmware: raw);
        Assert.Null(PrinterFirmwareVersion.Supports(profile, 14));
        Assert.False(PrinterFirmwareVersion.RecommendsLegacy850(profile));
    }

    [Fact]
    public void EveryFirmwareRuleCitesAZplManualPage()
    {
        Assert.NotEmpty(FirmwareRules.All);
        foreach (FirmwareRule rule in FirmwareRules.All)
        {
            Assert.False(string.IsNullOrWhiteSpace(rule.Id));
            Assert.Contains("ZPL II Programming Guide", rule.ManualPage);
            Assert.Contains("p", rule.ManualPage);
        }
    }

    [Fact]
    public void GatedFeaturesWarnUnderOldFirmwareAndStaySilentUnderNewFirmware()
    {
        const string zpl =
            "^XA\n^CI28\n^PW800\n^LL480\n" +
            "^FO40,40,1^A0N,30,30^FDTest^FS\n" +
            "^FO40,100^BXN,4,200,0,0,6,_,2^FD123456^FS\n^XZ";

        var oldPrinter = new PrinterProfile("old", "Old GK420d", 203, 8, 104, Firmware: "V56.11.4");
        var midPrinter = new PrinterProfile("mid", "Mid ZM400", 203, 8, 104, Firmware: "V60.14.1Z");
        var newPrinter = new PrinterProfile("new", "ZT411", 203, 8, 104, Firmware: "V75.20.21Z");
        var fallbackOld = new PrinterProfile("fb", "Queue Zebra", 203, 8, 104, FirmwareFallback: FirmwareGeneration.LegacyPre14);

        var oldFindings = FirmwareRules.CheckZpl(zpl, oldPrinter);
        Assert.Equal(3, oldFindings.Count);
        Assert.All(oldFindings, f => Assert.Equal(FindingCodes.PrinterFirmware, f.Code));
        Assert.Contains(oldFindings, f => f.Message.Contains("p. 157"));
        Assert.Contains(oldFindings, f => f.Message.Contains("p. 201"));
        Assert.Contains(oldFindings, f => f.Message.Contains("p. 145"));

        var midFindings = FirmwareRules.CheckZpl(zpl, midPrinter);
        Assert.Single(midFindings);
        Assert.Contains("p. 145", midFindings[0].Message);

        Assert.Empty(FirmwareRules.CheckZpl(zpl, newPrinter));

        var fallbackFindings = FirmwareRules.CheckZpl(zpl, fallbackOld);
        Assert.Equal(3, fallbackFindings.Count);
        Assert.True(PrinterFirmwareVersion.RecommendsLegacy850(fallbackOld));
    }

    [Fact]
    public void DocumentChecksIncludeFirmwareWarningsForOldProfile()
    {
        var doc = new LabelDocument { WidthMm = 100, HeightMm = 60, Dpmm = 8 };
        doc.Elements.Add(new TextElement { X = 40, Y = 40, Text = "Produção", FontHeightDots = 30 });
        var oldPrinter = new PrinterProfile("old", "Old GK420d", 203, 8, 104, Firmware: "V56.11.4");

        var findings = LabelChecks.Run(doc, new LabelCheckOptions(PrinterProfile: oldPrinter));
        Assert.Contains(findings, f => f.Code == FindingCodes.PrinterFirmware && f.Message.Contains("^CI28"));
    }

    [Fact]
    public async Task QueryIdentityOverLoopbackParsesHostIdentificationAndBuildsProfile()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;

        string received = string.Empty;
        Task serverTask = Task.Run(async () =>
        {
            using TcpClient accepted = await listener.AcceptTcpClientAsync();
            using NetworkStream stream = accepted.GetStream();
            byte[] buf = new byte[32];
            int n = await stream.ReadAsync(buf);
            received = Encoding.ASCII.GetString(buf, 0, n);
            byte[] reply = Encoding.ASCII.GetBytes("\x02ZT411-203dpi,V75.20.21Z,8,16384KB,CUTTER\x03\r\n");
            await stream.WriteAsync(reply);
            await stream.FlushAsync();
        });

        PrinterIdentity identity = await RawNetworkPrinter.QueryIdentityAsync("127.0.0.1", port);
        await serverTask;

        Assert.Equal("~HI", received);
        Assert.Equal("ZT411-203dpi", identity.Model);
        Assert.Equal("V75.20.21Z", identity.Firmware);
        Assert.Equal(8, identity.Dpmm);
        Assert.Equal(203, identity.Dpi);
        Assert.Equal("16384KB", identity.Memory);
        Assert.Equal("CUTTER", identity.Options);

        PrinterProfile profile = identity.ToProfile();
        Assert.True(profile.IsUserDefined);
        Assert.Equal("V75.20.21Z", profile.Firmware);
        Assert.Equal(203, profile.Dpi);
    }

    [Fact]
    public void UserPrinterStoreRoundTripsSavedProfiles()
    {
        string path = Path.Combine(Path.GetTempPath(), $"lf-printers-{Guid.NewGuid():N}.json");
        try
        {
            var store = new UserPrinterStore(path);
            var custom = new PrinterProfile(
                "user-gk420d-8", "Atak GK420d", 203, 8, 104,
                Firmware: "V56.11.4", IsUserDefined: true);

            UserPrinterResult added = store.Add(custom);
            Assert.Null(added.Error);
            Assert.Single(added.Entries);

            var reloaded = store.Load();
            Assert.Single(reloaded);
            Assert.Equal("V56.11.4", reloaded[0].Firmware);

            UserPrinterResult removed = store.Remove(custom.Id);
            Assert.Null(removed.Error);
            Assert.Empty(removed.Entries);
        }
        finally
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }
}
