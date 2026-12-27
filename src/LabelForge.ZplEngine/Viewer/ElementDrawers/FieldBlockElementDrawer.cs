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
    /// Drawer for Field Block elements
    /// </summary>
    public class FieldBlockElementDrawer : ElementDrawerBase
    {
        ///<inheritdoc/>
        public override bool CanDraw(ZplElementBase element)
        {
            return element is ZplFieldBlock;
        }

        ///<inheritdoc/>
        public override bool IsReverseDraw(ZplElementBase element)
        {
            if (element is ZplFieldBlock fieldBlock)
            {
                return fieldBlock.ReversePrint;
            }

            return false;
        }

        ///<inheritdoc/>
        public override SKPoint Draw(ZplElementBase element, DrawerOptions options, SKPoint currentPosition, InternationalFont internationalFont, int printDensityDpmm)
        {
            if (element is ZplFieldBlock fieldBlock)
            {
                ZplFont font = fieldBlock.Font;

                (float fontSize, float scaleX) = FontScale.GetFontScaling(font.FontName, font.FontHeight, font.FontWidth, printDensityDpmm);

                SKTypeface typeface = options.FontManager.FontLoader(font.FontName);
                string text = fieldBlock.Text;
                if (fieldBlock.HexadecimalIndicator is char hexIndicator)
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

                skFont.MeasureText("X", out SKRect textBoundBaseline);

                float originX = fieldBlock.PositionX;
                float originY = fieldBlock.PositionY;
                if (fieldBlock.UseDefaultPosition)
                {
                    originX = currentPosition.X;
                    originY = currentPosition.Y;
                }

                float x = originX;
                float y = originY + textBoundBaseline.Height;

                List<(string Text, bool HardBreak)> wrappedLines = WordWrap(text, skFont, fieldBlock.Width);
                int hangingIndent = 0;
                float lineHeight = fontSize + fieldBlock.LineSpace;

                // actual ZPL printer does not include trailing line spacing in total height
                float totalHeight = lineHeight * fieldBlock.MaxLineCount - fieldBlock.LineSpace;
                // labelary
                //var totalHeight = lineHeight * fieldBlock.MaxLineCount;

                if (fieldBlock.FieldTypeset != null)
                {
                    totalHeight = lineHeight * (fieldBlock.MaxLineCount - 1) + textBoundBaseline.Height;
                    y -= totalHeight;
                }

                using (new SKAutoCanvasRestore(this.skCanvas))
                {
                    SKMatrix matrix = SKMatrix.Empty;

                    if (fieldBlock.FieldOrigin != null)
                    {
                        switch (fieldBlock.Font.FieldOrientation)
                        {
                            case FieldOrientation.Rotated90:
                                matrix = SKMatrix.CreateRotationDegrees(90, originX + totalHeight / 2, originY + totalHeight / 2);
                                break;
                            case FieldOrientation.Rotated180:
                                matrix = SKMatrix.CreateRotationDegrees(180, originX + fieldBlock.Width / 2, originY + totalHeight / 2);
                                break;
                            case FieldOrientation.Rotated270:
                                matrix = SKMatrix.CreateRotationDegrees(270, originX + fieldBlock.Width / 2, originY + fieldBlock.Width / 2);
                                break;
                            case FieldOrientation.Normal:
                                break;
                        }
                    }
                    else
                    {
                        switch (fieldBlock.Font.FieldOrientation)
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
                        SKMatrix currentMatrix = this.skCanvas.TotalMatrix;
                        SKMatrix concatMatrix = SKMatrix.Concat(currentMatrix, matrix);
                        this.skCanvas.SetMatrix(concatMatrix);
                    }

                    if (fieldBlock.ReversePrint)
                    {
                        skPaint.BlendMode = SKBlendMode.Xor;
                    }

                    int maxLines = Math.Max(fieldBlock.MaxLineCount, 1);
                    float firstLineY = y;

                    for (int lineIndex = 0; lineIndex < wrappedLines.Count; lineIndex++)
                    {
                        (string textLine, bool hardBreak) = wrappedLines[lineIndex];
                        // ZPL ^FB: lines beyond MaxLineCount overwrite the last line.
                        float lineY = firstLineY + Math.Min(lineIndex, maxLines - 1) * lineHeight;
                        x = originX + hangingIndent;

                        skFont.MeasureText(textLine, out SKRect textBounds);
                        float diff = fieldBlock.Width - textBounds.Width;

                        bool isLastLine = lineIndex == wrappedLines.Count - 1;
                        bool drawJustified = fieldBlock.TextJustification == TextJustification.Justified &&
                                             !isLastLine &&
                                             !hardBreak &&
                                             diff > 0f &&
                                             textLine.Contains(' ');

                        switch (fieldBlock.TextJustification)
                        {
                            case TextJustification.Center:
                                x += diff / 2 - textBounds.Left;
                                break;
                            case TextJustification.Right:
                                x += diff - textBounds.Left * 2;
                                hangingIndent = -fieldBlock.HangingIndent;
                                break;
                            case TextJustification.Left:
                            case TextJustification.Justified:
                            default:
                                hangingIndent = fieldBlock.HangingIndent;
                                break;
                        }

                        if (drawJustified)
                        {
                            DrawJustifiedLine(this.skCanvas, textLine, x, lineY, fieldBlock.Width - (lineIndex > 0 ? fieldBlock.HangingIndent : 0), skFont, skPaint);
                        }
                        else
                        {
                            this.skCanvas.DrawShapedText(textLine, x, lineY, skFont, skPaint);
                        }
                    }

                    return this.CalculateNextDefaultPosition(originX, originY, fieldBlock.Width, totalHeight, fieldBlock.FieldOrigin != null, fieldBlock.Font.FieldOrientation, currentPosition);
                }
            }

            return currentPosition;
        }

        private static void DrawJustifiedLine(SKCanvas canvas, string textLine, float startX, float y, float targetWidth, SKFont skFont, SKPaint skPaint)
        {
            string[] words = textLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (words.Length <= 1)
            {
                canvas.DrawShapedText(textLine, startX, y, skFont, skPaint);
                return;
            }

            float totalWordsWidth = 0f;
            float[] wordWidths = new float[words.Length];
            for (int i = 0; i < words.Length; i++)
            {
                wordWidths[i] = skFont.MeasureText(words[i]);
                totalWordsWidth += wordWidths[i];
            }

            float gap = (targetWidth - totalWordsWidth) / (words.Length - 1);
            if (gap <= 0f)
            {
                canvas.DrawShapedText(textLine, startX, y, skFont, skPaint);
                return;
            }

            float cursorX = startX;
            for (int i = 0; i < words.Length; i++)
            {
                canvas.DrawShapedText(words[i], cursorX, y, skFont, skPaint);
                cursorX += wordWidths[i] + gap;
            }
        }

        private static List<(string Text, bool HardBreak)> WordWrap(string text, SKFont font, int maxWidth)
        {
            float spaceWidth = font.MeasureText(" ");
            List<(string Text, bool HardBreak)> lines = [];

            Stack<string> words = new(text.Split([' '], StringSplitOptions.None).AsEnumerable().Reverse());
            StringBuilder line = new();
            float width = 0;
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
                        lines.Add((line.ToString(), true));
                        line.Clear();
                        width = 0;
                    }
                    else
                    {
                        if (line.Length > 0)
                        {
                            lines.Add((line.ToString().Trim(), false));
                        }

                        lines.Add((word, true));
                        line.Clear();
                        width = 0;
                    }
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
                            lines.Add((line.ToString().Trim(), false));
                        }

                        line.Clear();
                        line.Append(word).Append(' ');
                        width = wordWidth + spaceWidth;
                    }
                }
            }

            lines.Add((line.ToString().Trim(), true));
            return lines;
        }

    }
}
