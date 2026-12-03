using System.Globalization;
using LabelForge.Core.Checks;
using LabelForge.Core.Model;
using LabelForge.Core.Zpl;

namespace LabelForge.Core.Printers;

/// <summary>One ZPL feature gated by Zebra firmware generation, citing the ZPL II
/// Programming Guide page where the requirement is documented.</summary>
public sealed record FirmwareRule(
    string Id,
    string Feature,
    int MinMajor,
    int MinMinor,
    int MinPatch,
    string ManualPage)
{
    public string MinimumVersionLabel => MinPatch > 0
        ? FormattableString.Invariant($"x.{MinMajor}.{MinMinor}.{MinPatch}")
        : MinMinor > 0
            ? FormattableString.Invariant($"x.{MinMajor}.{MinMinor}")
            : FormattableString.Invariant($"x.{MinMajor}");
}

/// <summary>
/// Firmware compatibility rules collected directly from the Zebra ZPL II Programming Guide.
/// Every rule cites its source page. Warnings never block printing.
/// </summary>
public static class FirmwareRules
{
    public static readonly FirmwareRule CiUtf8 = new(
        "ci.utf8",
        "UTF-8/UTF-16 encoding (^CI28-^CI30)",
        14, 0, 0,
        "ZPL II Programming Guide, p. 157");

    public static readonly FirmwareRule CiExtendedCodePages = new(
        "ci.extended",
        "Extended code pages (^CI31-^CI36)",
        16, 0, 0,
        "ZPL II Programming Guide, p. 157");

    public static readonly FirmwareRule CiRemap = new(
        "ci.remap",
        "^CI character remapping (s1,d1,...)",
        14, 0, 0,
        "ZPL II Programming Guide, p. 155");

    public static readonly FirmwareRule BxUnderscoreEscape = new(
        "bx.underscore_escape",
        "^BX default '_' escape sequence",
        13, 0, 12,
        "ZPL II Programming Guide, pp. 145, 147");

    public static readonly FirmwareRule BxRectangular = new(
        "bx.rectangular",
        "^BX rectangular aspect ratio (a=2)",
        16, 5, 0,
        "ZPL II Programming Guide, p. 145");

    public static readonly FirmwareRule FoJustification = new(
        "fo.justification",
        "^FO justification parameter (z)",
        14, 0, 0,
        "ZPL II Programming Guide, p. 201");

    public static readonly FirmwareRule FtJustification = new(
        "ft.justification",
        "^FT justification parameter (z)",
        14, 0, 0,
        "ZPL II Programming Guide, pp. 205-206");

    public static IReadOnlyList<FirmwareRule> All { get; } =
    [
        CiUtf8,
        CiExtendedCodePages,
        CiRemap,
        BxUnderscoreEscape,
        BxRectangular,
        FoJustification,
        FtJustification,
    ];

    /// <summary>Checks the ZPL generated from <paramref name="document"/> against
    /// <paramref name="profile"/>'s firmware.</summary>
    public static IReadOnlyList<LabelFinding> CheckDocument(LabelDocument document, PrinterProfile? profile)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (profile is null || profile.IsAny)
        {
            return [];
        }

        string zpl = new ZplGenerator().Generate(document);
        return CheckZpl(zpl, profile);
    }

    /// <summary>Checks raw ZPL commands against <paramref name="profile"/>'s firmware and
    /// returns one warning per gated feature that the profile does not support.</summary>
    public static IReadOnlyList<LabelFinding> CheckZpl(string zpl, PrinterProfile? profile)
    {
        ArgumentNullException.ThrowIfNull(zpl);
        if (profile is null || profile.IsAny)
        {
            return [];
        }

        var triggered = new List<FirmwareRule>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        void RecordIfUnsupported(FirmwareRule rule)
        {
            if (seen.Contains(rule.Id))
            {
                return;
            }

            if (PrinterFirmwareVersion.Supports(profile, rule.MinMajor, rule.MinMinor, rule.MinPatch) == false)
            {
                seen.Add(rule.Id);
                triggered.Add(rule);
            }
        }

        foreach (ZplCommand cmd in ZplCommandReader.Read(zpl))
        {
            if (cmd.Prefix != '^')
            {
                continue;
            }

            switch (cmd.Code)
            {
                case "CI":
                    CheckCi(cmd.Parameters, RecordIfUnsupported);
                    break;
                case "BX":
                    CheckBx(cmd.Parameters, RecordIfUnsupported);
                    break;
                case "FO":
                    if (HasThirdArgument(cmd.Parameters))
                    {
                        RecordIfUnsupported(FoJustification);
                    }
                    break;
                case "FT":
                    if (HasThirdArgument(cmd.Parameters))
                    {
                        RecordIfUnsupported(FtJustification);
                    }
                    break;
            }
        }

        if (triggered.Count == 0)
        {
            return [];
        }

        string fwLabel = !string.IsNullOrWhiteSpace(profile.Firmware)
            ? profile.Firmware.Trim()
            : "pre-x.14";

        return triggered
            .Select(rule => new LabelFinding(
                FindingCodes.PrinterFirmware,
                FindingSeverity.Warning,
                [],
                $"{rule.Feature} requires firmware {rule.MinimumVersionLabel}+ (profile '{profile.ModelName}' is {fwLabel}; {rule.ManualPage})."))
            .ToArray();
    }

    private static void CheckCi(string args, Action<FirmwareRule> record)
    {
        string[] parts = args.Split(',');
        if (parts.Length == 0 ||
            !int.TryParse(parts[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int set))
        {
            return;
        }

        if (set is >= 28 and <= 30)
        {
            record(CiUtf8);
        }
        else if (set is >= 31 and <= 36)
        {
            record(CiExtendedCodePages);
        }

        if (set is >= 0 and <= 13 && parts.Length >= 3)
        {
            record(CiRemap);
        }
    }

    private static void CheckBx(string args, Action<FirmwareRule> record)
    {
        string[] parts = args.Split(',');
        // ^BXo,h,s,c,r,f,g,a -> index 7 is aspect ratio 'a' (2 = rectangular).
        if (parts.Length >= 8 && parts[7].Trim() == "2")
        {
            record(BxRectangular);
        }
    }

    private static bool HasThirdArgument(string args)
    {
        string[] parts = args.Split(',');
        return parts.Length >= 3 && !string.IsNullOrWhiteSpace(parts[2]);
    }
}
