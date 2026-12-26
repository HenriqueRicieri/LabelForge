using LabelForge.Core.Io;
using LabelForge.Core.Model;
using LabelForge.Core.Printing;
using LabelForge.Core.Rendering;
using LabelForge.Core.Templating;
using SkiaSharp;
using ZXing;
using ZXing.Common;

namespace LabelForge.Tests;

public sealed class TemplateFieldTests
{
    [Theory]
    [InlineData("", "##LOT##", "LOTE_41", "LOTE_41")]
    [InlineData("^FH_", "##LOT##", "LOTE_41", "LOTE_41")]
    [InlineData("^FH", "##LOT##", "LOTE_41", "LOTE_41")]
    [InlineData("^FH|", "##LOT##", "LOTE|41", "LOTE|41")]
    [InlineData("^FH_", "LOTE_##LOT##", "41", "LOTE_41")]
    [InlineData("^FH_", "##LOT##41", "LOTE_", "LOTE_41")]
    [InlineData("^FH_", "LOTE_2D##LOT##", "41", "LOTE-41")]
    [InlineData("^FH_", "LOTE_5F##LOT##", "41", "LOTE_41")]
    [InlineData("^FH_", "##LOT##", "LOTE_X1", "LOTE_X1")]
    [InlineData("^FH_", "LOTE_4##LOT##", "1", "LOTE_41")]
    [InlineData("^FH_", "LOTE_##LOT##1", "4", "LOTE_41")]
    [InlineData("^FH_", "LOTE_##LOT##41", "", "LOTE_41")]
    [InlineData("^FH_", "LOTE_5f##LOT##", "41", "LOTE_41")]
    public Task RawExport_DecodesToTheOriginalValue(string prefix, string pattern, string value, string expected)
    {
        string template = $"^XA^PW800^LL480^CI0^FO70,70^BY3^BCN,110,N,N,N,N{prefix}^FD{pattern}^FS^XZ";
        return CheckExportAsync("label.zpl", template, value, expected);
    }

    [Fact]
    public Task ProjectExport_PreservesTheSameLiteralValue()
    {
        var doc = new LabelDocument { WidthMm = 100, HeightMm = 60, Dpmm = 8 };
        doc.Elements.Add(new BarcodeElement
        {
            X = 70, Y = 70, HeightDots = 110, ModuleWidthDots = 3,
            Symbology = BarcodeSymbology.Code128, AddCheckDigit = false, PrintInterpretationLine = false,
            FieldHexIndicator = '_', Data = "##LOT##",
        });
        return CheckExportAsync("label.lfl", LabelDocumentJson.Serialize(doc), "LOTE_41", "LOTE_41");
    }

    // The expected payload comes from the input, independently of the ZPL being tested.
    private static async Task CheckExportAsync(string name, string template, string value, string expected)
    {
        DirectoryInfo dir = Directory.CreateTempSubdirectory("lf-field-");
        try
        {
            string input = Path.Combine(dir.FullName, name);
            string csv = Path.Combine(dir.FullName, "data.csv");
            string output = Path.Combine(dir.FullName, "out.zpl");
            await File.WriteAllTextAsync(input, template);
            await File.WriteAllTextAsync(csv, $"LOT;OTHER\n{value};x\n");
            var errors = new StringWriter();
            int result = await BatchCli.RunAsync(["export", input, "--data", csv, "--output", output], TextWriter.Null, errors);
            Assert.True(result == CliExitCode.Ok, errors.ToString());
            Assert.Equal(template, await File.ReadAllTextAsync(input));

            string zpl = await File.ReadAllTextAsync(output);
            RenderResult rendered = new BinaryKitsRenderer().Render(zpl, 100, 60, 8);
            Assert.Empty(rendered.Errors);
            using var bitmap = SKBitmap.Decode(rendered.Png);
            byte[] rgb = new byte[bitmap.Width * bitmap.Height * 3];
            int i = 0;
            foreach (SKColor pixel in bitmap.Pixels)
            {
                rgb[i++] = pixel.Red;
                rgb[i++] = pixel.Green;
                rgb[i++] = pixel.Blue;
            }

            var source = new RGBLuminanceSource(rgb, bitmap.Width, bitmap.Height, RGBLuminanceSource.BitmapFormat.RGB24);
            Result? decoded = new MultiFormatReader().decode(new BinaryBitmap(new HybridBinarizer(source)));
            Assert.NotNull(decoded);
            Assert.Equal(BarcodeFormat.CODE_128, decoded.BarcodeFormat);
            Assert.Equal(expected, decoded.Text);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("^CI0^FH_^FD", "S_C6o ", "São_41^~", "S_C6o S_C6o_5F41_5E_7E")]
    [InlineData("^CI27^FH|^FV", "S|E3o ", "São|41^~", "S|E3o S|E3o|7C41|5E|7E")]
    [InlineData("^CI28^FH^FD", "S_C3_A3o ", "São_41^~", "S_C3_A3o São_5F41_5E_7E")]
    [InlineData("^FH_^FD", "_41_42", "_43", "_41_42_5F43")]
    [InlineData("^FH_^FV", "", "_C6", "_5FC6")]
    [InlineData("^FH|^FV", "LOT|", "4a", "LOT|7C4a")]
    [InlineData("^FH_^FD", "_5F", "41", "_5F41")]
    [InlineData("^FH_^FD", "", "^FS^XZ~JR", "_5EFS_5EXZ_7EJR")]
    public void ExistingEscapesBelongToTheTemplate(string command, string prefix, string value, string expected)
    {
        string template = $"^XA{command}{prefix}##FIELD##^FS^XZ";
        Assert.Equal($"^XA{command}{expected}^FS^XZ", ZplTemplateFiller.Fill(template, _ => value));
    }

    [Fact]
    public void CodePagePersistsAcrossFormatsAndIndicatorIsLocalToItsField()
    {
        string template = "^XA^CI27^FH|^FD{{LOT}}^FS^XZ^XA^FD{{LOT}}^FS^XZ";
        Assert.Equal("^XA^CI27^FH|^FD|E3|7C41^FS^XZ^XA^FH_^FD_E3|41^FS^XZ",
            ZplTemplateFiller.Fill(template, _ => "ã|41", new MarkerSyntax("{{", "}}", '@')));
    }

    [Fact]
    public void AdjacentMarkersAreResolvedOnceWithoutCreatingAnEscape()
    {
        int calls = 0;
        string text = ZplTemplateFiller.Fill("^XA^FH_^FD##A####B##^FS^XZ", key =>
        {
            calls++;
            return key == "A" ? "LOT_4" : "1";
        });
        Assert.Equal("^XA^FH_^FDLOT_5F41^FS^XZ", text);
        Assert.Equal(2, calls);
    }

    [Fact]
    public void PlainValuesAndFunctionsAreResolvedOnceAndDirectivesAreRemoved()
    {
        var calls = new List<string>();
        string text = ZplTemplateFiller.Fill("^XA^FD##A####@SET_PRINTER(1)####@Calc.F(X)##^FS^XZ", key =>
        {
            calls.Add(key);
            return key == "A" ? "##B##" : "41";
        });
        Assert.Equal("^XA^FD##B##41^FS^XZ", text);
        Assert.Equal(["A", "@Calc.F(X)"], calls);
    }

    [Fact]
    public void ExhaustingTheUsualIndicatorsNeverExposesACommand()
    {
        const string all = "_\\|#%$@!";
        string text = ZplTemplateFiller.Fill("^XA^FD_41##V##^FS^XZ", _ => all + "^XZ~JR");
        Assert.Equal("^XA^FH_^FD_5F41_5F\\|#%$@!_5EXZ_7EJR^FS^XZ", text);
    }
}
