using System.Text;
using LabelForge.Core.Fields;
using LabelForge.Core.Model;
using LabelForge.Core.Templating;

namespace LabelForge.Tests;

public sealed class TemplateModifierAndMacroTests
{
    [Fact]
    public void Scanner_DistinguishesScriptFunctionCallsFromControlDirectives()
    {
        TemplateSegment[] segments =
            TemplateScanner.Scan(
                "##@SET_PRINTER(1)## ##@PRINT_REGION(A=1,B=2)## ##@Abate.maturidade(COD_MATURIDADE)## ##LOTE##",
                MarkerSyntax.Default).ToArray();

        TemplateSegment[] nonLiterals = segments.Where(s => s.Kind != TemplateSegmentKind.Literal).ToArray();
        Assert.Equal(4, nonLiterals.Length);
        Assert.Equal(TemplateSegmentKind.Directive, nonLiterals[0].Kind);
        Assert.Equal(TemplateSegmentKind.Directive, nonLiterals[1].Kind);
        Assert.Equal(TemplateSegmentKind.FunctionCall, nonLiterals[2].Kind);
        Assert.Equal("@Abate.maturidade(COD_MATURIDADE)", nonLiterals[2].Inner);
        Assert.Equal(TemplateSegmentKind.Variable, nonLiterals[3].Kind);
        Assert.Equal("LOTE", nonLiterals[3].Inner);
    }

    [Fact]
    public void Substitutor_RendersFunctionCallSamplesAndCompactFallback_WhileDroppingDirectives()
    {
        var sut = new TemplateSubstitutor();

        string withSample = sut.Substitute(
            "##@SET_PRINTER(1)##^FD##@Abate.maturidade(COD_MATURIDADE)##^FS",
            inner => inner == "@Abate.maturidade(COD_MATURIDADE)" ? "M" : null);
        Assert.Equal("^FDM^FS", withSample);

        string withFallback = sut.Substitute(
            "##@SET_PRINTER(1)##^FD##@Abate.maturidade(COD_MATURIDADE)##^FS");
        Assert.Equal("^FDmaturidade^FS", withFallback);

        string withTrailingMask = sut.Substitute(
            "^FD##@calculosDois.ConverterNNN_D(TABELA[1].PERCENTUAL)@0##^FS");
        Assert.Equal("^FD0^FS", withTrailingMask);
    }

    [Theory]
    [InlineData("20261207991122", "RASTREABILIDADE@SUBSTRING(1,10)", "2026120799")]
    [InlineData("20261207991122", "RASTREABILIDADE@SUBSTRING(5,6)", "12")]
    [InlineData("20261207991122", "RASTREABILIDADE@SUBSTRING(11,12)", "11")]
    [InlineData("12.5", "PESO_LIQUIDO@0,000", "12,500")]
    [InlineData("12,5", "PESO_LIQUIDO@0.000", "12.500")]
    [InlineData("10", "PESO_LIQUIDO@0,000 [libra]", "22,046")]
    [InlineData("7", "QUANTIDADE@000", "007")]
    [InlineData("42", "CODIGO_PRODUTO@000000", "000042")]
    [InlineData("2026-12-07", "DATA_PRODUCAO@dd/MM/yyyy", "07/12/2026")]
    [InlineData("07/12/2026", "DATA_PRODUCAO@ddMMyyyy", "07122026")]
    [InlineData("Picanha Bovina Ção", "DESC_PRODUTO_ROT@ACENTUA", "Picanha Bovina Ção")]
    [InlineData("not-a-number", "PESO_LIQUIDO@0,000", "not-a-number")]
    [InlineData("ABC", "RASTREABILIDADE@SUBSTRING(10,12)", "")]
    public void Modifier_AppliesFormattingSafely(string raw, string inner, string expected)
    {
        Assert.Equal(expected, TemplateModifier.Apply(raw, inner));
    }

    [Fact]
    public void DiscoverAllPreviewKeys_IncludesFunctionCalls_WithoutPollutingUnknownFieldCheck()
    {
        var doc = new LabelDocument();
        doc.Elements.Add(new TextElement { Text = "##LOTE## ##@Abate.maturidade(COD_MATURIDADE)## ##@SET_PRINTER(1)##" });

        Assert.Equal(["LOTE"], TemplateVariables.Discover(doc));
        Assert.Equal(
            ["LOTE", "@Abate.maturidade(COD_MATURIDADE)"],
            TemplateVariables.DiscoverAllPreviewKeys(doc));

        var catalog = new FieldCatalog("Abate", [new FieldDefinition("LOTE")]);
        Assert.Empty(UnknownFieldCheck.Check(doc, catalog));

        doc.SampleValues["@Abate.maturidade(COD_MATURIDADE)"] = "C";
        Assert.Equal("C", VariableValues.ForPreview(doc, "@Abate.maturidade(COD_MATURIDADE)", DateTime.UnixEpoch));
    }

    [Fact]
    public void CsvTable_LoadFile_DecodesWindows1252AccentedCsv()
    {
        string path = Path.Combine(Path.GetTempPath(), $"lf-cp1252-{Guid.NewGuid():N}.csv");
        try
        {
            Encoding cp1252 = CodePagesEncodingProvider.Instance.GetEncoding(1252) ?? Encoding.Latin1;
            File.WriteAllBytes(path, cp1252.GetBytes("PRODUTO;PESO\r\nCoração Bovino;12,5\r\n"));

            CsvTable table = CsvTable.LoadFile(path);

            Assert.Equal(';', table.Delimiter);
            Assert.Equal("Coração Bovino", Assert.Single(table.Rows).Values["PRODUTO"]);
            Assert.Equal("12,5", table.Rows[0].Values["PESO"]);
        }
        finally
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    [Fact]
    public void CsvBatchEngine_AppliesModifiersAndOptionalFunctionCallColumns()
    {
        var doc = new LabelDocument { WidthMm = 100, HeightMm = 60, Dpmm = 8 };
        doc.Elements.Add(new TextElement
        {
            X = 10,
            Y = 10,
            Text = "##PESO@0,000## ##@Abate.maturidade(COD_MATURIDADE)##",
        });

        CsvTable csvWithoutMacro = CsvTable.Parse("PESO\n12.5\n");
        CsvBatchResult batch1 = CsvBatchEngine.BuildBatch(doc, csvWithoutMacro);
        Assert.True(batch1.Success);
        Assert.Contains("12,500", batch1.Zpl, StringComparison.Ordinal);

        CsvTable csvWithMacro = CsvTable.Parse("PESO;Abate.maturidade\n12.5;M\n");
        CsvBatchResult batch2 = CsvBatchEngine.BuildBatch(doc, csvWithMacro);
        Assert.True(batch2.Success);
        Assert.Contains("12,500 M", batch2.Zpl, StringComparison.Ordinal);
    }
}
