using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LabelForge.App.ViewModels;
using LabelForge.App.Views;
using LabelForge.Core.Editing;
using LabelForge.Core.Model;
using SkiaSharp;

internal static class PropertyEditorChecks
{
    public static void Run(MainWindow window, DesignerViewModel designer, Action<string, bool> check, Action<int> pump)
    {
        window.Width = 1024;
        window.Height = 640;
        var inspector = window.FindControl<DesignerView>("DesignerPane")!.InspectorPane;
        var scroll = inspector.FindControl<ScrollViewer>("PropertiesScroll")!;
        var content = inspector.FindControl<ContentControl>("PropertiesContent")!;
        var name = inspector.FindControl<TextBox>("ElementNameInput")!;
        var appearance = scroll.GetVisualDescendants().OfType<Expander>().Last();
        using var bitmap = new SKBitmap(16, 16);
        bitmap.Erase(SKColors.Black);
        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        Element[] fields =
        [
            new TextElement { Text = "##LOT##", BlockWidthDots = 240 },
            new BarcodeElement { Data = "123456" },
            new QrCodeElement { Data = "LOT" },
            new DataMatrixElement { Data = "LOT" },
            new Pdf417Element { Data = "LOT" },
            new LineElement(), new BoxElement(), new EllipseElement(), new DiagonalLineElement(),
            new ImageElement { ImageData = png.ToArray(), SourcePixelWidth = 16, SourcePixelHeight = 16 }
        ];
        var document = new LabelDocument { WidthMm = 100, HeightMm = 60, Dpmm = 8, Elements = [.. fields] };
        for (int i = 0; i < document.Elements.Count; i++)
        {
            document.Elements[i].ZOrder = i;
            document.Elements[i].Name = $"Item {i}";
        }
        document.Elements[0].GroupId = document.Elements[1].GroupId = Guid.NewGuid();
        document.Elements[0].IsLocked = true;
        designer.LoadDocument(document, path: null);
        void WaitForSource(Func<bool> ready)
        {
            pump(100);
            for (int attempt = 0; attempt < 30 && !ready(); attempt++) pump(50);
        }
        WaitForSource(() => designer.GeneratedZpl.Contains("##LOT##", StringComparison.Ordinal));
        string original = designer.GeneratedZpl;
        check("Synthetic label rendered before editing", original.Contains("##LOT##", StringComparison.Ordinal));
        for (int i = 0; i < document.Elements.Count; i++)
        {
            var element = designer.Document.Elements[i];
            string type = element.GetType().Name;
            designer.Selection.Set(element);
            pump(180);
            var editor = designer.SelectionProperties!;
            editor.UseDots = true;
            pump(100);
            check($"{type} opens at the field name", name.Text == element.Name && scroll.Offset.Y == 0 &&
                name.TranslatePoint(default, scroll) is { } p && p.Y >= 0 && p.Y < scroll.Viewport.Height);
            var input = content.GetVisualDescendants().OfType<NumericUpDown>().First(n => n.IsEffectivelyVisible);
            input.BringIntoView();
            pump(100);
            check($"{type} primary measurement is reachable", input.IsEffectivelyEnabled &&
                input.TranslatePoint(default, scroll) is { } pos && pos.Y >= 0 && pos.Y + input.Bounds.Height <= scroll.Viewport.Height);
            input.SetCurrentValue(NumericUpDown.ValueProperty, input.Value + 1);
            WaitForSource(() => designer.GeneratedZpl != original);
            check($"{type} edits model and generated source", designer.GeneratedZpl != original &&
                input.Value == (element switch
                {
                    TextElement t => t.FontHeightDots,
                    BarcodeElement b => b.HeightDots,
                    QrCodeElement q => q.Magnification,
                    DataMatrixElement m => m.ModuleSizeDots,
                    Pdf417Element f => f.DataColumns,
                    LineElement l => l.LengthDots,
                    BoxElement b => b.WidthDots,
                    EllipseElement e => e.WidthDots,
                    DiagonalLineElement d => d.WidthDots,
                    ImageElement image => image.WidthDots,
                    _ => throw new InvalidOperationException()
                }));
            scroll.ScrollToEnd();
            pump(100);
            double offset = scroll.Offset.Y;
            designer.UndoCommand.Execute(null);
            WaitForSource(() => designer.GeneratedZpl == original);
            check($"{type} undo keeps the same field in view", offset > 0 && Math.Abs(scroll.Offset.Y - offset) < 1);
            check($"{type} undo restores source and selection", designer.GeneratedZpl == original &&
                designer.SelectedElement?.Id == element.Id && !designer.CanUndo);
            appearance.IsExpanded = true;
            pump(250);
            scroll.ScrollToEnd();
            pump(100);
            check($"{type} appearance controls remain accessible", scroll.Offset.Y > 0 &&
                appearance.GetVisualDescendants().OfType<CheckBox>().Count(c => c.IsEffectivelyVisible &&
                    c.TranslatePoint(default, scroll) is { } point && point.Y >= 0 &&
                    point.Y + c.Bounds.Height <= scroll.Viewport.Height) == 3);
        }
        var items = designer.Document.Elements;
        designer.Selection.SetMany([items[0], items[1]]);
        pump(150);
        check("Locked mixed group hides individual editors and holds both members",
            designer.HasMultiSelection && designer.SelectionProperties is null && !name.IsEffectivelyVisible &&
            Groups.IsHeld(designer.Document, items[1]) && designer.GeneratedZpl == original && !designer.CanUndo);
    }
}
