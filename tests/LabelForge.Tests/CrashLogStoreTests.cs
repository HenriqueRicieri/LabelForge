using System;
using System.IO;
using System.Linq;
using LabelForge.Core.Io;
using Xunit;

namespace LabelForge.Tests;

public class CrashLogStoreTests
{
    [Fact]
    public void FormatEntryIncludesMetadataAndInnerException()
    {
        var inner = new InvalidOperationException("inner failure");
        var outer = new ArgumentException("outer failure", inner);
        var when = new DateTimeOffset(2026, 12, 2, 21, 0, 0, TimeSpan.Zero);

        string entry = CrashLogStore.FormatEntry("UIThread", outer, "0.4.0 (abc1234)", when);

        Assert.Contains("Timestamp: 2026-12-02T21:00:00.0000000+00:00", entry);
        Assert.Contains("Version: 0.4.0 (abc1234)", entry);
        Assert.Contains("Source: UIThread", entry);
        Assert.Contains("System.ArgumentException: outer failure", entry);
        Assert.Contains("InnerException[1]: System.InvalidOperationException: inner failure", entry);
    }

    [Fact]
    public void WriteExceptionRotatesFilesWithinConfiguredCap()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "lf-crash-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new CrashLogStore(tempDir, maxFileBytes: 400, maxFiles: 3);
            for (int i = 0; i < 8; i++)
            {
                bool written = store.WriteException(
                    "Test",
                    new InvalidOperationException($"Simulated error #{i} " + new string('x', 120)),
                    "0.4.0");
                Assert.True(written);
            }

            string[] files = Directory.GetFiles(tempDir, "*.log");
            Assert.True(files.Length <= 3, $"Expected at most 3 log files, got {files.Length}");
            Assert.True(File.Exists(store.ActiveLogPath));
            Assert.Contains("Simulated error #7", File.ReadAllText(store.ActiveLogPath));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void DiagnosticInfoFormatsScalingWithDotAndOmitsBlankFields()
    {
        string text = DiagnosticInfo.Format(
            appVersion: "0.4.0 (abc1234)",
            osDescription: "Windows 11",
            frameworkDescription: ".NET 10.0.13",
            processArchitecture: "X64",
            renderScaling: 1.25,
            printerProfile: "Zebra ZD421 (203 dpi)",
            logsDirectory: null);

        Assert.Contains("LabelForge: 0.4.0 (abc1234)", text);
        Assert.Contains("Display scaling: 1.25x", text);
        Assert.Contains("Printer profile: Zebra ZD421 (203 dpi)", text);
        Assert.DoesNotContain("Logs directory:", text);
    }
}
