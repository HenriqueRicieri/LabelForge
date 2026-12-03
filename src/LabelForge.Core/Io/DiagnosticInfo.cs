using System.Globalization;
using System.Text;

namespace LabelForge.Core.Io;

/// <summary>
/// Builds a concise plain-text environment summary for Help > Copy Diagnostic Info so bug
/// reports carry exact build, runtime and display-scaling facts without leaking label data.
/// </summary>
public static class DiagnosticInfo
{
    public static string Format(
        string appVersion,
        string osDescription,
        string frameworkDescription,
        string processArchitecture,
        double? renderScaling,
        string? printerProfile,
        string? logsDirectory)
    {
        var sb = new StringBuilder(256);
        sb.Append("LabelForge: ").AppendLine(string.IsNullOrWhiteSpace(appVersion) ? "unknown" : appVersion.Trim());
        sb.Append("OS: ").AppendLine(string.IsNullOrWhiteSpace(osDescription) ? "unknown" : osDescription.Trim());
        sb.Append("Runtime: ").AppendLine(string.IsNullOrWhiteSpace(frameworkDescription) ? "unknown" : frameworkDescription.Trim());
        sb.Append("Architecture: ").AppendLine(string.IsNullOrWhiteSpace(processArchitecture) ? "unknown" : processArchitecture.Trim());
        if (renderScaling is { } scale && scale > 0)
        {
            sb.Append("Display scaling: ")
              .Append(scale.ToString("0.##", CultureInfo.InvariantCulture))
              .AppendLine("x");
        }

        if (!string.IsNullOrWhiteSpace(printerProfile))
        {
            sb.Append("Printer profile: ").AppendLine(printerProfile.Trim());
        }

        if (!string.IsNullOrWhiteSpace(logsDirectory))
        {
            sb.Append("Logs directory: ").AppendLine(logsDirectory.Trim());
        }

        return sb.ToString().TrimEnd();
    }
}
