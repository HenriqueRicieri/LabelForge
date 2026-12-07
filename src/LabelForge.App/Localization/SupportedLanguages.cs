using System;
using System.Collections.Generic;
using System.Globalization;

namespace LabelForge.App.Localization;

/// <summary>
/// Supported UI language codes and system-culture resolution.
/// Language names are intentionally kept in their native script so a user who switched
/// into an unfamiliar language can always recognize their own language in the menu.
/// </summary>
public static class SupportedLanguages
{
    public const string Auto = "auto";
    public const string English = "en";
    public const string PortugueseBrazil = "pt-BR";
    public const string Spanish = "es";

    public static IReadOnlyList<string> ExplicitCodes { get; } =
    [
        English,
        PortugueseBrazil,
        Spanish,
    ];

    public static string Normalize(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return Auto;
        }

        string trimmed = code.Trim();
        if (trimmed.Equals(Auto, StringComparison.OrdinalIgnoreCase))
        {
            return Auto;
        }

        if (trimmed.Equals(English, StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("en-", StringComparison.OrdinalIgnoreCase))
        {
            return English;
        }

        if (trimmed.Equals(PortugueseBrazil, StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("pt", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("pt-", StringComparison.OrdinalIgnoreCase))
        {
            return PortugueseBrazil;
        }

        if (trimmed.Equals(Spanish, StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("es-", StringComparison.OrdinalIgnoreCase))
        {
            return Spanish;
        }

        return Auto;
    }

    public static string ResolveEffectiveCode(string? preference, CultureInfo? systemCulture = null)
    {
        string normalized = Normalize(preference);
        if (!normalized.Equals(Auto, StringComparison.Ordinal))
        {
            return normalized;
        }

        string osName = (systemCulture ?? CultureInfo.CurrentUICulture).Name;
        if (osName.Equals("pt", StringComparison.OrdinalIgnoreCase) ||
            osName.StartsWith("pt-", StringComparison.OrdinalIgnoreCase))
        {
            return PortugueseBrazil;
        }

        if (osName.Equals("es", StringComparison.OrdinalIgnoreCase) ||
            osName.StartsWith("es-", StringComparison.OrdinalIgnoreCase))
        {
            return Spanish;
        }

        return English;
    }

    public static CultureInfo GetCulture(string effectiveCode) => effectiveCode switch
    {
        PortugueseBrazil => CultureInfo.GetCultureInfo("pt-BR"),
        Spanish => CultureInfo.GetCultureInfo("es"),
        _ => CultureInfo.InvariantCulture,
    };
}
