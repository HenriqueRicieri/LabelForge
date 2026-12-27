using System.ComponentModel;
using System.Runtime.InteropServices;

namespace LabelForge.Core.Printing;

/// <summary>One RAW document after the spooler has accepted StartDocPrinter.</summary>
internal abstract class RawSpoolDocument
{
    protected abstract bool StartPage();
    protected abstract bool Write(byte[] job, out uint written);
    protected abstract bool EndPage();
    protected abstract bool EndDocument();
    protected abstract bool Abort();

    public void Send(byte[] job)
    {
        bool writing = false;
        try
        {
            if (!StartPage()) throw new Win32Exception(Marshal.GetLastWin32Error());
            writing = true;
            if (!Write(job, out uint written) || written != job.Length)
                throw new Win32Exception(Marshal.GetLastWin32Error(), "The spooler did not accept the whole document");
            if (!EndPage() || !EndDocument()) throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        catch (Exception ex)
        {
            // AbortPrinter cannot recall bytes already forwarded to a direct printer.
            Abort();
            if (writing) throw new UncertainPrintException(ex);
            throw;
        }
    }
}
