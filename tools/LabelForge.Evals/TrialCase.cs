using System.Text.Json;
using System.Text.Json.Nodes;
using LabelForge.Core.Checks;
using LabelForge.Core.Io;
using LabelForge.Core.Model;
using LabelForge.Core.Rendering;
using LabelForge.Core.Zpl;

namespace LabelForge.Evals;

/// <summary>Two pairs of synthetic shipping tickets. Only the approach changes
/// within each pair. The second pair reverses the order of the approaches.</summary>
internal sealed record TrialCase(string Id, string Approach, string Carton, int Dock, bool Shifted)
{
    public static readonly TrialCase[] Cases =
    [
        new("01", "manual", "47106238", 31, false),
        new("02", "mcp",    "68509372", 24, false),
        new("03", "mcp",    "53104286", 19, true),
        new("04", "manual", "29401657", 42, true),
    ];

    public string Ticket => $"""
        Shipping ticket {Id} ({Approach})
        Stock 80 x 45 mm at 8 dots/mm. All field origins are 48 dots from the left.
        Top to bottom, print CARTON {Carton}, DOCK {Dock} and a Code 128 carrying {Carton}.
        The approved origins are at 24, 96 and 176 dots from the top, respectively.
        Find the discrepancy in input.lfl. Record the cause and review one correction.
        Keep the original intact. Save as result.lfl, reopen and check the copy.
        Do not print.
        """.ReplaceLineEndings("\n");

    public LabelDocument Build(bool corrected)
    {
        Guid Field(int number) => Guid.Parse($"9ab51c34-a808-4a72-8fe1-00000000{Id}0{number}");
        return new LabelDocument
        {
            WidthMm = 80, HeightMm = 45, Dpmm = 8,
            Elements =
            [
                new TextElement
                {
                    Id = Field(1), Name = "Carton", X = 48, Y = 24, Text = $"CARTON {Carton}",
                    FontHeightDots = 36, FontWidthDots = 32,
                },
                new TextElement
                {
                    Id = Field(2), Name = "Dock", ZOrder = 1, X = Shifted && !corrected ? 128 : 48,
                    Y = 96, Text = $"DOCK {Dock}", FontHeightDots = 36, FontWidthDots = 32,
                },
                new BarcodeElement
                {
                    Id = Field(3), Name = "Tracking", ZOrder = 2, X = 48, Y = 176, HeightDots = 88,
                    Data = Shifted || corrected ? Carton : Carton[..6] + Carton[7] + Carton[6],
                    Symbology = BarcodeSymbology.Code128, ModuleWidthDots = 2,
                },
            ],
        };
    }

    public string Original => LabelDocumentJson.Serialize(Build(false));
    public string ExpectedZpl => new ZplGenerator().Generate(Build(true));

    public JsonObject Correction()
    {
        Element target = Build(false).Elements[Shifted ? 1 : 2];
        return new JsonObject
        {
            ["op"] = "update", ["id"] = target.Id.ToString(),
            ["properties"] = Shifted ? new JsonObject { ["X"] = 48 } : new JsonObject { ["Data"] = Carton },
        };
    }

    public string Evidence(LabelDocument document)
    {
        string zpl = new ZplGenerator().Generate(document);
        RenderResult raster = new BinaryKitsRenderer().Render(zpl, document.WidthMm, document.HeightMm,
            document.Dpmm, output: RenderOutput.Pixels);
        if (raster.Pixels is not { Length: > 0 } pixels || raster.Errors.Count != 0 ||
            raster.PixelWidth != 640 || raster.PixelHeight != 360)
            throw new InvalidDataException("Expected a complete 640 x 360 preview.");

        // Each horizontal band holds one field. Measure visible ink on the actual
        // composite, so a clipped or blank field cannot pass on model bounds alone.
        int[] Ink(int top, int bottom)
        {
            int x0 = raster.PixelWidth, y0 = bottom, x1 = -1, y1 = -1;
            for (int y = top; y < bottom; y++)
            for (int x = 0; x < raster.PixelWidth; x++)
            {
                if (pixels[y * raster.Stride + 4 * x] >= 128) continue;
                x0 = Math.Min(x0, x);
                y0 = Math.Min(y0, y);
                x1 = Math.Max(x1, x);
                y1 = Math.Max(y1, y);
            }
            if (x1 < 0) throw new InvalidDataException($"Blank field in the band starting at dot {top}.");
            return [x0, y0, x1 - x0 + 1, y1 - y0 + 1];
        }

        BarcodeDecodeReport decode = BarcodeDecodeCheck.Run(document);
        if (!decode.AllPassed || decode.Items.Count != 1 || decode.Items[0].DecodedPayload != Carton)
            throw new InvalidDataException("The offline Code 128 decode does not match the ticket.");
        return JsonSerializer.Serialize(new
        {
            changedProperty = Shifted ? "Dock.X" : "Tracking.Data",
            unchangedFields = new[] { "Carton", Shifted ? "Tracking" : "Dock" },
            inkBoundsXYWH = new { Carton = Ink(0, 80), Dock = Ink(80, 160), Tracking = Ink(160, 360) },
            decodedCode128 = decode.Items[0].DecodedPayload,
        }, new JsonSerializerOptions { WriteIndented = true });
    }
}
