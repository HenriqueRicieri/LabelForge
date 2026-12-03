using System.Reflection;
using System.Text;
using LabelForge.Ai;
using LabelForge.Core.Media;

namespace LabelForge.Mcp;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        string version = typeof(Program).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? typeof(Program).Assembly.GetName().Version?.ToString(3)
            ?? "0.6.0";

        var roots = new List<string>();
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
                    Console.Error.WriteLine("Usage: LabelForge.Mcp [--root <dir>]... [--version]");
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

        var server = new McpServer(context, serverVersion: version, log: Console.Error);
        await server.RunAsync(Console.In, Console.Out).ConfigureAwait(false);
        return 0;
    }
}
