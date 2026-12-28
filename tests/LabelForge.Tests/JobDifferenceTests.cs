using LabelForge.Core.Rendering;
using LabelForge.Core.Templating;
using Xunit;

namespace LabelForge.Tests;

public class JobDifferenceTests
{
    private const string Template = "^XA^CI28\n^FO12,30^FD##ITEM##^FS\n^FO70,90^FD##LOT##^FS\n^XZ";
    private static readonly string Job = ZplTemplateFiller.Fill(Template, key => key == "ITEM" ? "Box^1" : "B-02");

    [Fact]
    public void PointsInsideOriginalTemplateAfterFillingAddsAnEscapeCommand()
    {
        Assert.Contains("^FH", Job);
        var difference = JobDifference.First(Template, Job, Job.Replace("B-02", "Q-03"));
        Assert.NotNull(difference);
        Assert.Equal(JobChange.Data, difference.Kind);
        Assert.Equal(2, difference.Field);
        Assert.Equal("LOT", Assert.Single(difference.Markers));
        Assert.Equal("^FDB-02", difference.Expected);
        Assert.Equal("^FDQ-03", difference.Actual);
        var source = difference.Source!.Value;
        Assert.Equal(3, source.Line);
        Assert.Equal("^FD##LOT##", Template.Substring(source.Offset, source.Length));
    }

    [Theory]
    [InlineData("^FO71,90")]
    [InlineData("^FT70,90")]
    public void IdentifiesPlacementEvenWhenTheAnchorChanges(string command)
    {
        var difference = JobDifference.First(Template, Job, Job.Replace("^FO70,90", command));
        Assert.NotNull(difference);
        Assert.Equal(JobChange.Position, difference.Kind);
        Assert.Equal("^FO70,90", difference.Expected);
        Assert.Equal(command, difference.Actual);
        Assert.Equal("LOT", Assert.Single(difference.Markers));
        Assert.Equal(3, difference.Source?.Line);
        Assert.Equal(1, difference.Source?.Column);
    }

    [Fact]
    public void RepeatedFieldsAreIdentifiedWithinTheCorrectFormat()
    {
        const string template = "^XA^FD##LOT##^FS^FD##LOT##^FS^XZ";
        const string job = "^XA^FDA^FS^FDA^FS^XZ";
        var change = JobDifference.First(template + template, job + job, job + "^XA^FDA^FS^FDB^FS^XZ");
        Assert.NotNull(change);
        Assert.Equal(2, change.Format);
        Assert.Equal(2, change.Field);
        Assert.Equal((template + template).LastIndexOf("^FD", StringComparison.Ordinal), change.Source?.Offset);
    }

    [Theory]
    [InlineData("^XA^CI28^FH_^FDCaf_C3_A9^FS^XZ", "^XA^CI28^FDCafé^FS^XZ")]
    [InlineData("^XA^CI27^XZ^XA^FH|^FD|E9^FS^XZ", "^XA^CI27^XZ^XA^FDé^FS^XZ")]
    [InlineData("^XA^FXOld comment^FS^FO1,1^FDTest^FS^XZ", "^XA\n^FO1,1^FDTest^FS\n^XZ")]
    [InlineData("^XA^FH^FD_41^FS^FD_41^FS^XZ", "^XA^FDA^FS^FD_41^FS^XZ")]
    public void IgnoresEquivalentRepresentations(string a, string b) =>
        Assert.Null(JobDifference.First(a, a, b));

    [Theory]
    [InlineData("^FD X", "^FDX", JobChange.Data)]
    [InlineData("^FVX ", "^FVX", JobChange.Data)]
    [InlineData("^FO3,9", "^FO4,9", JobChange.Position)]
    [InlineData("^CI27", "^CI28", JobChange.Encoding)]
    [InlineData("^PQ2", "^PQ4", JobChange.Command)]
    [InlineData("^GB20,30,1", "^GC20,1", JobChange.Structure)]
    public void NamesTheFirstCommand(string before, string after, JobChange kind)
    {
        var change = JobDifference.First("^XA" + before + "^FS^XZ", "^XA" + before + "^FS^XZ", "^XA" + after + "^FS^XZ");
        Assert.Equal(kind, change?.Kind);
    }

    [Fact]
    public void MissingFieldDoesNotBlameTheFollowingMarker()
    {
        var diff = JobDifference.First(Template, Job, "^XA^CI28^FO70,90^FDB-02^FS^XZ");
        Assert.NotNull(diff);
        Assert.Equal(JobChange.Structure, diff.Kind);
        Assert.Empty(diff.Markers);
    }

    [Fact]
    public void AReceivedLiteralHasNoTemplateField()
    {
        var diff = JobDifference.First(Template, Template, Template.Replace("##LOT##", "literal"), template: false);
        Assert.NotNull(diff);
        Assert.Empty(diff.Markers);
        Assert.Equal("^FD##LOT##", diff.Expected);
    }

    [Fact]
    public void DoesNotInventAnEditorLocationForAnExtraFormat()
    {
        var diff = JobDifference.First(Template, Job, Job + Job);
        Assert.NotNull(diff);
        Assert.Null(diff.Source);
        Assert.Equal(2, diff.Format);
        Assert.Equal(JobChange.Structure, diff.Kind);
    }

    [Fact]
    public void AnUnknownCharacterSetCannotConfirmAVisualMatch()
    {
        const string job = "^XA^CI31^FO10,10^FH^FD_82^FS^XZ";
        var comparison = LabelDiff.CompareJobs(job, job, job, false);
        Assert.False(comparison.PreviewComplete);
        Assert.DoesNotContain("Labels match", comparison.Summary);
    }

    [Fact]
    public void UnmodelledEscapesAreNotInterpretedAsAnotherCodePage()
    {
        const string job = "^XA^CI31^FO10,10^FH^FD_82^FS^XZ";
        var change = JobDifference.First(job, job, job.Replace("_82", "é"));
        Assert.NotNull(change);
        Assert.Equal("^FD_82", change.Expected);
    }

    [Fact]
    public void MissingSelectedFormatIsInconclusive()
    {
        var comparison = LabelDiff.CompareJobs(Template + Template, Job + Job, Job, true, labelIndex: 1);
        Assert.False(comparison.PreviewComplete);
        Assert.Equal(JobChange.Structure, comparison.FirstDifference?.Kind);
    }
}
