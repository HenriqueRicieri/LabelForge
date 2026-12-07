using LabelForge.Core.Io;
using LabelForge.Core.Model;
using LabelForge.Core.Rendering;
using LabelForge.Core.Templating;
using LabelForge.Core.Zpl;

namespace LabelForge.Tests;

public sealed class ZplFormatterAndCsvTemplateTests
{
    [Fact]
    public void Format_BreaksMinifiedZplIntoReadableLines_AndIsIdempotent()
    {
        const string minified =
            "^XA^CI28^PW800^LL480^FO40,40^A0N,40,40^FD##PRODUTO##^FS^FO40,120^BY2,3,80^BCN,80,Y,N,N^FD##CODIGO##^FS^FO20,20^GB760,440,3^FS^XZ";

        string formatted = ZplFormatter.Format(minified);

        string expected = string.Join('\n',
        [
            "^XA",
            "^CI28",
            "^PW800",
            "^LL480",
            "^FO40,40^A0N,40,40^FD##PRODUTO##^FS",
            "^FO40,120^BY2,3,80^BCN,80,Y,N,N^FD##CODIGO##^FS",
            "^FO20,20^GB760,440,3^FS",
            "^XZ",
        ]);

        Assert.Equal(expected, formatted);
        Assert.Equal(formatted, ZplFormatter.Format(formatted));
    }

    [Fact]
    public void Format_PreservesCommentsDirectivesAndFieldDataVerbatim()
    {
        const string input =
            "##@SET_PRINTER(1)##\r\n// Atak header\r\n^XA^PW800^LL480\r\n^FO10,10^A0N,30,30^FDLine 1  with spaces^FS\r\n##@PRINT_REGION(A=1)##\r\n^XZ";

        string formatted = ZplFormatter.Format(input);

        Assert.Contains("##@SET_PRINTER(1)##", formatted, StringComparison.Ordinal);
        Assert.Contains("// Atak header", formatted, StringComparison.Ordinal);
        Assert.Contains("^FDLine 1  with spaces^FS", formatted, StringComparison.Ordinal);
        Assert.Contains("##@PRINT_REGION(A=1)##", formatted, StringComparison.Ordinal);
    }

    [Fact]
    public void Format_ProducesZeroPixelDiffAcrossEntireCorpus()
    {
        var substitutor = new TemplateSubstitutor();
        var renderer = new BinaryKitsRenderer();

        foreach (string path in TestCorpus.Files())
        {
            string original = ZplTextFile.ReadFile(path).Text;
            string formatted = ZplFormatter.Format(original);

            RenderResult before = renderer.Render(substitutor.Substitute(original), 100, 150, 8);
            RenderResult after = renderer.Render(substitutor.Substitute(formatted), 100, 150, 8);

            Assert.True(before.Png.Length > 0, $"Original failed to render: {Path.GetFileName(path)}");
            Assert.True(after.Png.Length > 0, $"Formatted failed to render: {Path.GetFileName(path)}");

            RenderDifference diff = RenderComparison.Compare(before.Png, after.Png);
            Assert.True(
                diff.Comparable && diff.DisagreeingPixels == 0,
                $"Format altered rendered pixels on {Path.GetFileName(path)}: {diff.Summary}");
        }
    }

    [Fact]
    public void BuildTemplateCsv_RoundTripsBackIntoCsvTableWithSamplesAndMacros()
    {
        var doc = new LabelDocument { WidthMm = 100, HeightMm = 60, Dpmm = 8 };
        doc.Elements.Add(new TextElement { X = 10, Y = 10, Text = "##PRODUTO## ##PESO@0,000##" });
        doc.Elements.Add(new TextElement { X = 10, Y = 60, Text = "##@Abate.maturidade(COD_MATURIDADE)##" });
        doc.Elements.Add(new TextElement { X = 10, Y = 100, Text = "##SEQ##" });
        doc.Variables["SEQ"] = new VariableDefinition { Kind = VariableKind.Counter };
        doc.SampleValues["PRODUTO"] = "Coração; Especial";
        doc.SampleValues["PESO"] = "12,5";
        doc.SampleValues["@Abate.maturidade(COD_MATURIDADE)"] = "M";

        string csv = CsvBatchEngine.BuildTemplateCsv(doc);
        byte[] bomBytes = CsvBatchEngine.EncodeTemplateCsvUtf8Bom(csv);

        Assert.Equal(0xEF, bomBytes[0]);
        Assert.Equal(0xBB, bomBytes[1]);
        Assert.Equal(0xBF, bomBytes[2]);

        CsvTable parsed = CsvTable.Parse(CsvTable.DecodeBytes(bomBytes));
        Assert.Equal(';', parsed.Delimiter);
        Assert.Equal(["PRODUTO", "PESO", "@Abate.maturidade(COD_MATURIDADE)"], parsed.Headers);
        CsvRecord row = Assert.Single(parsed.Rows);
        Assert.Equal("Coração; Especial", row.Values["PRODUTO"]);
        Assert.Equal("12,5", row.Values["PESO"]);
        Assert.Equal("M", row.Values["@Abate.maturidade(COD_MATURIDADE)"]);
    }

    [Fact]
    public void BuildTemplateCsvFromZpl_ExtractsVariablesAndScriptCalls()
    {
        const string zpl = "^XA^FO10,10^FD##LOTE## ##DATA@dd/MM/yyyy## ##@Abate.CodMercado(MERCADO)## ##@SET_PRINTER(1)##^FS^XZ";

        string csv = CsvBatchEngine.BuildTemplateCsvFromZpl(zpl);
        CsvTable table = CsvTable.Parse(csv);

        Assert.Equal(["LOTE", "DATA", "@Abate.CodMercado(MERCADO)"], table.Headers);
        CsvRecord row = Assert.Single(table.Rows);
        Assert.Equal(TemplateSubstitutor.DefaultSampleValue, row.Values["LOTE"]);
        Assert.Equal("CodMercado", row.Values["@Abate.CodMercado(MERCADO)"]);
    }
}
