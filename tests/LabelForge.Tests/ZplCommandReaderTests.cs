using LabelForge.Core.Io;
using LabelForge.Core.Model;
using LabelForge.Core.Zpl;

namespace LabelForge.Tests;

public sealed class ZplCommandReaderTests
{
    [Fact]
    public void BareTildeInDataMatrixEscapeParameterStaysWithBx()
    {
        const string zpl = "^XA^FO10,20^BXR,8,200,0,0,1,~\r\n^FH\\^FD##EAN##^FS^XZ";

        ZplCommand[] commands = ZplCommandReader.Read(zpl).ToArray();
        Assert.Equal("~", Assert.Single(commands, command => command.Code == "BX").Arg(6));
        Assert.DoesNotContain(commands, command => command.Prefix == '~');

        ZplDocumentImportResult imported = ZplDocumentImport.FromZpl(zpl);
        Assert.Empty(imported.Warnings);
        Assert.IsType<DataMatrixElement>(Assert.Single(imported.Document.Elements));
    }

    [Fact]
    public void CompleteTildeCommandStillStartsAControlCommand()
    {
        const string zpl = "^XA^BXR,8,200,0,0,1,~\r\n~JSN^FDtext ~ here^FS^XZ";

        ZplCommand[] commands = ZplCommandReader.Read(zpl).ToArray();
        Assert.Equal("~", Assert.Single(commands, command => command.Code == "BX").Arg(6));
        Assert.Contains(commands, command => command.Prefix == '~' && command.Code == "JS");
        Assert.Equal("text ~ here", Assert.Single(commands, command => command.Code == "FD").Parameters);
    }

    [Fact]
    public void ConsecutiveCaretsDoNotSwallowFollowingCommand()
    {
        const string zpl =
            "^XA" +
            "^FT20,60^A0N,24,24^^FH^FDfirst^FS" +
            "^FT20,100^A0N,24,24^FH^^FDsecond^FS" +
            "^XZ";

        ZplDocumentImportResult imported = ZplDocumentImport.FromZpl(zpl);

        Assert.Empty(imported.Warnings);
        TextElement[] texts = imported.Document.Elements.OfType<TextElement>().ToArray();
        Assert.Equal(2, texts.Length);
        Assert.Equal("first", texts[0].Text);
        Assert.Equal("second", texts[1].Text);
    }
}
