using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using LabelForge.Ai;
using LabelForge.Core.Io;
using LabelForge.Core.Printing;
using LabelForge.Mcp;

namespace LabelForge.Tests;

/// <summary>What a release must keep true for the versions and data files around it.</summary>
public sealed class ReleaseCompatibilityTests : IDisposable
{
    private readonly string _directory =
        Directory.CreateTempSubdirectory("lf-release-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public async Task AppAndMcpServerReportTheSameVersion()
    {
        string app = ProjectVersion("LabelForge.App");
        Assert.Equal(app, ProjectVersion("LabelForge.Mcp"));

        using var output = new StringWriter();
        using var input = new StringReader(
            """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{}}""" + "\n");
        await new McpServer(new AiToolContext()).RunAsync(input, output);
        string reported = JsonNode.Parse(output.ToString())!["result"]!["serverInfo"]!["version"]!.GetValue<string>();
        Assert.Equal(app, reported.Split('+')[0]);
    }

    /// <summary>A new store has to join the migration list, or Setup can delete its
    /// file along with the old install folder.</summary>
    [Fact]
    public void EveryUserDataStoreIsMigratedOutOfTheInstallFolder()
    {
        string[] names = Directory
            .EnumerateFiles(Path.Combine(RepositoryRoot(), "src"), "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .SelectMany(path => Regex.Matches(File.ReadAllText(path), @"UserDataPaths\.FilePath\(""([^""]+)""\)"))
            .Select(match => match.Groups[1].Value)
            .Distinct()
            .ToArray();
        Assert.Contains("user-settings.json", names);
        Assert.Contains("recovery", names);

        string legacy = Path.Combine(_directory, "LabelForge");
        string current = Path.Combine(_directory, "LabelForge.UserData");
        // Abandoned recovery files have their own rule, covered in UserDataPathsTests.
        string[] files = names.Where(name => name != "recovery")
            .Select(name => Path.HasExtension(name) ? name : Path.Combine(name, "sample.bin"))
            .ToArray();
        foreach (string file in files)
        {
            string path = Path.Combine(legacy, file);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, file);
        }

        Assert.Empty(UserDataPaths.MigrateLegacy(_directory));

        Assert.All(files, file => Assert.True(File.Exists(Path.Combine(current, file)), file));
    }

    /// <summary>v0.10.0 kept the whole job inside the log line.</summary>
    [Fact]
    public void PrintLogFromVersion010StaysReadableAndReprintable()
    {
        string path = Path.Combine(_directory, "print-log.jsonl");
        File.WriteAllText(path,
            """
            {"timestampUtc":"2026-12-03T10:00:00+00:00","source":"Designer","documentPath":"a.lfl","printer":"127.0.0.1:9100","copies":2,"byteCount":19,"sha256":"AB","zpl":"^XA^FDold^FS^XZ"}
            {"timestampUtc":"2026-12-03T11:00:00+00:00","source":"CLI","documentPath":"unsaved","printer":"Zebra","copies":1,"byteCount":5,"sha256":"CD"}

            """);
        var store = new PrintLogStore(path);

        store.Record("Viewer", "b.zpl", "Zebra", 1, "^XA^FDnew^FS^XZ", keepZpl: true);
        PrintLogEntry[] entries = store.ReadEntries().OrderBy(entry => entry.TimestampUtc).ToArray();

        Assert.Equal(["Designer", "CLI", "Viewer"], entries.Select(entry => entry.Source));
        Assert.Equal("^XA^FDold^FS^XZ", entries[0].Zpl);
        Assert.Equal(2, entries[0].Copies);
        Assert.All(entries, entry => Assert.False(entry.Uncertain));
        Assert.Null(entries[1].Zpl);
    }

    private static string ProjectVersion(string project) =>
        XDocument.Load(Path.Combine(RepositoryRoot(), "src", project, project + ".csproj"))
            .Descendants("Version").Single().Value;

    private static string RepositoryRoot([CallerFilePath] string path = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, "..", ".."));
}
