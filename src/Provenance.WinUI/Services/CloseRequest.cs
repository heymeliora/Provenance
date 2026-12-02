using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.AccessControl;
using Microsoft.Win32.SafeHandles;
using Provenance.Common.Security;
using Provenance.Launcher;
using Serilog;

namespace Provenance.WinUI.Services;

internal static class CloseRequest
{
    private static WaitHandle? _event;

    internal static void Listen(Action onRequest)
    {
        try
        {
            var name = CloseRequestName.For(AppContext.BaseDirectory, Environment.ProcessId);
            using var security = NamedObjectSecurity.ForCloseRequest();
            var handle = security.CreateEvent(name, true, out int error);
            if (handle.IsInvalid) throw new Win32Exception(error);
            if (error == AlreadyExists)
            {
                handle.Dispose();
                Log.Warning("{Name} already existed, so the uninstaller can't ask this copy to close", name);
                return;
            }
            _event = new Event(handle);
            ThreadPool.RegisterWaitForSingleObject(_event, (_, _) =>
            {
                Log.Information("The uninstaller asked Provenance to close");
                onRequest();
            }, null, Timeout.Infinite, executeOnlyOnce: true);
        }
        catch (Exception ex) { Log.Warning(ex, "The uninstaller's close request could not be set up"); }
    }

    internal static void AskOthers()
    {
        foreach (var process in Process.GetProcessesByName("Provenance"))
        {
            using (process)
            {
                if (process.Id == Environment.ProcessId) continue;
                try
                {
                    if (!EventWaitHandleAcl.TryOpenExisting(CloseRequestName.For(AppContext.BaseDirectory, process.Id),
                            EventWaitHandleRights.Modify, out var asked)) continue;
                    using (asked) asked.Set();
                    Log.Information("Asked Provenance ({Pid}) to close for the update", process.Id);
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
                {
                    Log.Warning(ex, "Provenance ({Pid}) couldn't be asked to close", process.Id);
                }
            }
        }
    }

    private sealed class Event : WaitHandle
    {
        internal Event(SafeWaitHandle handle) => SafeWaitHandle = handle;
    }

    private const int AlreadyExists = 183;
}
