using System.Diagnostics;
using Avalonia.Headless;
using Avalonia.Threading;

internal static class E2EPump
{
    internal static void Pump(int milliseconds) => Run(milliseconds, 20);

    internal static void PumpFrequent(int milliseconds) => Run(milliseconds, 10);

    private static void Run(int milliseconds, int sleepMilliseconds)
    {
        var timer = Stopwatch.StartNew();
        while (timer.ElapsedMilliseconds < milliseconds)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Thread.Sleep(sleepMilliseconds);
        }
    }
}
