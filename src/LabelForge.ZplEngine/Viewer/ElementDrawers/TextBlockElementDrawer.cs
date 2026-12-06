using BinaryKits.Zpl.Label;
using BinaryKits.Zpl.Label.Elements;
using BinaryKits.Zpl.Viewer.Helpers;

using SkiaSharp;
using SkiaSharp.HarfBuzz;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace BinaryKits.Zpl.Viewer.ElementDrawers
{
    /// <summary>
    /// Drawer for ^TB Text Block elements (wraps text inside Width x Height and clips overflow).
    /// </summary>
    public class TextBlockElementDrawer : ElementDrawerBase
    {
        public override bool CanDraw(ZplElementBase element)
        {
            return element is ZplTextBlock;
        }

        public override bool IsReverseDraw(ZplElementBase element)
        {
            return element is ZplTextBlock textBlock && textBlock.ReversePrint;
        }

        public override SKPoint Draw(ZplElementBase element, DrawerOptions options, SKPoint currentPosition, InternationalFont internationalFont, int printDensityDpmm)
        {
            if (element is not ZplTextBlock textBlock)
            {
                return currentPosition;
            }

            if (textBlock.Width <= 0 || textBlock.Height <= 0)
            {
                return currentPosition;
            }

            ZplFont font = textBlock.Font;
            (float fontSize, float scaleX) = FontScale.GetFontScaling(font.FontName, font.FontHeight, font.FontWidth, printDensityDpmm);
            SKTypeface typeface = options.FontManager.FontLoader(font.FontName);

            string text = textBlock.Text;
            if (textBlock.HexadecimalIndicator is char hexIndicator)
            {
                text = text.ReplaceHexEscapes(hexIndicator, internationalFont);
            }

            if (font.FontName == "0")
            {
                if (options.ReplaceDashWithEnDash)
                {
                    text = text.Replace("-", " \u2013 ");
                }

                if (options.ReplaceUnderscoreWithEnSpace)
                {
                    text = text.Replace('_', '\u2002');
                }
            }

            using SKFont skFont = new(typeface, fontSize, scaleX);
            using SKPaint skPaint = new()
            {
                IsAntialias = options.Antialias
            };

            if (textBlock.ReversePrint)
            {
                skPaint.BlendMode = SKBlendMode.Xor;
            }

            skFont.MeasureText("X", out SKRect capBounds);

            float originX = textBlock.PositionX;
            float originY = textBlock.PositionY;
            if (textBlock.UseDefaultPosition)
            {
                originX = currentPosition.X;
                originY = currentPosition.Y;
            }

            float boxTop = textBlock.FieldTypeset != null ? originY - textBlock.Height : originY;
            float lineHeight = fontSize;
            List<string> lines = WordWrap(text, skFont, textBlock.Width);

            using (new SKAutoCanvasRestore(this.skCanvas))
            {
                SKMatrix matrix = SKMatrix.Empty;
                if (textBlock.FieldOrigin != null)
                {
                    switch (textBlock.Font.FieldOrientation)
                    {
                        case FieldOrientation.Rotated90:
                            matrix = SKMatrix.CreateRotationDegrees(90, originX + textBlock.Height / 2f, originY + textBlock.Height / 2f);
                            break;
                        case FieldOrientation.Rotated180:
                            matrix = SKMatrix.CreateRotationDegrees(180, originX + textBlock.Width / 2f, originY + textBlock.Height / 2f);
                            break;
                        case FieldOrientation.Rotated270:
                            matrix = SKMatrix.CreateRotationDegrees(270, originX + textBlock.Width / 2f, originY + textBlock.Width / 2f);
                            break;
                        case FieldOrientation.Normal:
                            break;
                    }
                }
                else
                {
                    switch (textBlock.Font.FieldOrientation)
                    {
                        case FieldOrientation.Rotated90:
                            matrix = SKMatrix.CreateRotationDegrees(90, originX, originY);
                            break;
                        case FieldOrientation.Rotated180:
                            matrix = SKMatrix.CreateRotationDegrees(180, originX, originY);
                            break;
                        case FieldOrientation.Rotated270:
                            matrix = SKMatrix.CreateRotationDegrees(270, originX, originY);
                            break;
                        case FieldOrientation.Normal:
                            break;
                    }
                }

                if (matrix != SKMatrix.Empty)
                {
                    SKMatrix concatMatrix = SKMatrix.Concat(this.skCanvas.TotalMatrix, matrix);
                    this.skCanvas.SetMatrix(concatMatrix);
                }

                // ^TB clips any text that extends past the declared Width x Height box.
                this.skCanvas.ClipRect(new SKRect(originX, boxTop, originX + textBlock.Width, boxTop + textBlock.Height));

                float y = boxTop + capBounds.Height;
                foreach (string line in lines)
                {
                    if (y - capBounds.Height >= boxTop + textBlock.Height)
                    {
                        break;
                    }

                    this.skCanvas.DrawShapedText(line, originX, y, skFont, skPaint);
                    y += lineHeight;
                }
            }

            return this.CalculateNextDefaultPosition(originX, originY, textBlock.Width, textBlock.Height, textBlock.FieldOrigin != null, textBlock.Font.FieldOrientation, currentPosition);
        }

        private static List<string> WordWrap(string text, SKFont font, int maxWidth)
        {
            float spaceWidth = font.MeasureText(" ");
            List<string> lines = [];
            Stack<string> words = new(text.Split(' ', StringSplitOptions.None).AsEnumerable().Reverse());
            StringBuilder line = new();
            float width = 0f;

            while (words.Count != 0)
            {
                string word = words.Pop();
                if (word.Contains(@"\&", StringComparison.Ordinal))
                {
                    string[] subwords = word.Split([@"\&"], 2, StringSplitOptions.None);
                    word = subwords[0];
                    words.Push(subwords[1]);
                    float wordWidth = font.MeasureText(word);
                    if (width + wordWidth <= maxWidth)
                    {
                        line.Append(word);
                        lines.Add(line.ToString());
                    }
                    else
                    {
                        if (line.Length > 0)
                        {
                            lines.Add(line.ToString().Trim());
                        }

                        lines.Add(word);
                    }

                    line.Clear();
                    width = 0f;
                }
                else
                {
                    float wordWidth = font.MeasureText(word);
                    if (width + wordWidth <= maxWidth)
                    {
                        line.Append(word).Append(' ');
                        width += wordWidth + spaceWidth;
                    }
                    else
                    {
                        if (line.Length > 0)
                        {
                            lines.Add(line.ToString().Trim());
                        }

                        line.Clear();
                        line.Append(word).Append(' ');
                        width = wordWidth + spaceWidth;
                    }
                }
            }

            if (line.Length > 0)
            {
                lines.Add(line.ToString().Trim());
            }

            return lines;
        }
    }
}
