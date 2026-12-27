using LabelForge.Core.Printing;

namespace LabelForge.Tests;

public class RawSpoolDocumentTests
{
    private sealed class Document(string failure) : RawSpoolDocument
    {
        public List<string> Calls { get; } = [];

        private bool Invoke(string operation)
        {
            Calls.Add(operation);
            return failure != operation;
        }

        protected override bool StartPage() => Invoke("start");
        protected override bool Write(byte[] job, out uint written)
        {
            written = failure is "partial" or "write" ? 1 : (uint)job.Length;
            return Invoke("write");
        }
        protected override bool EndPage() => Invoke("page");
        protected override bool EndDocument() => Invoke("end");
        protected override bool Abort() => Invoke("abort");
    }

    [Theory]
    [InlineData("start", "start,abort")]
    [InlineData("write", "start,write,abort")]
    [InlineData("partial", "start,write,abort")]
    [InlineData("page", "start,write,page,abort")]
    [InlineData("end", "start,write,page,end,abort")]
    public void FailedDocumentIsAbortedWithoutCompletingAnIncompletePage(string failure, string expected)
    {
        var document = new Document(failure);
        Exception? error = Record.Exception(() => document.Send("^XA^XZ"u8.ToArray()));
        Assert.Equal(expected, string.Join(',', document.Calls));
        if (failure == "start") Assert.IsType<System.ComponentModel.Win32Exception>(error);
        else Assert.IsType<UncertainPrintException>(error);
    }

    [Fact]
    public void CompleteDocumentEndsOnce()
    {
        var document = new Document("");
        document.Send("^XA^XZ"u8.ToArray());
        Assert.Equal(["start", "write", "page", "end"], document.Calls);
    }
}
