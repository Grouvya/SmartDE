using System.Diagnostics;

namespace GrouvyaDesktop.Services;

/// <summary>Records unusually slow UI or window-enumeration work in the local app log.</summary>
public static class UiPerformanceMonitor
{
    public static void Record(string operation, Stopwatch stopwatch, int thresholdMilliseconds = 150)
    {
        stopwatch.Stop();
        if (stopwatch.ElapsedMilliseconds >= thresholdMilliseconds)
            AppLog.Write($"Slow operation: {operation} took {stopwatch.ElapsedMilliseconds} ms.");
    }
}
