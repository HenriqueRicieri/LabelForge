using System.Globalization;
using System.Text.RegularExpressions;

namespace LabelForge.Core.Printers;

/// <summary>Fallback classification used when a printer's exact firmware version cannot be
/// queried (for example behind a one-way Windows print queue).</summary>
public enum FirmwareGeneration
{
    Unknown = 0,
    LegacyPre14 = 1,
    Modern14OrLater = 2,
}

/// <summary>
/// Parsed Zebra firmware version of the form <c>V&lt;platform&gt;.&lt;major&gt;.&lt;minor&gt;[.&lt;patch&gt;][suffix]</c>
/// (for example <c>V53.17.16Z</c>, <c>V60.14.1Z</c>, <c>V60.13.0.12ZB</c>, <c>V56.11.4</c>).
/// In Zebra's numbering, the second segment (<see cref="Major"/>) identifies the ZPL feature
/// generation (for example x.14 for <c>^CI28</c> UTF-8 and <c>^FO/^FT</c> justification,
/// x.16 for <c>^CI31+</c> and <c>^BX</c> aspect ratio).
/// </summary>
public sealed record PrinterFirmwareVersion(
    string Raw,
    int Platform,
    int Major,
    int Minor,
    int Patch = 0)
{
    private static readonly Regex Pattern = new(
        @"^\s*[Vv]?(?<platform>\d+)\.(?<major>\d+)(?:\.(?<minor>\d+))?(?:\.(?<patch>\d+))?[A-Za-z0-9_-]*\s*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>Parses a Zebra firmware string. Unknown or malformed strings return null
    /// and are never assumed to be new.</summary>
    public static PrinterFirmwareVersion? TryParse(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        Match match = Pattern.Match(raw);
        if (!match.Success)
        {
            return null;
        }

        if (!int.TryParse(match.Groups["platform"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int platform) ||
            !int.TryParse(match.Groups["major"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int major))
        {
            return null;
        }

        int minor = match.Groups["minor"].Success &&
                    int.TryParse(match.Groups["minor"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int m)
            ? m
            : 0;
        int patch = match.Groups["patch"].Success &&
                    int.TryParse(match.Groups["patch"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int p)
            ? p
            : 0;

        return new PrinterFirmwareVersion(raw.Trim(), platform, major, minor, patch);
    }

    /// <summary>True when this firmware's feature generation (<c>major.minor.patch</c>) is
    /// at least the requested minimum.</summary>
    public bool IsAtLeast(int minMajor, int minMinor = 0, int minPatch = 0)
    {
        if (Major != minMajor)
        {
            return Major > minMajor;
        }

        if (Minor != minMinor)
        {
            return Minor > minMinor;
        }

        return Patch >= minPatch;
    }

    /// <summary>Evaluates whether <paramref name="profile"/> supports a feature requiring
    /// <c>x.{minMajor}.{minMinor}.{minPatch}</c>. Returns <c>null</c> when firmware is unknown.</summary>
    public static bool? Supports(PrinterProfile? profile, int minMajor, int minMinor = 0, int minPatch = 0)
    {
        if (profile is null || profile.IsAny)
        {
            return null;
        }

        if (TryParse(profile.Firmware) is { } parsed)
        {
            return parsed.IsAtLeast(minMajor, minMinor, minPatch);
        }

        return profile.FirmwareFallback switch
        {
            FirmwareGeneration.LegacyPre14 => minMajor >= 14 ? false : null,
            FirmwareGeneration.Modern14OrLater => minMajor < 14 || (minMajor == 14 && minMinor == 0 && minPatch == 0)
                ? true
                : null,
            _ => null,
        };
    }

    /// <summary>True when the profile is known (or marked) to be older than firmware x.14,
    /// where <c>^CI28</c> UTF-8 is unsupported and Legacy CP850 should be used.</summary>
    public static bool RecommendsLegacy850(PrinterProfile? profile) =>
        Supports(profile, 14) == false;
}
