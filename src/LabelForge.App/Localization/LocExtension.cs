using System;
using System.Collections.Generic;
using System.Globalization;
using Avalonia;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Markup.Xaml;

namespace LabelForge.App.Localization;

/// <summary>
/// XAML markup extension that binds to a localized resource string and refreshes
/// automatically when <see cref="Localizer.Instance"/> changes language.
/// Usage: <c>Text="{loc:T Menu.File}"</c>.
/// </summary>
public sealed class TExtension : MarkupExtension
{
    public TExtension()
    {
    }

    public TExtension(string key) => Key = key;

    public string Key { get; set; } = string.Empty;

    public override object ProvideValue(IServiceProvider serviceProvider) =>
        new ReflectionBinding($"[{Key}]")
        {
            Source = Localizer.Instance,
            Mode = BindingMode.OneWay,
        };
}

/// <summary>
/// Formats a localized template string (first binding value) with one or more dynamic
/// values (remaining binding values) using invariant number formatting.
/// </summary>
public sealed class LocFormatConverter : IMultiValueConverter
{
    public static LocFormatConverter Instance { get; } = new();

    public object? Convert(IList<object?> values, Type targetType, object? parameter, CultureInfo culture)
    {
        if (values.Count == 0 || values[0] is not string template)
        {
            return string.Empty;
        }

        if (values.Count == 1)
        {
            return template;
        }

        object?[] args = new object?[values.Count - 1];
        for (int i = 1; i < values.Count; i++)
        {
            args[i - 1] = values[i] is UnsetValueType ? string.Empty : values[i];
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
}
