using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using LabelForge.Core.Io;

namespace LabelForge.Core.Settings;

/// <summary>
/// Injectable store for local user secrets (such as an opt-in AI provider API key).
/// Secrets are never stored in .lfl documents, user-settings.json, or crash logs.
/// </summary>
public interface IAiSecretStore
{
    string? LoadSecret(string keyName);

    /// <returns>Null on success, or an error message if the secret could not be stored.</returns>
    string? SaveSecret(string keyName, string secret);

    /// <returns>Null on success, or an error message if the secret could not be removed.</returns>
    string? DeleteSecret(string keyName);

    bool HasSecret(string keyName);
}

/// <summary>
/// Windows DPAPI-backed secret store encrypted for the current user account only
/// (<c>CryptProtectData</c> with <c>CRYPTPROTECT_UI_FORBIDDEN</c>, no machine scope).
/// </summary>
public sealed class DpapiAiSecretStore : IAiSecretStore
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("LabelForge.AiSecretStore.v1");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
    };

    private readonly string _path;

    public static string DefaultFilePath => UserDataPaths.FilePath("ai-secrets.dat");

    public DpapiAiSecretStore(string? filePath = null) =>
        _path = filePath ?? DefaultFilePath;

    public string FilePath => _path;

    public bool HasSecret(string keyName)
    {
        if (string.IsNullOrWhiteSpace(keyName))
        {
            return false;
        }

        Dictionary<string, string> map = ReadMap();
        return map.TryGetValue(keyName, out string? encoded) && !string.IsNullOrWhiteSpace(encoded);
    }

    public string? LoadSecret(string keyName)
    {
        if (string.IsNullOrWhiteSpace(keyName))
        {
            return null;
        }

        Dictionary<string, string> map = ReadMap();
        if (!map.TryGetValue(keyName, out string? encoded) || string.IsNullOrWhiteSpace(encoded))
        {
            return null;
        }

        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        try
        {
            byte[] protectedBytes = Convert.FromBase64String(encoded);
            byte[] plainBytes = UnprotectWindows(protectedBytes);
            string plain = Encoding.UTF8.GetString(plainBytes);
            Array.Clear(plainBytes, 0, plainBytes.Length);
            return string.IsNullOrWhiteSpace(plain) ? null : plain;
        }
        catch
        {
            return null;
        }
    }

    public string? SaveSecret(string keyName, string secret)
    {
        if (string.IsNullOrWhiteSpace(keyName))
        {
            return "Secret key name cannot be empty.";
        }

        if (string.IsNullOrWhiteSpace(secret))
        {
            return DeleteSecret(keyName);
        }

        if (!OperatingSystem.IsWindows())
        {
            return "Encrypted local API key storage requires Windows DPAPI.";
        }

        byte[] plainBytes = Encoding.UTF8.GetBytes(secret.Trim());
        try
        {
            byte[] protectedBytes = ProtectWindows(plainBytes);
            return ChangeMap(keyName, Convert.ToBase64String(protectedBytes));
        }
        catch (Exception ex)
        {
            return $"Could not encrypt API key: {ex.Message}";
        }
        finally
        {
            Array.Clear(plainBytes, 0, plainBytes.Length);
        }
    }

    public string? DeleteSecret(string keyName)
    {
        if (string.IsNullOrWhiteSpace(keyName))
        {
            return null;
        }

        return ChangeMap(keyName, null);
    }

    private string? ChangeMap(string keyName, string? value)
    {
        try
        {
            return LocalStoreFile.WithLock<string?>(_path, () =>
            {
                Dictionary<string, string> map = ReadMap(strict: true);
                if (value is not null) map[keyName] = value;
                else if (!map.Remove(keyName)) return null;

                if (map.Count > 0) return WriteMap(map);
                File.Delete(_path);
                return null;
            });
        }
        catch (Exception ex) when (LocalStoreFile.IsReadError(ex))
        {
            return "Could not update the local key store. Check access and file integrity.";
        }
    }

    private Dictionary<string, string> ReadMap(bool strict = false)
    {
        try
        {
            if (LocalStoreFile.ReadText(_path) is not { } text)
                return new(StringComparer.OrdinalIgnoreCase);

            var map = JsonSerializer.Deserialize<Dictionary<string, string>>(text)
                ?? throw new InvalidDataException("Invalid local key store.");
            return new(map, StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (!strict && LocalStoreFile.IsReadError(ex))
        {
            return new(StringComparer.OrdinalIgnoreCase);
        }
    }

    private string? WriteMap(Dictionary<string, string> map)
    {
        try
        {
            string? dir = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            AtomicFile.WriteAllText(_path, JsonSerializer.Serialize(map, JsonOptions));
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ex.Message;
        }
    }

    private const int CryptProtectUiForbidden = 0x1;

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int cbData;
        public IntPtr pbData;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(
        ref DataBlob pDataIn,
        string? szDataDescr,
        ref DataBlob pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        int dwFlags,
        out DataBlob pDataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(
        ref DataBlob pDataIn,
        IntPtr ppszDataDescr,
        ref DataBlob pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        int dwFlags,
        out DataBlob pDataOut);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr hMem);

    private static byte[] ProtectWindows(byte[] plainBytes)
    {
        GCHandle dataHandle = GCHandle.Alloc(plainBytes, GCHandleType.Pinned);
        GCHandle entropyHandle = GCHandle.Alloc(Entropy, GCHandleType.Pinned);
        DataBlob outBlob = default;
        try
        {
            var inBlob = new DataBlob { cbData = plainBytes.Length, pbData = dataHandle.AddrOfPinnedObject() };
            var entropyBlob = new DataBlob { cbData = Entropy.Length, pbData = entropyHandle.AddrOfPinnedObject() };

            if (!CryptProtectData(
                ref inBlob,
                "LabelForge AI API Key",
                ref entropyBlob,
                IntPtr.Zero,
                IntPtr.Zero,
                CryptProtectUiForbidden,
                out outBlob))
            {
                throw new InvalidOperationException(
                    $"Windows DPAPI CryptProtectData failed (Win32 error {Marshal.GetLastWin32Error()}).");
            }

            var result = new byte[outBlob.cbData];
            Marshal.Copy(outBlob.pbData, result, 0, outBlob.cbData);
            return result;
        }
        finally
        {
            if (outBlob.pbData != IntPtr.Zero)
            {
                LocalFree(outBlob.pbData);
            }

            dataHandle.Free();
            entropyHandle.Free();
        }
    }

    private static byte[] UnprotectWindows(byte[] protectedBytes)
    {
        GCHandle dataHandle = GCHandle.Alloc(protectedBytes, GCHandleType.Pinned);
        GCHandle entropyHandle = GCHandle.Alloc(Entropy, GCHandleType.Pinned);
        DataBlob outBlob = default;
        try
        {
            var inBlob = new DataBlob { cbData = protectedBytes.Length, pbData = dataHandle.AddrOfPinnedObject() };
            var entropyBlob = new DataBlob { cbData = Entropy.Length, pbData = entropyHandle.AddrOfPinnedObject() };

            if (!CryptUnprotectData(
                ref inBlob,
                IntPtr.Zero,
                ref entropyBlob,
                IntPtr.Zero,
                IntPtr.Zero,
                CryptProtectUiForbidden,
                out outBlob))
            {
                throw new InvalidOperationException(
                    $"Windows DPAPI CryptUnprotectData failed (Win32 error {Marshal.GetLastWin32Error()}).");
            }

            var result = new byte[outBlob.cbData];
            Marshal.Copy(outBlob.pbData, result, 0, outBlob.cbData);
            return result;
        }
        finally
        {
            if (outBlob.pbData != IntPtr.Zero)
            {
                LocalFree(outBlob.pbData);
            }

            dataHandle.Free();
            entropyHandle.Free();
        }
    }
}

/// <summary>In-memory secret store for tests, E2E runs, and isolated harnesses.</summary>
public sealed class InMemoryAiSecretStore : IAiSecretStore
{
    private readonly Dictionary<string, string> _secrets = new(StringComparer.OrdinalIgnoreCase);

    public bool HasSecret(string keyName) =>
        !string.IsNullOrWhiteSpace(keyName) &&
        _secrets.TryGetValue(keyName, out string? v) &&
        !string.IsNullOrWhiteSpace(v);

    public string? LoadSecret(string keyName) =>
        !string.IsNullOrWhiteSpace(keyName) && _secrets.TryGetValue(keyName, out string? v)
            ? v
            : null;

    public string? SaveSecret(string keyName, string secret)
    {
        if (string.IsNullOrWhiteSpace(keyName))
        {
            return "Secret key name cannot be empty.";
        }

        if (string.IsNullOrWhiteSpace(secret))
        {
            _secrets.Remove(keyName);
            return null;
        }

        _secrets[keyName] = secret.Trim();
        return null;
    }

    public string? DeleteSecret(string keyName)
    {
        if (!string.IsNullOrWhiteSpace(keyName))
        {
            _secrets.Remove(keyName);
        }

        return null;
    }
}
