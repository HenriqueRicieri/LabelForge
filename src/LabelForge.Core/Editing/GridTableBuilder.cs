using LabelForge.Core.Model;

namespace LabelForge.Core.Editing;

/// <summary>Dimensions and line weights for a bordered ^GB table/grid.</summary>
public sealed record GridTableSpec(
    int Rows,
    int Columns,
    int WidthDots,
    int HeightDots,
    int OuterBorderDots = 2,
    int InnerDividerDots = 1,
    int X = 0,
    int Y = 0);

/// <summary>
/// Builds a bordered industrial/nutrition table out of standard <see cref="BoxElement"/>
/// and <see cref="LineElement"/> primitives grouped together. Emits the minimum number of
/// ^GB commands (1 outer box + (rows - 1) horizontal dividers + (columns - 1) vertical
/// dividers) with every divider snapped cleanly to integer printer dots.
/// </summary>
public static class GridTableBuilder
{
    public const int MaxRows = 30;
    public const int MaxColumns = 20;

    public static IReadOnlyList<Element> Build(GridTableSpec spec, int startZOrder = 0)
    {
        ArgumentNullException.ThrowIfNull(spec);

        int rows = Math.Clamp(spec.Rows, 1, MaxRows);
        int cols = Math.Clamp(spec.Columns, 1, MaxColumns);
        int outer = Math.Clamp(spec.OuterBorderDots, 1, 20);
        int inner = Math.Clamp(spec.InnerDividerDots, 1, 20);
        int minWidth = Math.Max(ElementResizer.MinShapeSideDots, cols * (inner + 2) + outer * 2);
        int minHeight = Math.Max(ElementResizer.MinShapeSideDots, rows * (inner + 2) + outer * 2);
        int width = Math.Max(spec.WidthDots, minWidth);
        int height = Math.Max(spec.HeightDots, minHeight);

        int totalElements = 1 + (rows - 1) + (cols - 1);
        Guid? groupId = totalElements > 1 ? Guid.NewGuid() : null;
        int z = startZOrder;

        var elements = new List<Element>(totalElements)
        {
            new BoxElement
            {
                Name = $"Table {rows}x{cols} border",
                X = spec.X,
                Y = spec.Y,
                WidthDots = width,
                HeightDots = height,
                ThicknessDots = outer,
                GroupId = groupId,
                ZOrder = z++,
            },
        };

        // Horizontal inner dividers snapped to integer dot rows.
        int minDividerY = spec.Y + outer;
        int maxDividerY = Math.Max(minDividerY, spec.Y + height - outer - inner);
        for (int r = 1; r < rows; r++)
        {
            int rawY = spec.Y + (int)Math.Round(r * (double)height / rows) - (inner / 2);
            int y = Math.Clamp(rawY, minDividerY, maxDividerY);
            elements.Add(new LineElement
            {
                Name = $"Table row {r}",
                X = spec.X,
                Y = y,
                IsVertical = false,
                LengthDots = width,
                ThicknessDots = inner,
                GroupId = groupId,
                ZOrder = z++,
            });
        }

        // Vertical inner dividers snapped to integer dot columns.
        int minDividerX = spec.X + outer;
        int maxDividerX = Math.Max(minDividerX, spec.X + width - outer - inner);
        for (int c = 1; c < cols; c++)
        {
            int rawX = spec.X + (int)Math.Round(c * (double)width / cols) - (inner / 2);
            int x = Math.Clamp(rawX, minDividerX, maxDividerX);
            elements.Add(new LineElement
            {
                Name = $"Table col {c}",
                X = x,
                Y = spec.Y,
                IsVertical = true,
                LengthDots = height,
                ThicknessDots = inner,
                GroupId = groupId,
                ZOrder = z++,
            });
        }

        return elements;
    }
}
