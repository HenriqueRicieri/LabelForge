using System;
using System.Collections.Generic;
using System.Linq;

namespace LabelForge.Core.Rendering;

/// <summary>
/// How a ZPL command reported as unrecognized by the offline renderer relates to
/// LabelForge and the preview. BinaryKits only draws visual field commands, so it
/// reports sizing (^PW/^LL) and printer-setup (^PQ/^MD/^PR/^MM/^MN) commands as
/// unknown even though LabelForge handles sizing and printers run setup commands.
/// </summary>
public enum ZplCommandCategory
{
    /// <summary>Handled directly by LabelForge outside the offline renderer.</summary>
    HandledByApp,

    /// <summary>Standard non-visual printer or job control command.</summary>
    PrinterControl,

    /// <summary>Visual command affecting physical print output that the offline preview
    /// does not simulate (for example ^PM mirror or ^PO invert).</summary>
    NotDrawnInPreview,

    /// <summary>Command genuinely unsupported or unrecognized.</summary>
    Unsupported,
}

/// <summary>Classified breakdown of commands reported by <see cref="RenderResult.UnknownCommands"/>.</summary>
public sealed record ZplCommandSummary(
    IReadOnlyList<string> HandledByApp,
    IReadOnlyList<string> PrinterControl,
    IReadOnlyList<string> NotDrawnInPreview,
    IReadOnlyList<string> Unsupported)
{
    public bool HasUnsupported => Unsupported.Count > 0;

    public bool HasPreviewGaps => NotDrawnInPreview.Count > 0;
}

/// <summary>
/// Classifies raw ZPL command tokens reported in <see cref="RenderResult.UnknownCommands"/>
/// so the viewer and raw-ZPL checks separate LabelForge-handled commands and non-visual
/// printer controls from genuine unsupported commands.
/// </summary>
public static class ZplCommandDiagnostics
{
    private static readonly HashSet<string> HandledPrefixes = new(StringComparer.OrdinalIgnoreCase)
    {
        "^PW",
        "^LL",
        "^CI",
        "^LH",
        "^MC",
    };

    private static readonly HashSet<string> PrinterControlPrefixes = new(StringComparer.OrdinalIgnoreCase)
    {
        "^PQ",
        "^MD",
        "^SD",
        "~SD",
        "^PR",
        "^MM",
        "^MN",
        "^MT",
        "^LT",
        "^LS",
        "^PF",
        "^JM",
        "^FX",
        "^XB",
        "^SZ",
        "^CO",
        "^ID",
        "^XA",
        "^XZ",
        "~TA",
        "~JS",
        "~JA",
        "~JB",
        "~JC",
        "~HS",
        "~HI",
    };

    private static readonly HashSet<string> NotDrawnPrefixes = new(StringComparer.OrdinalIgnoreCase)
    {
        "^PM",
        "^PO",
        "^MU",
        "^IS",
        "^IL",
        "^FC",
    };

    /// <summary>Classifies a single ZPL command token such as "^PW800" or "^RFW,H".</summary>
    public static ZplCommandCategory ClassifyCommand(string command)
    {
        if (string.IsNullOrWhiteSpace(command))
        {
            return ZplCommandCategory.Unsupported;
        }

        string trimmed = command.Trim();
        if (trimmed.Length < 3 || (trimmed[0] != '^' && trimmed[0] != '~'))
        {
            return ZplCommandCategory.Unsupported;
        }

        string prefix = trimmed[..3];
        if (HandledPrefixes.Contains(prefix))
        {
            return ZplCommandCategory.HandledByApp;
        }

        if (PrinterControlPrefixes.Contains(prefix))
        {
            return ZplCommandCategory.PrinterControl;
        }

        if (NotDrawnPrefixes.Contains(prefix))
        {
            return ZplCommandCategory.NotDrawnInPreview;
        }

        return ZplCommandCategory.Unsupported;
    }

    /// <summary>Groups distinct unrecognized commands by <see cref="ZplCommandCategory"/>,
    /// preserving first-seen order.</summary>
    public static ZplCommandSummary Classify(IEnumerable<string> unknownCommands)
    {
        ArgumentNullException.ThrowIfNull(unknownCommands);

        var handled = new List<string>();
        var control = new List<string>();
        var notDrawn = new List<string>();
        var unsupported = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (string raw in unknownCommands)
        {
            string trimmed = (raw ?? string.Empty).Trim();
            if (trimmed.Length == 0 || !seen.Add(trimmed))
            {
                continue;
            }

            switch (ClassifyCommand(trimmed))
            {
                case ZplCommandCategory.HandledByApp:
                    handled.Add(trimmed);
                    break;
                case ZplCommandCategory.PrinterControl:
                    control.Add(trimmed);
                    break;
                case ZplCommandCategory.NotDrawnInPreview:
                    notDrawn.Add(trimmed);
                    break;
                default:
                    unsupported.Add(trimmed);
                    break;
            }
        }

        return new ZplCommandSummary(handled, control, notDrawn, unsupported);
    }

    /// <summary>Formats a concise single-line summary for the viewer diagnostics bar.</summary>
    public static string FormatStatusLine(ZplCommandSummary summary, int maxListed = 12)
    {
        ArgumentNullException.ThrowIfNull(summary);

        var parts = new List<string>();
        if (summary.Unsupported.Count > 0)
        {
            parts.Add($"{summary.Unsupported.Count} unsupported: {FormatList(summary.Unsupported, maxListed)}");
        }

        if (summary.NotDrawnInPreview.Count > 0)
        {
            parts.Add($"Not drawn in preview: {FormatList(summary.NotDrawnInPreview, maxListed)}");
        }

        return parts.Count > 0 ? string.Join(" · ", parts) : "All commands supported";
    }

    /// <summary>Formats an optional detail tooltip describing every classified command group.</summary>
    public static string FormatDetailsTooltip(ZplCommandSummary summary, int maxListed = 24)
    {
        ArgumentNullException.ThrowIfNull(summary);

        var lines = new List<string>();
        if (summary.Unsupported.Count > 0)
        {
            lines.Add($"Unsupported: {FormatList(summary.Unsupported, maxListed)}");
        }

        if (summary.NotDrawnInPreview.Count > 0)
        {
            lines.Add($"Not drawn by offline preview: {FormatList(summary.NotDrawnInPreview, maxListed)}");
        }

        if (summary.HandledByApp.Count > 0)
        {
            lines.Add($"Handled by LabelForge: {FormatList(summary.HandledByApp, maxListed)}");
        }

        if (summary.PrinterControl.Count > 0)
        {
            lines.Add($"Printer control (non-visual): {FormatList(summary.PrinterControl, maxListed)}");
        }

        return lines.Count > 0 ? string.Join(Environment.NewLine, lines) : "All ZPL commands rendered by the offline preview.";
    }

    private static string FormatList(IReadOnlyList<string> items, int maxListed)
    {
        if (items.Count <= maxListed)
        {
            return string.Join(", ", items);
        }

        return $"{string.Join(", ", items.Take(maxListed))}, +{items.Count - maxListed} more";
    }
}
