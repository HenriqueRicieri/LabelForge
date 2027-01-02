using System.Collections.Concurrent;
using BinaryKits.Zpl.Viewer.ElementDrawers;
using ZXing.Common;

namespace LabelForge.Core.Model;

/// <summary>
/// How many modules a Data Matrix has, asked of the encoder the preview draws with. The
/// size depends on which of ECC 200's modes the encoder switches between, so counting
/// characters was up to two sizes off on ordinary text and stopped at 52 modules.
/// </summary>
internal static class DataMatrixSymbol
{
    /// <summary>See <see cref="QrSymbol"/>: bounds are asked for on every paint.</summary>
    private const int CacheLimit = 256;

    private static readonly ConcurrentDictionary<(string Data, bool Rectangular), (int Columns, int Rows)> Cache = new();

    /// <summary>Modules across and down for the field data as ^BX receives it.</summary>
    public static (int Columns, int Rows) Modules(string data, bool rectangular)
    {
        if (Cache.TryGetValue((data, rectangular), out (int, int) cached))
        {
            return cached;
        }

        (int, int) modules = Measure(data, rectangular);
        if (Cache.Count >= CacheLimit)
        {
            Cache.Clear();
        }

        Cache[(data, rectangular)] = modules;
        return modules;
    }

    private static (int Columns, int Rows) Measure(string data, bool rectangular)
    {
        try
        {
            BitMatrix symbol = DataMatrixElementDrawer.Encode(data, '_', rectangular);
            return (symbol.Width, symbol.Height);
        }
        catch (ArgumentException)
        {
            // The renderer draws nothing here. Data past the largest symbol keeps that
            // symbol's outline; empty data and characters outside Latin-1 keep the smallest.
            bool tooLong = data.Length > 0 && data.All(c => c <= '\u00FF');
            return tooLong ? (144, 144) : rectangular ? (18, 8) : (10, 10);
        }
    }
}
