using LabelForge.Core.Zpl;

namespace LabelForge.Tests;

public sealed class ZplCommandCatalogTests
{
    [Fact]
    public void SuggestsZplCommands_WhenTypingCaretOrTildePrefix()
    {
        const string zpl = "^XA\n^F";
        ZplCompletionResult? result = ZplCommandCatalog.GetSuggestions(zpl, zpl.Length);

        Assert.NotNull(result);
        Assert.Equal(4, result.ReplaceOffset);
        Assert.Equal(2, result.ReplaceLength);
        Assert.Contains(result.Items, i => i.InsertText == "^FO");
        Assert.Contains(result.Items, i => i.InsertText == "^FD");
        Assert.Contains(result.Items, i => i.InsertText == "^FB");
        Assert.Contains(result.Items, i => i.InsertText == "^FS");
        Assert.DoesNotContain(result.Items, i => i.InsertText == "^BC");

        const string tilde = "~H";
        ZplCompletionResult? tildeResult = ZplCommandCatalog.GetSuggestions(tilde, tilde.Length);
        Assert.NotNull(tildeResult);
        Assert.Contains(tildeResult.Items, i => i.InsertText == "~HS");
        Assert.Contains(tildeResult.Items, i => i.InsertText == "~HI");
    }

    [Fact]
    public void SuggestsCatalogFieldsAndMacros_InsideOpenMarker()
    {
        var catalog = new (string InsertText, string DisplayName, string Detail, bool IsFunction)[]
        {
            ("##CODIGO_BARRAS##", "CODIGO_BARRAS", "String - tbVolume.codigo", false),
            ("##PESO_LIQUIDO##", "PESO_LIQUIDO", "Decimal", false),
            ("##@Abate.maturidade(COD_MATURIDADE)##", "Abate.maturidade(COD_MATURIDADE)", "Script macro", true),
        };

        const string zpl = "^FO20,20^FD##PESO";
        ZplCompletionResult? fieldResult = ZplCommandCatalog.GetSuggestions(zpl, zpl.Length, catalog);
        Assert.NotNull(fieldResult);
        Assert.Equal(zpl.Length - 6, fieldResult.ReplaceOffset);
        Assert.Equal(6, fieldResult.ReplaceLength);
        Assert.Equal("##PESO_LIQUIDO##", Assert.Single(fieldResult.Items).InsertText);

        const string macroZpl = "^FO20,20^FD##@Abate";
        ZplCompletionResult? macroResult = ZplCommandCatalog.GetSuggestions(macroZpl, macroZpl.Length, catalog);
        Assert.NotNull(macroResult);
        ZplCompletionItem macro = Assert.Single(macroResult.Items);
        Assert.Equal("##@Abate.maturidade(COD_MATURIDADE)##", macro.InsertText);
        Assert.Equal("FN", macro.Category);
    }

    [Fact]
    public void SuggestsModifiers_WhenTypingAtAfterFieldName()
    {
        const string zpl = "^FO20,20^FD##PESO_LIQUIDO@0";
        ZplCompletionResult? result = ZplCommandCatalog.GetSuggestions(zpl, zpl.Length);

        Assert.NotNull(result);
        Assert.Contains(result.Items, i => i.InsertText == "##PESO_LIQUIDO@0,000##" && i.Category == "MOD");
        Assert.Contains(result.Items, i => i.InsertText == "##PESO_LIQUIDO@0,000 [libra]##" && i.Category == "MOD");
    }

    [Fact]
    public void SuggestsModifiers_WhenTypingAtAfterClosedMarker()
    {
        const string zpl = "^FO20,20^FD##SHIP_DATE##@dd";
        ZplCompletionResult? result = ZplCommandCatalog.GetSuggestions(zpl, zpl.Length);

        Assert.NotNull(result);
        Assert.Equal("^FO20,20^FD".Length, result.ReplaceOffset);
        Assert.Equal("##SHIP_DATE##@dd".Length, result.ReplaceLength);
        Assert.Contains(result.Items, i => i.InsertText == "##SHIP_DATE@dd/MM/yyyy##" && i.Category == "MOD");
    }

    [Fact]
    public void ReturnsNull_OutsideCommandsAndMarkers()
    {
        var catalog = new (string InsertText, string DisplayName, string Detail, bool IsFunction)[]
        {
            ("##LOTE##", "LOTE", "String", false),
        };

        Assert.Null(ZplCommandCatalog.GetSuggestions("^FO20,20^FDPlain text", 21, catalog));
        Assert.Null(ZplCommandCatalog.GetSuggestions("^FO20,20^FD##LOTE## done", 24, catalog));
        Assert.Null(ZplCommandCatalog.GetSuggestions("^FO20,20^FD##LOTE##", 19, catalog));
    }
}
