using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LabelForge.App.Controls;
using LabelForge.App.ViewModels;
using LabelForge.App.Views;
using LabelForge.Core.Model;

internal static class TransformGestureChecks
{
    public static void Run(MainWindow window, DesignerViewModel designer, Action<string, bool> check)
    {
        var canvas = window.GetVisualDescendants().OfType<DesignerView>().Single()
            .FindControl<DesignerCanvas>("Canvas")!;
        var snapping = (designer.SnapToGrid, designer.SnapToGuides, designer.SnapToObjects);
        designer.SnapToGrid = designer.SnapToGuides = designer.SnapToObjects = false;
        try
        {
            foreach (bool vertical in new[] { true, false })
            {
                string axis = vertical ? "Vertical" : "Horizontal";
                var preciseGuides = LoadGuide(vertical);
                Point ruler = GuideRuler(vertical, 203);
                window.MouseDown(ruler, MouseButton.Left);
                window.MouseUp(ruler, MouseButton.Left);
                window.MouseDown(ruler, MouseButton.Left);
                window.MouseUp(ruler, MouseButton.Left);
                check($"{axis} ruler double click keeps printer-dot position",
                    preciseGuides.SequenceEqual(new[] { 200, 203 }));

                if (vertical)
                {
                    var menuGuides = LoadGuide(vertical);
                    Point menuAt = GuideRuler(vertical, 205);
                    window.MouseDown(menuAt, MouseButton.Right);
                    window.MouseUp(menuAt, MouseButton.Right);
                    E2EPump.PumpFrequent(200);
                    Point itemAt = new(menuAt.X + 60, menuAt.Y + 21);
                    window.MouseDown(itemAt, MouseButton.Left);
                    window.MouseUp(itemAt, MouseButton.Left);
                    E2EPump.PumpFrequent(100);
                    check("Ruler menu inserts guide at printer-dot position",
                        menuGuides.SequenceEqual(new[] { 200, 205 }));
                }

                var guides = LoadGuide(vertical);
                window.MouseDown(GuideAt(vertical, 200), MouseButton.Left);
                window.MouseMove(GuideAt(vertical, 240), RawInputModifiers.LeftMouseButton);
                window.MouseUp(GuideAt(vertical, 280), MouseButton.Left);
                check($"{axis} guide commits the release position", guides.SequenceEqual(new[] { 280 }));
                designer.UndoCommand.Execute(null);
                var restored = vertical ? designer.Document.VerticalGuides : designer.Document.HorizontalGuides;
                check($"{axis} guide drag undoes to its start", restored.SequenceEqual(new[] { 200 }));
                designer.RedoCommand.Execute(null);
                restored = vertical ? designer.Document.VerticalGuides : designer.Document.HorizontalGuides;
                check($"{axis} guide drag redoes its release position", restored.SequenceEqual(new[] { 280 }));

                guides = LoadGuide(vertical);
                window.MouseDown(GuideAt(vertical, 200), MouseButton.Left);
                window.MouseMove(GuideAt(vertical, 240), RawInputModifiers.LeftMouseButton);
                window.MouseUp(GuideRuler(vertical, 280), MouseButton.Left);
                check($"{axis} guide released on its ruler is removed", guides.Count == 0);

                guides = LoadGuide(vertical);
                window.MouseDown(GuideAt(vertical, 200), MouseButton.Left);
                window.MouseMove(GuideRuler(vertical, 240), RawInputModifiers.LeftMouseButton);
                window.MouseUp(GuideAt(vertical, 280), MouseButton.Left);
                check($"{axis} guide released off its ruler is retained", guides.SequenceEqual(new[] { 280 }));

                guides = LoadGuide(vertical);
                string before = designer.SerializeDocument();
                bool undoBefore = designer.CanUndo;
                window.MouseDown(GuideAt(vertical, 204), MouseButton.Left);
                window.MouseMove(GuideAt(vertical, 204), RawInputModifiers.LeftMouseButton);
                window.MouseUp(GuideAt(vertical, 204), MouseButton.Left);
                check($"{axis} guide nearby click changes neither document nor undo",
                    designer.SerializeDocument() == before && designer.CanUndo == undoBefore);

                guides = LoadGuide(vertical);
                window.MouseDown(GuideAt(vertical, 204), MouseButton.Left);
                window.MouseMove(GuideAt(vertical, 244), RawInputModifiers.LeftMouseButton);
                window.MouseUp(GuideAt(vertical, 284), MouseButton.Left);
                check($"{axis} guide drag retains its grab offset", guides.SequenceEqual(new[] { 280 }));

                guides = LoadGuide(vertical);
                before = designer.SerializeDocument();
                undoBefore = designer.CanUndo;
                window.MouseDown(GuideAt(vertical, 200), MouseButton.Left);
                window.MouseMove(GuideAt(vertical, 240), RawInputModifiers.LeftMouseButton);
                window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                window.MouseUp(GuideAt(vertical, 280), MouseButton.Left);
                check($"{axis} guide Escape restores document and undo before release",
                    designer.SerializeDocument() == before && designer.CanUndo == undoBefore);
            }

            BoxElement box = LoadBox();
            window.MouseDown(At(280, 190), MouseButton.Left,
                RawInputModifiers.Control | RawInputModifiers.Alt);
            window.MouseMove(At(300, 190), RawInputModifiers.LeftMouseButton |
                RawInputModifiers.Control | RawInputModifiers.Alt);
            window.MouseUp(At(300, 190), MouseButton.Left,
                RawInputModifiers.Control | RawInputModifiers.Alt);
            check("Control resize keeps a single field centered",
                (box.X, box.WidthDots) == (180, 120));

            var textBounds = new ElementBoundsCalculator();
            var resizedText = LoadText();
            DotRect textBefore = textBounds.GetBounds(resizedText);
            DragTextHandle(
                textBefore.X + textBefore.Width / 2.0, textBefore.Y + textBefore.Height,
                textBefore.X + textBefore.Width / 2.0, textBefore.Y + textBefore.Height + 30);
            DotRect textAfter = textBounds.GetBounds(resizedText);
            check("Bottom text handle changes only font height",
                resizedText.FontHeightDots == 90 && resizedText.FontWidthDots == 60 &&
                textAfter.Width == textBefore.Width && textAfter.Y == textBefore.Y);

            resizedText = LoadText();
            textBefore = textBounds.GetBounds(resizedText);
            DragTextHandle(
                textBefore.X + textBefore.Width, textBefore.Y + textBefore.Height / 2.0,
                textBefore.X + textBefore.Width + 40, textBefore.Y + textBefore.Height / 2.0);
            textAfter = textBounds.GetBounds(resizedText);
            check("Right text handle changes only character width",
                resizedText.FontHeightDots == 60 && resizedText.FontWidthDots > 60 &&
                textAfter.Height == textBefore.Height && textAfter.X == textBefore.X);

            resizedText = LoadText();
            textBefore = textBounds.GetBounds(resizedText);
            DragTextHandle(textBefore.X, textBefore.Y + textBefore.Height / 2.0,
                textBefore.X - 40, textBefore.Y + textBefore.Height / 2.0);
            textAfter = textBounds.GetBounds(resizedText);
            check("Left text handle keeps the right edge pinned",
                resizedText.FontHeightDots == 60 && resizedText.FontWidthDots > 60 &&
                textAfter.X + textAfter.Width == textBefore.X + textBefore.Width);

            resizedText = LoadText();
            textBefore = textBounds.GetBounds(resizedText);
            DragTextHandle(textBefore.X + textBefore.Width / 2.0, textBefore.Y,
                textBefore.X + textBefore.Width / 2.0, textBefore.Y - 30);
            textAfter = textBounds.GetBounds(resizedText);
            check("Top text handle keeps the bottom edge pinned",
                resizedText.FontHeightDots == 90 && resizedText.FontWidthDots == 60 &&
                textAfter.Y + textAfter.Height == textBefore.Y + textBefore.Height);

            resizedText = LoadText();
            textBefore = textBounds.GetBounds(resizedText);
            DragTextHandle(textBefore.X + textBefore.Width, textBefore.Y + textBefore.Height,
                textBefore.X + textBefore.Width + 40, textBefore.Y + textBefore.Height + 30);
            textAfter = textBounds.GetBounds(resizedText);
            check("Corner text handle scales both dimensions proportionally",
                resizedText.FontHeightDots > 60 && resizedText.FontWidthDots == 0 &&
                textAfter.Width > textBefore.Width && textAfter.Height > textBefore.Height);

            resizedText = LoadText(fontWidthDots: 60);
            textBefore = textBounds.GetBounds(resizedText);
            DragTextHandle(textBefore.X + textBefore.Width, textBefore.Y + textBefore.Height,
                textBefore.X + textBefore.Width + 40, textBefore.Y + textBefore.Height + 30);
            check("Corner keeps a newly explicit font width proportional",
                resizedText.FontHeightDots > 60 &&
                resizedText.FontWidthDots == resizedText.FontHeightDots);

            resizedText = LoadText(blockWidthDots: 320);
            textBefore = textBounds.GetBounds(resizedText);
            DragTextHandle(
                textBefore.X + textBefore.Width, textBefore.Y + textBefore.Height / 2.0,
                textBefore.X + textBefore.Width + 40, textBefore.Y + textBefore.Height / 2.0);
            textAfter = textBounds.GetBounds(resizedText);
            check("Block text width handle follows the pointer without changing height",
                resizedText.FontHeightDots == 60 && resizedText.FontWidthDots > 60 &&
                resizedText.BlockWidthDots == 360 && textAfter.Width == 360 &&
                textAfter.Height == textBefore.Height && textAfter.X == textBefore.X);

            resizedText = LoadText(blockWidthDots: 320, fontWidthDots: 4);
            textBefore = textBounds.GetBounds(resizedText);
            DragTextHandle(textBefore.X + textBefore.Width / 2.0,
                textBefore.Y + textBefore.Height,
                textBefore.X + textBefore.Width / 2.0,
                textBefore.Y + textBefore.Height + 30);
            check("Height handle preserves an imported narrow character width",
                resizedText.FontHeightDots == 90 && resizedText.FontWidthDots == 4 &&
                resizedText.BlockWidthDots == 320);

            resizedText = LoadText(Orientation.Rotated90);
            textBefore = textBounds.GetBounds(resizedText);
            DragTextHandle(textBefore.X + textBefore.Width / 2.0,
                textBefore.Y + textBefore.Height,
                textBefore.X + textBefore.Width / 2.0,
                textBefore.Y + textBefore.Height + 40);
            textAfter = textBounds.GetBounds(resizedText);
            check("Rotated text handle follows its visual axis",
                resizedText.FontHeightDots == 60 && resizedText.FontWidthDots > 60 &&
                textAfter.Width == textBefore.Width && textAfter.Height > textBefore.Height);

            resizedText = LoadText();
            textBefore = textBounds.GetBounds(resizedText);
            string textBeforeResize = designer.SerializeDocument();
            bool undoBeforeTextResize = designer.CanUndo;
            Point textBottom = At(textBefore.X + textBefore.Width / 2.0,
                textBefore.Y + textBefore.Height);
            window.MouseDown(textBottom, MouseButton.Left);
            window.MouseMove(At(textBefore.X + textBefore.Width / 2.0,
                textBefore.Y + textBefore.Height + 25), RawInputModifiers.LeftMouseButton);
            window.MouseMove(textBottom, RawInputModifiers.LeftMouseButton);
            window.MouseUp(textBottom, MouseButton.Left);
            check("Returning a text handle to its start restores automatic width and undo",
                resizedText.FontHeightDots == 60 && resizedText.FontWidthDots == 0 &&
                designer.SerializeDocument() == textBeforeResize &&
                designer.CanUndo == undoBeforeTextResize);

            var qrDocument = new LabelDocument { WidthMm = 100, HeightMm = 80, Dpmm = 8,
                CheckQuietZones = false };
            var qr = new QrCodeElement { X = 200, Y = 160, Data = "Center",
                Magnification = 3 };
            qrDocument.Elements.Add(qr);
            designer.LoadDocument(qrDocument, path: null);
            designer.Selection.Set(qr);
            canvas.ResetView();
            canvas.SetZoom(0.5);
            E2EPump.PumpFrequent(300);
            DotRect qrBefore = new ElementBoundsCalculator().GetBounds(qr);
            Point qrHandle = At(qrBefore.X + qrBefore.Width, qrBefore.Y + qrBefore.Height / 2.0);
            window.MouseDown(qrHandle, MouseButton.Left, RawInputModifiers.Control);
            window.MouseMove(At(qrBefore.X + qrBefore.Width + 40, qrBefore.Y + qrBefore.Height / 2.0),
                RawInputModifiers.LeftMouseButton | RawInputModifiers.Control);
            window.MouseUp(At(qrBefore.X + qrBefore.Width + 40, qrBefore.Y + qrBefore.Height / 2.0),
                MouseButton.Left, RawInputModifiers.Control);
            DotRect qrAfter = new ElementBoundsCalculator().GetBounds(qr);
            check("Control resize keeps an offset QR footprint centered",
                qr.Magnification > 3 &&
                Math.Abs(qrAfter.X + qrAfter.Width / 2.0 -
                    (qrBefore.X + qrBefore.Width / 2.0)) <= 0.5 &&
                Math.Abs(qrAfter.Y + qrAfter.Height / 2.0 -
                    (qrBefore.Y + qrBefore.Height / 2.0)) <= 0.5);

            box = LoadBox();
            designer.Document.VerticalGuides.Add(295);
            designer.SnapToGuides = true;
            window.MouseDown(At(280, 190), MouseButton.Left, RawInputModifiers.Control);
            window.MouseMove(At(300, 190), RawInputModifiers.LeftMouseButton | RawInputModifiers.Control);
            window.MouseMove(At(310, 190), RawInputModifiers.LeftMouseButton);
            window.MouseUp(At(310, 190), MouseButton.Left);
            check("Releasing Control uses the opposite resize anchor for snapping",
                (box.X, box.WidthDots) == (200, 110));
            designer.SnapToGuides = false;

            box = LoadBox();
            designer.Document.VerticalGuides.Add(285);
            designer.SnapToGuides = true;
            string beforeHandleClick = designer.SerializeDocument();
            bool couldUndoHandleClick = designer.CanUndo;
            window.MouseDown(At(280, 190), MouseButton.Left);
            window.MouseMove(At(280, 190), RawInputModifiers.LeftMouseButton);
            window.MouseUp(At(280, 190), MouseButton.Left);
            check("Clicking a resize handle does not snap or edit",
                (box.X, box.WidthDots) == (200, 80) &&
                designer.SerializeDocument() == beforeHandleClick &&
                designer.CanUndo == couldUndoHandleClick);
            designer.SnapToGuides = false;

            box = LoadBox();
            designer.Document.VerticalGuides.Add(285);
            designer.SnapToGuides = true;
            string beforeRoundTrip = designer.SerializeDocument();
            bool couldUndoRoundTrip = designer.CanUndo;
            window.MouseDown(At(280, 190), MouseButton.Left);
            window.MouseMove(At(300, 190), RawInputModifiers.LeftMouseButton);
            window.MouseMove(At(280, 190), RawInputModifiers.LeftMouseButton);
            window.MouseUp(At(280, 190), MouseButton.Left);
            check("Returning a resize to its press point ignores nearby guides",
                designer.SerializeDocument() == beforeRoundTrip &&
                designer.CanUndo == couldUndoRoundTrip);
            designer.SnapToGuides = false;

            box = LoadBox();
            window.MouseDown(At(220, 180), MouseButton.Left);
            window.MouseMove(At(230, 180), RawInputModifiers.LeftMouseButton);
            window.MouseUp(At(250, 180), MouseButton.Left);
            check("Move commits the pointer position on release", box.X == 230);

            box = LoadBox();
            window.MouseDown(At(220, 180), MouseButton.Left);
            window.MouseMove(At(250, 185), RawInputModifiers.LeftMouseButton | RawInputModifiers.Shift);
            window.MouseMove(At(225, 220), RawInputModifiers.LeftMouseButton | RawInputModifiers.Shift);
            window.MouseUp(At(225, 220), MouseButton.Left, RawInputModifiers.Shift);
            check("Shift move switches axis after a clear direction change",
                (box.X, box.Y) == (200, 200));

            box = LoadBox();
            window.MouseDown(At(220, 180), MouseButton.Left);
            window.MouseMove(At(250, 185), RawInputModifiers.LeftMouseButton | RawInputModifiers.Shift);
            window.MouseUp(At(250, 185), MouseButton.Left);
            check("Releasing Shift before the mouse restores free movement",
                (box.X, box.Y) == (230, 165));

            box = LoadBox();
            window.MouseDown(At(220, 180), MouseButton.Left, RawInputModifiers.Alt);
            window.MouseMove(At(250, 180), RawInputModifiers.LeftMouseButton | RawInputModifiers.Alt);
            window.MouseUp(At(250, 180), MouseButton.Left, RawInputModifiers.Alt);
            check("Alt drag moves a field without snapping", box.X == 230);

            box = LoadBox();
            var topBox = new BoxElement { X = 200, Y = 160, WidthDots = 80,
                HeightDots = 60, ZOrder = 1 };
            designer.Document.Elements.Add(topBox);
            designer.Selection.Set(topBox);
            window.MouseDown(At(220, 180), MouseButton.Left, RawInputModifiers.Alt);
            window.MouseUp(At(220, 180), MouseButton.Left, RawInputModifiers.Alt);
            check("Alt click still selects the next overlapping field",
                ReferenceEquals(designer.Selection.Primary, box));

            box = LoadBox();
            topBox = new BoxElement { X = 200, Y = 160, WidthDots = 80,
                HeightDots = 60, ZOrder = 1 };
            designer.Document.Elements.Add(topBox);
            designer.Selection.Set(topBox);
            window.MouseDown(At(220, 180), MouseButton.Left, RawInputModifiers.Alt);
            window.MouseMove(At(250, 180), RawInputModifiers.LeftMouseButton | RawInputModifiers.Alt);
            window.MouseUp(At(250, 180), MouseButton.Left, RawInputModifiers.Alt);
            check("Alt drag moves the chosen field under an overlap",
                box.X == 230 && topBox.X == 200 &&
                ReferenceEquals(designer.Selection.Primary, box));

            box = LoadBox();
            window.MouseDown(At(280, 190), MouseButton.Left, RawInputModifiers.Alt);
            window.MouseMove(At(300, 190), RawInputModifiers.LeftMouseButton | RawInputModifiers.Alt);
            window.MouseUp(At(310, 190), MouseButton.Left, RawInputModifiers.Alt);
            check("Resize commits the pointer position on release",
                (box.X, box.WidthDots) == (200, 110));

            var document = new LabelDocument { WidthMm = 100, HeightMm = 80, Dpmm = 8,
                CheckQuietZones = false };
            var text = new TextElement { X = 200, Y = 160, Text = "Rotation",
                FontHeightDots = 40 };
            document.Elements.Add(text);
            designer.LoadDocument(document, path: null);
            designer.Selection.Set(text);
            canvas.ResetView();
            canvas.SetZoom(0.5);
            E2EPump.PumpFrequent(300);
            DotRect bounds = new ElementBoundsCalculator().GetBounds(text);
            string beforeRotation = designer.SerializeDocument();
            Point top = At(bounds.X + bounds.Width / 2.0, bounds.Y);
            Point center = At(bounds.X + bounds.Width / 2.0,
                bounds.Y + bounds.Height / 2.0);
            Point handle = new(top.X, top.Y - 26);
            Point quarterTurn = new(center.X + center.Y - handle.Y, center.Y);
            window.MouseDown(handle, MouseButton.Left);
            window.MouseUp(quarterTurn, MouseButton.Left);
            check("Rotation commits the pointer angle on release",
                text.Orientation == Orientation.Rotated90);

            designer.UndoCommand.Execute(null);
            check("Undo restores text after a rotation",
                designer.SerializeDocument() == beforeRotation);
            text = designer.Document.Elements.OfType<TextElement>().Single();
            designer.Selection.Set(text);
            E2EPump.PumpFrequent(250);
            DotRect secondStart = new ElementBoundsCalculator().GetBounds(text);
            bool couldUndo = designer.CanUndo;
            Point secondTop = At(secondStart.X + secondStart.Width / 2.0, secondStart.Y);
            Point secondCenter = At(secondStart.X + secondStart.Width / 2.0,
                secondStart.Y + secondStart.Height / 2.0);
            Point secondHandle = new(secondTop.X, secondTop.Y - 26);
            Point secondQuarter = new(secondCenter.X + secondCenter.Y - secondHandle.Y,
                secondCenter.Y);
            window.MouseDown(secondHandle, MouseButton.Left);
            window.MouseMove(secondQuarter, RawInputModifiers.LeftMouseButton);
            window.MouseMove(secondHandle, RawInputModifiers.LeftMouseButton);
            window.MouseUp(secondHandle, MouseButton.Left);
            check("Reversing a rotation restores orientation and drawn center",
                text.Orientation == Orientation.Normal &&
                new ElementBoundsCalculator().GetBounds(text) == secondStart &&
                designer.CanUndo == couldUndo);

            var lineDocument = new LabelDocument { WidthMm = 100, HeightMm = 80, Dpmm = 8,
                CheckQuietZones = false };
            designer.LoadDocument(lineDocument, path: null);
            canvas.ResetView();
            canvas.SetZoom(0.5);
            E2EPump.PumpFrequent(300);
            designer.AddLineCommand.Execute(null);
            window.MouseDown(At(200, 240), MouseButton.Left);
            window.MouseUp(At(200, 240), MouseButton.Left);
            E2EPump.PumpFrequent(700);
            var line = designer.Document.Elements.OfType<LineElement>().Single();
            DotRect lineStart = new ElementBoundsCalculator().GetBounds(line);
            Point lineTop = At(lineStart.X + lineStart.Width / 2.0, lineStart.Y);
            Point lineCenter = At(lineStart.X + lineStart.Width / 2.0,
                lineStart.Y + lineStart.Height / 2.0);
            Point lineHandle = new(lineTop.X, lineTop.Y - 26);
            Point lineQuarter = new(lineCenter.X + lineCenter.Y - lineHandle.Y,
                lineCenter.Y);
            window.MouseDown(lineHandle, MouseButton.Left);
            window.MouseMove(lineQuarter, RawInputModifiers.LeftMouseButton);
            window.MouseUp(lineQuarter, MouseButton.Left);
            E2EPump.PumpFrequent(700);
            DotRect lineBeforeDeselect = new ElementBoundsCalculator().GetBounds(line);
            string documentBeforeDeselect = designer.SerializeDocument();
            string zplBeforeDeselect = designer.GeneratedZpl;
            bool couldUndoBeforeDeselect = designer.CanUndo;
            window.MouseDown(At(500, 500), MouseButton.Left);
            window.MouseUp(At(500, 500), MouseButton.Left);
            E2EPump.PumpFrequent(700);
            check("Line rotation stays put after clicking empty canvas",
                line.IsVertical && designer.Selection.Primary is null &&
                new ElementBoundsCalculator().GetBounds(line) == lineBeforeDeselect &&
                designer.SerializeDocument() == documentBeforeDeselect &&
                designer.GeneratedZpl == zplBeforeDeselect &&
                designer.CanUndo == couldUndoBeforeDeselect);

            var textDocument = new LabelDocument { WidthMm = 100, HeightMm = 80, Dpmm = 8,
                CheckQuietZones = false };
            var styledText = new TextElement { X = 200, Y = 240, Text = "Stable",
                Orientation = Orientation.Rotated90, Anchor = FieldAnchor.Baseline,
                Font = 'A', FontHeightDots = 36 };
            textDocument.Elements.Add(styledText);
            designer.LoadDocument(textDocument, path: null);
            designer.Selection.Set(styledText);
            canvas.ResetView();
            canvas.SetZoom(0.5);
            E2EPump.PumpFrequent(700);
            string styledBeforeDeselect = designer.SerializeDocument();
            window.MouseDown(At(500, 500), MouseButton.Left);
            window.MouseUp(At(500, 500), MouseButton.Left);
            E2EPump.PumpFrequent(700);
            check("Deselecting text preserves rotation anchor and font",
                styledText.Orientation == Orientation.Rotated90 &&
                styledText.Anchor == FieldAnchor.Baseline && styledText.Font == 'A' &&
                designer.SerializeDocument() == styledBeforeDeselect);

            line = LoadLine();
            DotRect commandStart = new ElementBoundsCalculator().GetBounds(line);
            designer.Rotate90Command.Execute(null);
            E2EPump.PumpFrequent(300);
            check("Rotate 90 keeps a line's drawn center",
                line.IsVertical && SameCenter(commandStart,
                    new ElementBoundsCalculator().GetBounds(line)));

            line = LoadLine();
            DotRect panelStart = new ElementBoundsCalculator().GetBounds(line);
            if (designer.SelectionProperties is LinePropertiesViewModel linePanel)
                linePanel.SelectedOrientation = linePanel.Orientations[1];
            E2EPump.PumpFrequent(300);
            check("Panel rotation keeps a line's drawn center",
                line.IsVertical && SameCenter(panelStart,
                    new ElementBoundsCalculator().GetBounds(line)));

            line = LoadLine(length: 241);
            DotRect roundTripStart = new ElementBoundsCalculator().GetBounds(line);
            designer.Rotate90Command.Execute(null);
            designer.Rotate90Command.Execute(null);
            E2EPump.PumpFrequent(300);
            check("Two Rotate 90 commands return a line to its starting bounds",
                !line.IsVertical &&
                new ElementBoundsCalculator().GetBounds(line) == roundTripStart);

            line = LoadLine(length: 241);
            roundTripStart = new ElementBoundsCalculator().GetBounds(line);
            if (designer.SelectionProperties is LinePropertiesViewModel roundTripPanel)
            {
                roundTripPanel.SelectedOrientation = roundTripPanel.Orientations[1];
                roundTripPanel.SelectedOrientation = roundTripPanel.Orientations[0];
            }
            E2EPump.PumpFrequent(300);
            check("Two panel turns return a line to its starting bounds",
                !line.IsVertical &&
                new ElementBoundsCalculator().GetBounds(line) == roundTripStart);

            var baselineDocument = new LabelDocument { WidthMm = 100, HeightMm = 80,
                Dpmm = 8, CheckQuietZones = false };
            var baselineText = new TextElement { X = 200, Y = 260, Text = "Anchor",
                FontHeightDots = 40, Anchor = FieldAnchor.Baseline };
            baselineDocument.Elements.Add(baselineText);
            designer.LoadDocument(baselineDocument, path: null);
            designer.Selection.Set(baselineText);
            canvas.ResetView();
            canvas.SetZoom(0.5);
            E2EPump.PumpFrequent(300);
            DotRect baselineStart = new ElementBoundsCalculator().GetBounds(baselineText);
            if (designer.SelectionProperties is TextPropertiesViewModel textPanel)
                textPanel.SelectedOrientation = textPanel.Orientations[1];
            E2EPump.PumpFrequent(300);
            check("Panel rotation keeps a baseline text field centered",
                baselineText.Orientation == Orientation.Rotated90 &&
                SameCenter(baselineStart, new ElementBoundsCalculator().GetBounds(baselineText)));

            DotRect anchorStart = new ElementBoundsCalculator().GetBounds(baselineText);
            int anchoredX = baselineText.X;
            int anchoredY = baselineText.Y;
            if (designer.SelectionProperties is TextPropertiesViewModel anchorPanel)
                anchorPanel.SelectedAnchor = anchorPanel.Anchors[0];
            E2EPump.PumpFrequent(300);
            check("Switching text anchor keeps its drawn bounds",
                baselineText.Anchor == FieldAnchor.TopLeft &&
                new ElementBoundsCalculator().GetBounds(baselineText) == anchorStart);

            if (designer.SelectionProperties is TextPropertiesViewModel returnPanel)
                returnPanel.SelectedAnchor = returnPanel.Anchors[1];
            E2EPump.PumpFrequent(300);
            check("Switching text anchor back restores its position",
                baselineText.Anchor == FieldAnchor.Baseline &&
                baselineText.X == anchoredX && baselineText.Y == anchoredY &&
                new ElementBoundsCalculator().GetBounds(baselineText) == anchorStart);
        }
        finally
        {
            designer.SnapToGrid = snapping.Item1;
            designer.SnapToGuides = snapping.Item2;
            designer.SnapToObjects = snapping.Item3;
            designer.NewDocumentCommand.Execute(null);
            canvas.ResetView();
            E2EPump.PumpFrequent(150);
        }

        IList<int> LoadGuide(bool vertical)
        {
            var document = new LabelDocument { WidthMm = 100, HeightMm = 80, Dpmm = 8,
                CheckQuietZones = false };
            IList<int> guides = vertical ? document.VerticalGuides : document.HorizontalGuides;
            guides.Add(200);
            designer.LoadDocument(document, path: null);
            canvas.ResetView();
            canvas.SetZoom(1);
            E2EPump.PumpFrequent(100);
            return guides;
        }

        Point GuideAt(bool vertical, int value) => vertical ? At(value, 300) : At(300, value);

        Point GuideRuler(bool vertical, int value)
        {
            Point p = canvas.DotsToView(vertical ? value : 300, vertical ? 300 : value);
            return canvas.TranslatePoint(vertical ? new Point(p.X, 10) : new Point(10, p.Y), window)!.Value;
        }

        TextElement LoadText(Orientation orientation = Orientation.Normal,
            int blockWidthDots = 0, int fontWidthDots = 0)
        {
            var document = new LabelDocument { WidthMm = 100, HeightMm = 80, Dpmm = 8,
                CheckQuietZones = false };
            var text = new TextElement { X = 200, Y = 160, Text = "Scale me",
                FontHeightDots = 60, FontWidthDots = fontWidthDots,
                Orientation = orientation, BlockWidthDots = blockWidthDots };
            document.Elements.Add(text);
            designer.LoadDocument(document, path: null);
            designer.Selection.Set(text);
            canvas.ResetView();
            canvas.SetZoom(1);
            E2EPump.PumpFrequent(300);
            return text;
        }

        void DragTextHandle(double fromX, double fromY, double toX, double toY)
        {
            window.MouseDown(At(fromX, fromY), MouseButton.Left);
            window.MouseMove(At(toX, toY), RawInputModifiers.LeftMouseButton);
            window.MouseUp(At(toX, toY), MouseButton.Left);
            E2EPump.PumpFrequent(100);
        }

        BoxElement LoadBox()
        {
            var document = new LabelDocument { WidthMm = 100, HeightMm = 80, Dpmm = 8,
                CheckQuietZones = false };
            var box = new BoxElement { X = 200, Y = 160, WidthDots = 80, HeightDots = 60 };
            document.Elements.Add(box);
            designer.LoadDocument(document, path: null);
            designer.Selection.Set(box);
            canvas.ResetView();
            canvas.SetZoom(0.5);
            E2EPump.PumpFrequent(300);
            return box;
        }

        Point At(double x, double y) =>
            canvas.TranslatePoint(canvas.DotsToView(x, y), window)!.Value;

        LineElement LoadLine(int length = 240)
        {
            var document = new LabelDocument { WidthMm = 100, HeightMm = 80, Dpmm = 8,
                CheckQuietZones = false };
            var line = new LineElement { X = 200, Y = 160, LengthDots = length,
                ThicknessDots = 4 };
            document.Elements.Add(line);
            designer.LoadDocument(document, path: null);
            designer.Selection.Set(line);
            canvas.ResetView();
            canvas.SetZoom(0.5);
            E2EPump.PumpFrequent(300);
            return line;
        }
    }

    private static bool SameCenter(DotRect a, DotRect b) =>
        Math.Abs(a.X + a.Width / 2.0 - b.X - b.Width / 2.0) <= 0.5 &&
        Math.Abs(a.Y + a.Height / 2.0 - b.Y - b.Height / 2.0) <= 0.5;
}
