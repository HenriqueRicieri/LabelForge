using LabelForge.Core.Model;
using LabelForge.Core.Templating;

namespace LabelForge.Tests;

public sealed class MarkerCompletionTests
{
    [Fact]
    public void Find_ReturnsNull_AfterClosedMarkerWithoutModifier()
    {
        Assert.Null(MarkerCompletion.Find("##SHIP_DATE##", "##SHIP_DATE##".Length));
        Assert.Null(MarkerCompletion.Find("##LOTE## done", "##LOTE## done".Length));
        Assert.Null(MarkerCompletion.Find("##LOTE## @ office", "##LOTE## @ office".Length));
    }

    [Fact]
    public void Find_SplicesModifierInsideClosedVariableMarker()
    {
        const string typed = "##SHIP_DATE##@dd";
        MarkerCompletionContext? ctx = MarkerCompletion.Find(typed, typed.Length);

        Assert.NotNull(ctx);
        Assert.Equal(MarkerCompletionKind.Modifier, ctx.Kind);
        Assert.Equal(0, ctx.ReplaceStart);
        Assert.Equal("SHIP_DATE", ctx.FieldPart);
        Assert.Equal("@dd", ctx.Query);
        Assert.False(ctx.HasClosingDelimiterAfterCaret);

        string applied = MarkerCompletion.Apply(typed, ctx, "@dd/MM/yyyy", isModifier: true);
        Assert.Equal("##SHIP_DATE@dd/MM/yyyy##", applied);
    }

    [Fact]
    public void Find_PreservesSurroundingText_WhenSplicingModifierAfterClosedMarker()
    {
        const string text = "Date: ##SHIP_DATE##@dd (UTC)";
        int caret = text.IndexOf(" (UTC)", StringComparison.Ordinal);
        MarkerCompletionContext? ctx = MarkerCompletion.Find(text, caret);

        Assert.NotNull(ctx);
        Assert.Equal(MarkerCompletionKind.Modifier, ctx.Kind);
        string applied = MarkerCompletion.Apply(text, ctx, "@dd/MM/yyyy", isModifier: true);
        Assert.Equal("Date: ##SHIP_DATE@dd/MM/yyyy## (UTC)", applied);
    }

    [Fact]
    public void Find_AbsorbsTrailingClose_WhenEditingBeforeExistingClosingDelimiter()
    {
        const string inside = "##SHIP_DATE@dd##";
        int insideCaret = "##SHIP_DATE@dd".Length;
        MarkerCompletionContext? insideCtx = MarkerCompletion.Find(inside, insideCaret);

        Assert.NotNull(insideCtx);
        Assert.Equal(MarkerCompletionKind.Modifier, insideCtx.Kind);
        Assert.True(insideCtx.HasClosingDelimiterAfterCaret);
        Assert.Equal("##SHIP_DATE@dd/MM/yyyy##", MarkerCompletion.Apply(inside, insideCtx, "@dd/MM/yyyy", isModifier: true));

        const string stray = "##SHIP_DATE##@dd##";
        int strayCaret = "##SHIP_DATE##@dd".Length;
        MarkerCompletionContext? strayCtx = MarkerCompletion.Find(stray, strayCaret);

        Assert.NotNull(strayCtx);
        Assert.Equal(MarkerCompletionKind.Modifier, strayCtx.Kind);
        Assert.True(strayCtx.HasClosingDelimiterAfterCaret);
        Assert.Equal("##SHIP_DATE@dd/MM/yyyy##", MarkerCompletion.Apply(stray, strayCtx, "@dd/MM/yyyy", isModifier: true));
    }

    [Fact]
    public void Find_SupportsSecondOpenMarkerAfterClosedMarker()
    {
        const string text = "##LOTE## / ##SE";
        MarkerCompletionContext? ctx = MarkerCompletion.Find(text, text.Length);

        Assert.NotNull(ctx);
        Assert.Equal(MarkerCompletionKind.FieldOrFunction, ctx.Kind);
        Assert.Equal("##LOTE## / ".Length, ctx.ReplaceStart);
        Assert.Equal("SE", ctx.Query);
        Assert.Equal("##LOTE## / ##SERIE##", MarkerCompletion.Apply(text, ctx, "##SERIE##", isModifier: false));
    }

    [Fact]
    public void Find_SupportsTrailingModifierOnFunctionCalls_AndIgnoresControlDirectives()
    {
        const string closedFn = "##@calculosDois.ConverterNNN_D(X)##@0";
        MarkerCompletionContext? fnCtx = MarkerCompletion.Find(closedFn, closedFn.Length);

        Assert.NotNull(fnCtx);
        Assert.Equal(MarkerCompletionKind.Modifier, fnCtx.Kind);
        Assert.Equal("@calculosDois.ConverterNNN_D(X)", fnCtx.FieldPart);
        Assert.Equal("##@calculosDois.ConverterNNN_D(X)@0,000##", MarkerCompletion.Apply(closedFn, fnCtx, "@0,000", isModifier: true));

        const string openFn = "##@calculosDois.ConverterNNN_D(X)@0";
        MarkerCompletionContext? openFnCtx = MarkerCompletion.Find(openFn, openFn.Length);
        Assert.NotNull(openFnCtx);
        Assert.Equal(MarkerCompletionKind.Modifier, openFnCtx.Kind);
        Assert.Equal("##@calculosDois.ConverterNNN_D(X)@0,000##", MarkerCompletion.Apply(openFn, openFnCtx, "@0,000", isModifier: true));

        Assert.Null(MarkerCompletion.Find("##@SET_PRINTER(1)##@", "##@SET_PRINTER(1)##@".Length));
    }

    [Fact]
    public void Find_HonorsCustomMarkerDelimiters()
    {
        var syntax = new MarkerSyntax("{{", "}}", '|');
        const string text = "{{SHIP_DATE}}|dd";
        MarkerCompletionContext? ctx = MarkerCompletion.Find(text, text.Length, syntax);

        Assert.NotNull(ctx);
        Assert.Equal(MarkerCompletionKind.Modifier, ctx.Kind);
        Assert.Equal("{{SHIP_DATE|dd/MM/yyyy}}", MarkerCompletion.Apply(text, ctx, "|dd/MM/yyyy", isModifier: true, syntax));
    }
}
