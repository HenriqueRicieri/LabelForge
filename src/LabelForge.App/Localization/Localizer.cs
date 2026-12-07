using System;
using System.ComponentModel;
using System.Globalization;
using System.Resources;

namespace LabelForge.App.Localization;

/// <summary>
/// Runtime UI string lookup backed by embedded .resx resources.
/// Passes the selected UI culture explicitly to <see cref="ResourceManager"/> without
/// mutating <see cref="CultureInfo.CurrentCulture"/> so numeric formatting, ZPL output,
/// and CSV/JSON parsing remain invariant across all languages.
/// </summary>
public sealed class Localizer : INotifyPropertyChanged
{
    public static Localizer Instance { get; } = new();

    private readonly ResourceManager _resources =
        new("LabelForge.App.Resources.Strings", typeof(Localizer).Assembly);

    private string _effectiveLanguage = SupportedLanguages.English;
    private CultureInfo _culture = CultureInfo.InvariantCulture;

    public string CurrentLanguage => _effectiveLanguage;

    public CultureInfo CurrentCulture => _culture;

    public event PropertyChangedEventHandler? PropertyChanged;

    public event Action<string>? LanguageChanged;

    public string this[string key] => Get(key);

    public string Get(string key)
    {
        if (string.IsNullOrEmpty(key))
        {
            return string.Empty;
        }

        string? value = _resources.GetString(key, _culture);
        if (!string.IsNullOrEmpty(value))
        {
            return value;
        }

        value = _resources.GetString(key, CultureInfo.InvariantCulture);
        return !string.IsNullOrEmpty(value) ? value : key;
    }

    public string Format(string key, params object?[] args)
    {
        string template = Get(key);
        if (args.Length == 0)
        {
            return template;
        }

        try
        {
            return string.Format(CultureInfo.InvariantCulture, template, args);
        }
        catch (FormatException)
        {
            return template;
        }
    }

    public static string T(string key) => Instance.Get(key);

    public static string F(string key, params object?[] args) => Instance.Format(key, args);

    public void SetLanguage(string? preference, CultureInfo? systemCulture = null)
    {
        string effective = SupportedLanguages.ResolveEffectiveCode(preference, systemCulture);
        if (string.Equals(_effectiveLanguage, effective, StringComparison.Ordinal))
        {
            return;
        }

        _effectiveLanguage = effective;
        _culture = SupportedLanguages.GetCulture(effective);

        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CurrentLanguage)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item"));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
        LanguageChanged?.Invoke(_effectiveLanguage);
    }
}
