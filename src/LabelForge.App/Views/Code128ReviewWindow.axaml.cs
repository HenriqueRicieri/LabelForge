using Avalonia.Controls;
using Avalonia.Interactivity;
using LabelForge.App.Localization;

namespace LabelForge.App.Views;

public partial class Code128ReviewWindow : Window
{
    public Code128ReviewWindow()
    {
        InitializeComponent();
        Opened += (_, _) => CancelButton.Focus();
    }

    internal Code128ReviewWindow(string name, int count) : this()
    {
        FileName.Text = name;
        AffectedFields.Text = count == 1
            ? Localizer.T("Code128Review.Single")
            : Localizer.F("Code128Review.Multiple", count);
    }

    private void OnWithoutDigit(object? sender, RoutedEventArgs e) => Close(false);

    private void OnWithDigit(object? sender, RoutedEventArgs e) => Close(true);

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(null);
}
