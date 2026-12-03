using System;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace LabelForge.App.Views;

public sealed record GridTableDialogResult(
    int Rows,
    int Columns,
    double WidthMm,
    double HeightMm,
    int OuterBorderDots,
    int InnerDividerDots);

public partial class GridTableWindow : Window
{
    public GridTableWindow()
        : this(80, 30)
    {
    }

    public GridTableWindow(double defaultWidthMm, double defaultHeightMm)
    {
        InitializeComponent();
        WidthCmInput.Value = (decimal)Math.Round(Math.Clamp(defaultWidthMm / 10.0, 0.5, 30.0), 2);
        HeightCmInput.Value = (decimal)Math.Round(Math.Clamp(defaultHeightMm / 10.0, 0.5, 30.0), 2);
    }

    private void OnInsert(object? sender, RoutedEventArgs e)
    {
        int rows = (int)(RowsInput.Value ?? 3);
        int cols = (int)(ColumnsInput.Value ?? 2);
        double widthMm = (double)(WidthCmInput.Value ?? 8m) * 10.0;
        double heightMm = (double)(HeightCmInput.Value ?? 3m) * 10.0;
        int outer = (int)(OuterBorderInput.Value ?? 2);
        int inner = (int)(InnerDividerInput.Value ?? 1);

        Close(new GridTableDialogResult(rows, cols, widthMm, heightMm, outer, inner));
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(null);
}
