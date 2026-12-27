using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using LabelForge.Core.Printing;

namespace LabelForge.App.Services;

/// <summary>Spooler calls can block on a remote queue. Never run them on the UI thread.</summary>
public interface IWindowsPrintQueues
{
    Task<IReadOnlyList<string>> ListAsync();
    Task SendAsync(string queue, byte[] bytes);
}

internal sealed class WindowsPrintQueues : IWindowsPrintQueues
{
    public Task<IReadOnlyList<string>> ListAsync() => Task.Run(() =>
        OperatingSystem.IsWindows() ? WindowsRawPrinter.GetInstalledPrinters() : Array.Empty<string>());

    public Task SendAsync(string queue, byte[] bytes) => Task.Run(() =>
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        WindowsRawPrinter.Send(queue, bytes);
    });
}
