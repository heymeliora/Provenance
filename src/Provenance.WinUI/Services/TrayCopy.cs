using System.Diagnostics;
using System.IO;
using Provenance.WinUI.Win32;
using Serilog;

namespace Provenance.WinUI.Services;

internal static class TrayCopy
{
    internal static readonly uint ReuseMessage = TrayApi.RegisterWindowMessage("Provenance.ReuseTrayCopy");
    private const uint AbortIfHung = 0x2;
    private const uint TimeoutMs = 2000;
    private const long TotalMs = 5000;

    internal static bool ReuseRunning()
    {
        try
        {
            if (ReuseMessage == 0 || Environment.ProcessPath is not { } ownPath) return false;
            var own = Path.GetFullPath(ownPath);
            var processes = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(own));
            var pids = new HashSet<uint>();
            foreach (var process in processes)
            {
                using (process)
                {
                    if (process.Id == Environment.ProcessId) continue;
                    try
                    {
                        if (process.MainModule?.FileName is { } path
                            && string.Equals(Path.GetFullPath(path), own, StringComparison.OrdinalIgnoreCase))
                            pids.Add((uint)process.Id);
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
                    {
                        Log.Debug(ex, "Couldn't identify another Provenance process ({Pid})", process.Id);
                    }
                }
            }
            if (pids.Count == 0) return false;

            var watch = Stopwatch.StartNew();
            bool reused = false;
            TrayApi.EnumWindows((window, _) =>
            {
                if (watch.ElapsedMilliseconds >= TotalMs) return false;
                TrayApi.GetWindowThreadProcessId(window, out var pid);
                if (!pids.Contains(pid)) return true;
                TrayApi.AllowSetForegroundWindow(pid);
                reused = TrayApi.SendMessageTimeout(window, ReuseMessage, UIntPtr.Zero, IntPtr.Zero,
                    AbortIfHung, TimeoutMs, out var answer) != IntPtr.Zero && answer == new IntPtr(1);
                return !reused;
            }, IntPtr.Zero);

            if (reused) Log.Information("An idle copy of Provenance in the tray was restored, so this copy isn't opening");
            return reused;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Could not ask another copy of Provenance to open, starting normally");
            return false;
        }
    }
}
