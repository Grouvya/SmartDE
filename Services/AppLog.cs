using System;
using System.IO;

namespace GrouvyaDesktop.Services
{
    /// <summary>
    /// Shared app.log writer (19.9.1). Before this, App.Log was private
    /// to App.xaml.cs and TrayAppControlService kept its own copy of the
    /// path logic — every other feature that failed did so silently,
    /// which is exactly how the 19.9.0 fences/tint failures stayed
    /// invisible. One writer now: %AppData%\GrouvyaDesktop\app.log,
    /// timestamped, and it can never throw (a logging failure must not
    /// take the feature down with it).
    /// </summary>
    public static class AppLog
    {
        private static readonly object _lock = new();

        public static void Write(string message)
        {
            try
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "GrouvyaDesktop");
                lock (_lock)
                {
                    Directory.CreateDirectory(dir);
                    File.AppendAllText(Path.Combine(dir, "app.log"),
                        $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}");
                }
            }
            catch { }
        }
    }
}
