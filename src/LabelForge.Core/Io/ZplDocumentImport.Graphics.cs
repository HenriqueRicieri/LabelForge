using LabelForge.Core.Imaging;
using LabelForge.Core.Model;
using LabelForge.Core.Zpl;

namespace LabelForge.Core.Io;

public static partial class ZplDocumentImport
{
    private sealed partial class ParseState
    {
        /// <summary>The manual spells a left-leaning ^GD as L or a backslash.</summary>
        private const string BackslashLean = "\\";

        /// <summary>^GB is a box, and a box whose border fills it is how ZPL draws a
        /// line. Reading it back as a line loses nothing: both generate the same bytes.
        /// The colour parameter is carried through, because a white ^GB is how these
        /// labels clear an area and reading it as black paints over what it was meant
        /// to reveal.</summary>
        private void Graphic(ZplCommand command)
        {
            int width = command.Int(0);
            int height = command.Int(1);
            int thickness = Math.Max(command.Int(2, 1), 1);
            bool isWhite = string.Equals(command.Arg(3), "W", StringComparison.OrdinalIgnoreCase);

            if (height <= thickness && width > 0)
            {
                Add(new LineElement
                {
                    IsVertical = false,
                    LengthDots = width,
                    ThicknessDots = thickness,
                    IsWhite = isWhite,
                });
            }
            else if (width <= thickness && height > 0)
            {
                Add(new LineElement
                {
                    IsVertical = true,
                    LengthDots = height,
                    ThicknessDots = thickness,
                    IsWhite = isWhite,
                });
            }
            else
            {
                Add(new BoxElement
                {
                    WidthDots = width,
                    HeightDots = height,
                    ThicknessDots = thickness,
                    IsWhite = isWhite,

                    // A rounded ^GB stays a box; the index is part of what it draws.
                    // Read even for a line, since a thin ^GB carrying one is legal, and
                    // the line branch above drops it: rounding a bar one dot tall is
                    // nothing a printer can show.
                    CornerRoundness = Math.Clamp(command.Int(4), 0, 8),
                });
            }

            ResetField();
        }

        /// <summary>
        /// ^GE (width, height, thickness, colour) and ^GC (diameter, thickness, colour),
        /// which draw the same dots when the sides match, so both land on one element.
        /// </summary>
        /// <param name="argumentOffset">How far the thickness and colour sit into the
        /// argument list: 2 for ^GE, which states two sides, and 1 for ^GC's diameter.</param>
        private void Ellipse(int width, int height, ZplCommand command, int argumentOffset = 2)
        {
            Add(new EllipseElement
            {
                WidthDots = Math.Max(width, ElementResizer.MinShapeSideDots),
                HeightDots = Math.Max(height, ElementResizer.MinShapeSideDots),
                ThicknessDots = Math.Max(command.Int(argumentOffset, 1), 1),
                IsWhite = string.Equals(
                    command.Arg(argumentOffset + 1), "W", StringComparison.OrdinalIgnoreCase),
            });

            ResetField();
        }

        /// <summary>^GD width, height, thickness, colour, lean. The lean is "R" for a line
        /// running bottom-left to top-right and "L" for the other one, and ZPL's default
        /// is R.</summary>
        private void Diagonal(ZplCommand command)
        {
            var diagonal = new DiagonalLineElement
            {
                WidthDots = Math.Max(
                    command.Int(0, ElementResizer.MinShapeSideDots),
                    ElementResizer.MinShapeSideDots),
                HeightDots = Math.Max(
                    command.Int(1, ElementResizer.MinShapeSideDots),
                    ElementResizer.MinShapeSideDots),

                // Kept at what the file said rather than raised to what the preview can
                // draw: a printer prints a one-dot diagonal, so quietly thickening it
                // would change the label. The warning is what carries the difference.
                ThicknessDots = Math.Max(command.Int(2, 1), 1),
                IsWhite = string.Equals(command.Arg(3), "W", StringComparison.OrdinalIgnoreCase),
                LeansRight = command.Arg(4).Trim() is not ("L" or "l" or BackslashLean),
            };

            if (diagonal.ThicknessDots < 2)
            {
                Warn("A one-dot diagonal line (^GD) prints, but the offline preview draws "
                     + "nothing for it. It is on the label and will come out; the canvas "
                     + "cannot show it.");
            }

            Add(diagonal);
            ResetField();
        }

        private void InlineImage(ZplCommand command)
        {
            // ^GFa,binaryBytes,graphicBytes,bytesPerRow,data
            int total = command.Int(2, command.Int(1));
            int bytesPerRow = command.Int(3);
            string data = command.Arguments.Length > 4
                ? command.Parameters[(IndexOfNth(command.Parameters, ',', 4) + 1)..]
                : string.Empty;

            AddImage(GraphicField.Decode(data, bytesPerRow, total), "Image", 1, 1);
            ResetField();
        }

        private void RecalledImage(ZplCommand command)
        {
            string name = ZplGraphicScanner.NormalizeName(command.Arg(0));
            ZplGraphicDefinition? definition =
                _graphicRecalls.TryGetValue(name, out var recalls) && recalls.Count > 0
                    ? recalls.Dequeue()
                    : null;

            if (definition is null)
            {
                Warn($"Graphic {name} has no download before this recall, "
                     + "so its pixels may live in the printer's memory and could not be imported.");
                ResetField();
                return;
            }

            AddImage(
                GraphicField.Decode(definition.Data, definition.BytesPerRow, definition.TotalBytes),
                name,
                Math.Clamp(command.Int(1, 1), 1, 10),
                Math.Clamp(command.Int(2, 1), 1, 10));
            ResetField();
        }

        private void AddImage(GraphicBitmap? bitmap, string name, int magX, int magY)
        {
            if (bitmap is null)
            {
                Warn($"Graphic {name} could not be decoded and was dropped.");
                return;
            }

            if (!GraphicField.FitsALabel((long)bitmap.Width * magX, (long)bitmap.Height * magY))
            {
                Warn($"Graphic {name} is larger than any label once magnified and was dropped.");
                return;
            }

            (bool[] black, int width, int height) = Magnify(bitmap, magX, magY);
            Add(new ImageElement
            {
                Name = name,
                ImageData = MonochromePng.Encode(black, width, height),
                SourcePixelWidth = width,
                SourcePixelHeight = height,
                WidthDots = width,
                HeightDots = height,
                Dithering = DitherMode.Threshold,
            });
        }

        /// <summary>Dot replication, the way the printer magnifies a recalled graphic, so
        /// what comes back out is what the source label printed.</summary>
        private static (bool[] Black, int Width, int Height) Magnify(
            GraphicBitmap bitmap, int magX, int magY)
        {
            if (magX <= 1 && magY <= 1)
            {
                return (bitmap.Black, bitmap.Width, bitmap.Height);
            }

            int width = bitmap.Width * magX;
            int height = bitmap.Height * magY;
            var black = new bool[width * height];
            for (int y = 0; y < height; y++)
            {
                int source = y / magY * bitmap.Width;
                int target = y * width;
                for (int x = 0; x < width; x++)
                {
                    black[target + x] = bitmap.Black[source + x / magX];
                }
            }

            return (black, width, height);
        }

        private static int IndexOfNth(string text, char value, int count)
        {
            int at = -1;
            for (int i = 0; i < count; i++)
            {
                at = text.IndexOf(value, at + 1);
                if (at < 0)
                {
                    return text.Length;
                }
            }

            return at;
        }
    }
}
