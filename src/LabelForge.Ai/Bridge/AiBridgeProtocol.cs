using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace LabelForge.Ai.Bridge;

/// <summary>
/// Naming, security, discovery and JSON framing constants for the local live bridge
/// between a running LabelForge desktop window and <c>LabelForge.Mcp --attach</c>.
/// Transport is strictly a local named pipe restricted to the current OS user
/// (<see cref="PipeOptions.CurrentUserOnly"/>); no TCP socket is ever opened.
/// </summary>
public static class AiBridgeProtocol
{
    public const int MaxMessageBytes = 8 * 1024 * 1024;
    public const int DefaultConnectTimeoutMs = 5000;

    private static readonly Lazy<string> UserToken = new(ResolveCurrentUserToken, isThreadSafe: true);

    /// <summary>Default named-pipe prefix: <c>LabelForge.Ai.&lt;user-SID&gt;.</c> on Windows.</summary>
    public static string DefaultPipePrefix => $"LabelForge.Ai.{UserToken.Value}.";

    /// <summary>Builds the full pipe name for the current (or specified) process.</summary>
    public static string BuildPipeName(string? pipePrefix = null, int? processId = null)
    {
        string prefix = string.IsNullOrWhiteSpace(pipePrefix) ? DefaultPipePrefix : pipePrefix;
        int pid = processId ?? Environment.ProcessId;
        return $"{prefix}{pid}";
    }

    /// <summary>Creates a local-only named-pipe server stream restricted to the current OS user.</summary>
    public static NamedPipeServerStream CreateServerStream(string pipeName, int maxInstances = 4)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pipeName);
        return new NamedPipeServerStream(
            pipeName,
            PipeDirection.InOut,
            maxInstances,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
    }

    /// <summary>Creates a local-only named-pipe client stream restricted to servers owned by the current OS user.</summary>
    public static NamedPipeClientStream CreateClientStream(string pipeName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pipeName);
        return new NamedPipeClientStream(
            ".",
            pipeName,
            PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
    }

    /// <summary>Discovers active LabelForge AI bridge pipe names matching <paramref name="pipePrefix"/>.</summary>
    public static IReadOnlyList<string> DiscoverPipeNames(string? pipePrefix = null)
    {
        string prefix = string.IsNullOrWhiteSpace(pipePrefix) ? DefaultPipePrefix : pipePrefix;
        var results = new List<string>();

        if (OperatingSystem.IsWindows())
        {
            try
            {
                foreach (string entry in Directory.EnumerateFiles(@"\\.\pipe\", prefix + "*"))
                {
                    string name = entry.StartsWith(@"\\.\pipe\", StringComparison.OrdinalIgnoreCase)
                        ? entry[@"\\.\pipe\".Length..]
                        : Path.GetFileName(entry);
                    if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    {
                        results.Add(name);
                    }
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        else
        {
            string tmp = Path.GetTempPath();
            string unixPrefix = "CoreFxPipe_" + prefix;
            try
            {
                foreach (string entry in Directory.EnumerateFiles(tmp, unixPrefix + "*"))
                {
                    string file = Path.GetFileName(entry);
                    if (file.StartsWith(unixPrefix, StringComparison.Ordinal))
                    {
                        results.Add(file["CoreFxPipe_".Length..]);
                    }
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        results.Sort(StringComparer.OrdinalIgnoreCase);
        return results;
    }

    public static int? TryExtractProcessId(string pipeName)
    {
        if (string.IsNullOrWhiteSpace(pipeName))
        {
            return null;
        }

        int dot = pipeName.LastIndexOf('.');
        if (dot < 0 || dot + 1 >= pipeName.Length)
        {
            return null;
        }

        return int.TryParse(pipeName[(dot + 1)..], out int pid) ? pid : null;
    }

    public static string SerializeRequest(string method, JsonObject? parameters = null, bool transient = false)
    {
        var obj = new JsonObject
        {
            ["method"] = method,
        };
        if (parameters is not null)
        {
            obj["params"] = parameters.DeepClone();
        }

        if (transient)
        {
            obj["transient"] = true;
        }

        return obj.ToJsonString();
    }

    public static string SerializeResponse(AiBridgeResponse response)
    {
        var obj = new JsonObject
        {
            ["ok"] = response.Ok,
        };

        if (response.Result is not null)
        {
            obj["result"] = response.Result.DeepClone();
        }

        if (!string.IsNullOrEmpty(response.Error))
        {
            obj["error"] = response.Error;
        }

        if (!string.IsNullOrEmpty(response.ErrorCode))
        {
            obj["errorCode"] = response.ErrorCode;
        }

        if (response.ImagePng is { Length: > 0 })
        {
            obj["imagePngBase64"] = Convert.ToBase64String(response.ImagePng);
        }

        return obj.ToJsonString();
    }

    public static AiBridgeResponse DeserializeResponse(string line)
    {
        JsonNode? node = JsonNode.Parse(line);
        if (node is not JsonObject obj)
        {
            return AiBridgeResponse.Fail("Invalid bridge response frame.", "protocol_error");
        }

        bool ok = obj["ok"] is JsonValue okVal && okVal.TryGetValue(out bool b) && b;
        JsonObject? result = obj["result"] as JsonObject;
        string? error = obj["error"] is JsonValue errVal && errVal.TryGetValue(out string? s) ? s : null;
        string? errorCode = obj["errorCode"] is JsonValue codeVal && codeVal.TryGetValue(out string? c) ? c : null;
        byte[]? png = null;
        if (obj["imagePngBase64"] is JsonValue b64Val &&
            b64Val.TryGetValue(out string? b64) &&
            !string.IsNullOrEmpty(b64))
        {
            png = Convert.FromBase64String(b64);
        }

        return new AiBridgeResponse(ok, result, error, errorCode, png);
    }

    internal static Task<string?> ReadBoundedLineAsync(Stream stream, CancellationToken cancellationToken) =>
        new AiBridgeLineReader(stream).ReadLineAsync(cancellationToken);

    internal static async Task WriteLineAsync(Stream stream, string line, CancellationToken cancellationToken)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(line + "\n");
        await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    internal static void WriteLine(Stream stream, string line)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(line + "\n");
        stream.Write(bytes, 0, bytes.Length);
        stream.Flush();
    }

    private static string ResolveCurrentUserToken()
    {
        if (OperatingSystem.IsWindows())
        {
            string? sid = TryGetWindowsCurrentUserSid();
            if (!string.IsNullOrWhiteSpace(sid))
            {
                return sid;
            }
        }

        var sb = new StringBuilder();
        foreach (char ch in Environment.UserName)
        {
            if (char.IsLetterOrDigit(ch) || ch is '-' or '_')
            {
                sb.Append(ch);
            }
        }

        return sb.Length > 0 ? sb.ToString() : "user";
    }

    private static string? TryGetWindowsCurrentUserSid()
    {
        const uint TokenQuery = 0x0008;
        const int TokenUser = 1;

        if (!OpenProcessToken(GetCurrentProcess(), TokenQuery, out nint tokenHandle))
        {
            return null;
        }

        try
        {
            GetTokenInformation(tokenHandle, TokenUser, nint.Zero, 0, out uint needed);
            if (needed == 0)
            {
                return null;
            }

            nint buffer = Marshal.AllocHGlobal((int)needed);
            try
            {
                if (!GetTokenInformation(tokenHandle, TokenUser, buffer, needed, out _))
                {
                    return null;
                }

                nint sidPtr = Marshal.ReadIntPtr(buffer);
                if (!ConvertSidToStringSidW(sidPtr, out nint stringSidPtr))
                {
                    return null;
                }

                try
                {
                    return Marshal.PtrToStringUni(stringSidPtr);
                }
                finally
                {
                    LocalFree(stringSidPtr);
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        finally
        {
            CloseHandle(tokenHandle);
        }
    }

    [DllImport("kernel32.dll")]
    private static extern nint GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(nint hObject);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint LocalFree(nint hMem);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(nint processHandle, uint desiredAccess, out nint tokenHandle);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(
        nint tokenHandle,
        int tokenInformationClass,
        nint tokenInformation,
        uint tokenInformationLength,
        out uint returnLength);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool ConvertSidToStringSidW(nint sid, out nint stringSid);
}

/// <summary>Structured response returned by an <see cref="IAiBridgeTarget"/> handler.</summary>
public sealed record AiBridgeResponse(
    bool Ok,
    JsonObject? Result = null,
    string? Error = null,
    string? ErrorCode = null,
    byte[]? ImagePng = null)
{
    public static AiBridgeResponse Success(JsonObject result, byte[]? imagePng = null) =>
        new(true, result, null, null, imagePng);

    public static AiBridgeResponse Fail(string message, string? errorCode = null, JsonObject? details = null) =>
        new(false, details, message, errorCode, null);
}

/// <summary>Application-side target invoked by <see cref="AiBridgeHost"/> for each incoming request.</summary>
public interface IAiBridgeTarget
{
    Task<AiBridgeResponse> HandleRequestAsync(string method, JsonObject? parameters, CancellationToken cancellationToken);
}

/// <summary>
/// Buffered UTF-8 line reader for a persistent pipe stream, bounded to
/// <see cref="AiBridgeProtocol.MaxMessageBytes"/> without 1-byte async reads.
/// </summary>
internal sealed class AiBridgeLineReader
{
    private readonly Stream _stream;
    private readonly byte[] _chunk = new byte[8192];
    private int _offset;
    private int _count;

    public AiBridgeLineReader(Stream stream) => _stream = stream;

    public string? ReadLine()
    {
        using var line = new MemoryStream();
        while (true)
        {
            if (_offset >= _count)
            {
                _offset = 0;
                _count = _stream.Read(_chunk, 0, _chunk.Length);
                if (_count == 0)
                {
                    return line.Length == 0 ? null : Encoding.UTF8.GetString(line.ToArray());
                }
            }

            int nl = Array.IndexOf(_chunk, (byte)'\n', _offset, _count - _offset);
            int copyLen = nl >= 0 ? nl - _offset : _count - _offset;

            if (line.Length + copyLen > AiBridgeProtocol.MaxMessageBytes)
            {
                throw new InvalidDataException($"Bridge message exceeded {AiBridgeProtocol.MaxMessageBytes} byte limit.");
            }

            if (copyLen > 0)
            {
                line.Write(_chunk, _offset, copyLen);
            }

            if (nl >= 0)
            {
                _offset = nl + 1;
                byte[] bytes = line.ToArray();
                int end = bytes.Length;
                if (end > 0 && bytes[end - 1] == (byte)'\r')
                {
                    end--;
                }

                return Encoding.UTF8.GetString(bytes, 0, end);
            }

            _offset = _count;
        }
    }

    public async Task<string?> ReadLineAsync(CancellationToken cancellationToken)
    {
        using var line = new MemoryStream();
        while (true)
        {
            if (_offset >= _count)
            {
                _offset = 0;
                _count = await _stream.ReadAsync(_chunk.AsMemory(0, _chunk.Length), cancellationToken).ConfigureAwait(false);
                if (_count == 0)
                {
                    return line.Length == 0 ? null : Encoding.UTF8.GetString(line.ToArray());
                }
            }

            int nl = Array.IndexOf(_chunk, (byte)'\n', _offset, _count - _offset);
            int copyLen = nl >= 0 ? nl - _offset : _count - _offset;

            if (line.Length + copyLen > AiBridgeProtocol.MaxMessageBytes)
            {
                throw new InvalidDataException($"Bridge message exceeded {AiBridgeProtocol.MaxMessageBytes} byte limit.");
            }

            if (copyLen > 0)
            {
                line.Write(_chunk, _offset, copyLen);
            }

            if (nl >= 0)
            {
                _offset = nl + 1;
                byte[] bytes = line.ToArray();
                int end = bytes.Length;
                if (end > 0 && bytes[end - 1] == (byte)'\r')
                {
                    end--;
                }

                return Encoding.UTF8.GetString(bytes, 0, end);
            }

            _offset = _count;
        }
    }
}
