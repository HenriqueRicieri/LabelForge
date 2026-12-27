namespace LabelForge.Core.Printing;

/// <summary>The transport failed after the first write began. Never assume it is safe to retry.</summary>
public sealed class UncertainPrintException(Exception cause) : IOException(cause.Message, cause);

/// <summary>Reject an overlapping send to the same destination in this process.
/// Queuing the second request would turn a double click into two printed jobs.</summary>
internal sealed class PrintAttempt : IDisposable
{
    private static readonly HashSet<string> Active = new(StringComparer.OrdinalIgnoreCase);
    private readonly string _destination;

    public PrintAttempt(string destination)
    {
        _destination = destination;
        lock (Active)
        {
            if (!Active.Add(destination))
                throw new IOException($"A print job is already in progress for {destination}.");
        }
    }

    public void Dispose()
    {
        lock (Active) Active.Remove(_destination);
    }
}
