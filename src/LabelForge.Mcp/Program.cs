using System.Reflection;
using System.Text;
using LabelForge.Ai;
using LabelForge.Ai.Bridge;
using LabelForge.Core.Media;

namespace LabelForge.Mcp;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        string version = typeof(Program).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? typeof(Program).Assembly.GetName().Version?.ToString(3)
            ?? "0.10.0";

        var roots = new List<string>();
        bool attach = false;
        string? pipePrefix = null;

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--version":
                case "-v":
                    Console.Out.WriteLine($"LabelForge.Mcp {version}");
                    return 0;

                case "--help":
                case "-h":
                    Console.Error.WriteLine("LabelForge.Mcp: offline Model Context Protocol server over stdio.");
                    Console.Error.WriteLine("Usage: LabelForge.Mcp [--root <dir>]... [--attach] [--pipe-prefix <prefix>] [--version]");
                    return 0;

                case "--root":
                case "-r":
                    if (i + 1 >= args.Length)
                    {
                        Console.Error.WriteLine("Missing directory path after --root.");
                        return 1;
                    }

                    roots.Add(args[++i]);
                    break;

                case "--attach":
                    attach = true;
                    break;

                case "--pipe-prefix":
                    if (i + 1 >= args.Length)
                    {
                        Console.Error.WriteLine("Missing pipe prefix after --pipe-prefix.");
                        return 1;
                    }

                    pipePrefix = args[++i];
                    break;

                default:
                    Console.Error.WriteLine($"Unknown option '{args[i]}'.");
                    return 1;
            }
        }

        Console.InputEncoding = Encoding.UTF8;
        Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

        var context = new AiToolContext(
            allowedRoots: roots,
            userMediaStore: new UserMediaStore());

        using AiBridgeClientPool? bridgePool = attach ? new AiBridgeClientPool(pipePrefix) : null;
        IReadOnlyList<IAiTool> tools = bridgePool is not null
            ? [.. AiToolRegistry.CreateDefaultTools(), .. AiBridgeToolRegistry.CreateTools(bridgePool)]
            : AiToolRegistry.CreateDefaultTools();

        var server = new McpServer(context, tools: tools, serverVersion: version, log: Console.Error);
        await server.RunAsync(Console.In, Console.Out).ConfigureAwait(false);
        return 0;
    }
}
