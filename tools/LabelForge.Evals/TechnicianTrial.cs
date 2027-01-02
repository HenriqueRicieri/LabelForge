using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LabelForge.Ai;
using LabelForge.Core.Io;
using LabelForge.Core.Model;
using LabelForge.Core.Zpl;
using LabelForge.Mcp;

namespace LabelForge.Evals;

internal static class TechnicianTrial
{
    public static int Run(string[] args)
    {
        try
        {
            switch (args)
            {
                case ["prepare", var destination]:
                    string folder = Path.GetFullPath(destination);
                    Prepare(folder);
                    Console.WriteLine($"Prepared four synthetic cases in {folder}. Start with work/01/ticket.txt.");
                    return 0;
                case ["verify", var root, .. var selection] when selection.Length <= 1:
                    var cases = TrialCase.Cases.Where(c => selection.Length == 0 || selection[0] == c.Id).ToArray();
                    if (cases.Length == 0) break;
                    int failed = 0;
                    foreach (TrialCase item in cases)
                    {
                        string? error = Verify(Path.GetFullPath(root), item);
                        if (error != null) failed++;
                        Console.WriteLine(error == null
                            ? $"PASS {item.Id} original, model, ZPL, preview bounds and offline Code 128"
                            : $"FAIL {item.Id} {error}");
                    }
                    return failed == 0 ? 0 : 1;
                case ["self-check"]:
                    SelfCheck();
                    Console.WriteLine("PASS four synthetic cases through local MCP. No technician timings recorded.");
                    return 0;
            }
            Console.Error.WriteLine("Use --trial prepare <new-folder> | verify <folder> [01..04] | self-check");
            return 2;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Trial failed: {ex.Message}");
            return 1;
        }
    }

    private static void Prepare(string root)
    {
        if (Path.Exists(root)) throw new IOException("Choose a new folder to avoid overwriting a trial.");
        Directory.CreateDirectory(root);
        var sheet = new StringBuilder(
            "case,approach,setup_s,diagnosis_s,correction_s,review_s,prompts,retries,unintended_edits,cause,verified,notes\n");
        foreach (TrialCase item in TrialCase.Cases)
        {
            string work = Directory.CreateDirectory(Path.Combine(root, "work", item.Id)).FullName;
            string reference = Directory.CreateDirectory(Path.Combine(root, "reference", item.Id)).FullName;
            Write(work, "ticket.txt", item.Ticket);
            Write(work, "input.lfl", item.Original);
            Write(reference, "original.lfl", item.Original);
            Write(reference, "expected.zpl", item.ExpectedZpl);
            Write(reference, "evidence.json", item.Evidence(item.Build(true)));
            sheet.AppendLine($"{item.Id},{item.Approach},,,,,,,,,,");
        }
        Write(root, "worksheet.csv", sheet.ToString());

        static void Write(string directory, string file, string text)
        {
            using var stream = new FileStream(Path.Combine(directory, file), FileMode.CreateNew, FileAccess.Write);
            stream.Write(Encoding.UTF8.GetBytes(text));
        }
    }

    private static string? Verify(string root, TrialCase item)
    {
        string work = Path.Combine(root, "work", item.Id);
        string reference = Path.Combine(root, "reference", item.Id);
        try
        {
            // Derive the approved result independently of editable files in the trial.
            LabelDocument expected = item.Build(true);
            string evidence = item.Evidence(expected);
            if (!Matches(reference, "original.lfl", item.Original) || !Matches(reference, "expected.zpl", item.ExpectedZpl)
                || !Matches(reference, "evidence.json", evidence)) return "The approved reference changed.";
            if (!Matches(work, "input.lfl", item.Original)) return "The original input changed.";
            if (!Matches(work, "ticket.txt", item.Ticket)) return "The ticket changed.";

            string result = Path.Combine(work, "result.lfl");
            if (!File.Exists(result)) return "Missing result.lfl.";
            string json = File.ReadAllText(result);
            LabelDocument actual = LabelDocumentJson.Deserialize(json);
            if (!JsonNode.DeepEquals(JsonNode.Parse(json), JsonNode.Parse(LabelDocumentJson.Serialize(expected))))
                return "Check the correction, unchanged fields, identities and print settings.";
            if (new ZplGenerator().Generate(actual) != item.ExpectedZpl) return "The exported ZPL differs.";
            if (item.Evidence(actual) != evidence) return "The rendered field bounds or decoded payload differ.";
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            return ex.Message;
        }

        static bool Matches(string directory, string name, string expected) =>
            File.ReadAllBytes(Path.Combine(directory, name)).AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(expected));
    }

    private static void SelfCheck()
    {
        DirectoryInfo temp = Directory.CreateTempSubdirectory("lf-trial-");
        string root = Path.Combine(temp.FullName, "trial");
        try
        {
            Prepare(root);
            foreach (TrialCase item in TrialCase.Cases)
            {
                string work = Path.Combine(root, "work", item.Id);
                var server = new McpServer(new AiToolContext(allowedRoots: [work]));
                JsonObject Call(string name, JsonObject arguments)
                {
                    var request = new JsonObject
                    {
                        ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "tools/call",
                        ["params"] = new JsonObject { ["name"] = name, ["arguments"] = arguments },
                    };
                    JsonNode? result = server.HandleLine(request.ToJsonString())?["result"];
                    if (result?["isError"]?.GetValue<bool>() != false)
                        throw new InvalidDataException($"MCP {name} failed on {item.Id}.");
                    return JsonNode.Parse(result["content"]![0]!["text"]!.GetValue<string>())!.AsObject();
                }

                if (File.ReadAllText(Path.Combine(work, "ticket.txt")).Contains('\r'))
                    throw new InvalidDataException("The ticket depends on checkout line endings.");
                string output = Path.Combine(work, "result.lfl");
                if (Verify(root, item) == null) throw new InvalidDataException("Missing result accepted.");
                File.WriteAllText(output, item.Original);
                if (Verify(root, item) == null) throw new InvalidDataException("Unchanged input accepted.");
                File.Move(output, Path.Combine(work, "untouched.lfl"));
                var edited = Call("edit_label", new JsonObject
                {
                    ["path"] = "input.lfl", ["ops"] = new JsonArray(item.Correction()), ["save"] = false,
                });
                Call("save_label", new JsonObject { ["label"] = edited["label"]!.DeepClone(), ["path"] = "result.lfl" });
                if (Verify(root, item) is { } error) throw new InvalidDataException($"{item.Id}: {error}");

                // A name change is invisible in ZPL and must still fail review.
                LabelDocument changed = item.Build(true);
                changed.Elements[0].Name = "Unexpected";
                File.WriteAllText(output, LabelDocumentJson.Serialize(changed));
                if (Verify(root, item) == null) throw new InvalidDataException("Unintended edit accepted.");
                File.WriteAllText(output, LabelDocumentJson.Serialize(item.Build(true)));
                File.AppendAllText(Path.Combine(work, "input.lfl"), " ");
                if (Verify(root, item) == null) throw new InvalidDataException("Modified original accepted.");
                File.WriteAllText(Path.Combine(work, "input.lfl"), item.Original);
                File.AppendAllText(Path.Combine(root, "reference", item.Id, "expected.zpl"), " ");
                if (Verify(root, item) == null) throw new InvalidDataException("Modified reference accepted.");
            }
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }
}
