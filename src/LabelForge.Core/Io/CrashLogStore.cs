using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace LabelForge.Core.Io;

/// <summary>
/// Size-capped local rotating crash log under <see cref="UserDataPaths"/>. Records only
/// runtime metadata and exception details; never writes label content, ZPL or sample data.
/// </summary>
public sealed class CrashLogStore
{
    public const int DefaultMaxFileBytes = 256 * 1024;
    public const int DefaultMaxFiles = 5;
    private const string ActiveFileName = "labelforge.log";
    private const int MaxInnerDepth = 5;

    private readonly object _sync = new();
    private readonly int _maxFileBytes;
    private readonly int _maxFiles;

    public static CrashLogStore Default { get; } = new();

    public CrashLogStore(
        string? directoryPath = null,
        int maxFileBytes = DefaultMaxFileBytes,
        int maxFiles = DefaultMaxFiles)
    {
        DirectoryPath = string.IsNullOrWhiteSpace(directoryPath)
            ? UserDataPaths.FilePath("logs")
            : directoryPath;
        _maxFileBytes = Math.Max(maxFileBytes, 256);
        _maxFiles = Math.Clamp(maxFiles, 1, 20);
    }

    public string DirectoryPath { get; }

    public string ActiveLogPath => Path.Combine(DirectoryPath, ActiveFileName);

    /// <summary>Creates the log directory if it does not exist and returns its path.</summary>
    public string EnsureDirectory()
    {
        Directory.CreateDirectory(DirectoryPath);
        return DirectoryPath;
    }

    /// <summary>Formats one crash entry using invariant timestamps and zero label data.</summary>
    public static string FormatEntry(
        string source,
        Exception exception,
        string appVersion,
        DateTimeOffset? timestamp = null)
    {
        ArgumentNullException.ThrowIfNull(exception);

        DateTimeOffset utc = (timestamp ?? DateTimeOffset.UtcNow).ToUniversalTime();
        var sb = new StringBuilder(512);
        sb.AppendLine("=== LabelForge Unhandled Exception ===");
        sb.Append("Timestamp: ").AppendLine(utc.ToString("O", CultureInfo.InvariantCulture));
        sb.Append("Version: ").AppendLine(string.IsNullOrWhiteSpace(appVersion) ? "unknown" : appVersion.Trim());
        sb.Append("Source: ").AppendLine(string.IsNullOrWhiteSpace(source) ? "unknown" : source.Trim());
        sb.Append("OS: ").AppendLine(RuntimeInformation.OSDescription);
        sb.Append("Runtime: ").AppendLine(RuntimeInformation.FrameworkDescription);
        sb.Append("Architecture: ").AppendLine(RuntimeInformation.ProcessArchitecture.ToString());

        Exception? current = exception;
        int depth = 0;
        while (current is not null && depth <= MaxInnerDepth)
        {
            sb.Append(depth == 0 ? "Exception: " : $"InnerException[{depth}]: ")
              .Append(current.GetType().FullName ?? current.GetType().Name)
              .Append(": ")
              .AppendLine(current.Message);
            if (!string.IsNullOrWhiteSpace(current.StackTrace))
            {
                sb.AppendLine(current.StackTrace);
            }

            current = current.InnerException;
            depth++;
        }

        sb.AppendLine();
        return sb.ToString();
    }

    /// <summary>Appends one exception entry, rotating old files when the size cap is hit.
    /// Never throws: crash logging must not obscure or replace the original failure.</summary>
    public bool WriteException(
        string source,
        Exception exception,
        string appVersion,
        DateTimeOffset? timestamp = null)
    {
        if (exception is null)
        {
            return false;
        }

        string entry = FormatEntry(source, exception, appVersion, timestamp);
        byte[] bytes = Encoding.UTF8.GetBytes(entry);

        lock (_sync)
        {
            try
            {
                Directory.CreateDirectory(DirectoryPath);
                if (File.Exists(ActiveLogPath))
                {
                    long existing = new FileInfo(ActiveLogPath).Length;
                    if (existing > 0 && existing + bytes.Length > _maxFileBytes)
                    {
                        RotateLocked();
                    }
                }

                using var stream = new FileStream(ActiveLogPath, FileMode.Append, FileAccess.Write, FileShare.Read);
                stream.Write(bytes, 0, bytes.Length);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                return false;
            }
        }
    }

    private void RotateLocked()
    {
        if (_maxFiles <= 1)
        {
            if (File.Exists(ActiveLogPath))
            {
                File.Delete(ActiveLogPath);
            }
            return;
        }

        string oldest = ArchivedPath(_maxFiles - 1);
        if (File.Exists(oldest))
        {
            File.Delete(oldest);
        }

        for (int index = _maxFiles - 2; index >= 1; index--)
        {
            string from = ArchivedPath(index);
            if (File.Exists(from))
            {
                File.Move(from, ArchivedPath(index + 1), overwrite: true);
            }
        }

        if (File.Exists(ActiveLogPath))
        {
            File.Move(ActiveLogPath, ArchivedPath(1), overwrite: true);
        }
    }

    private string ArchivedPath(int index) =>
        Path.Combine(DirectoryPath, FormattableString.Invariant($"labelforge.{index}.log"));
}
