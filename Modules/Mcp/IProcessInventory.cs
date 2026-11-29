using System.Diagnostics;
using VrSessionMonitor.Logging;

namespace VrSessionMonitor.Modules.Mcp;

/// <summary>Reads thread-suspend state for running processes. An interface so the proc-thaw
/// service can be tested without inspecting real processes.</summary>
public interface IProcessInventory
{
    /// <summary>Every running process, with its thread-suspend counts, responsiveness, name and
    /// main-window title.</summary>
    IReadOnlyList<SuspendedProcessInfo> Snapshot();

    /// <summary>One process by PID, or null if it is gone or cannot be read.</summary>
    SuspendedProcessInfo? Get(int pid);
}

/// <summary>Live implementation over <see cref="Process"/>. Thread-suspend state is read from each
/// thread's <see cref="ProcessThread.WaitReason"/> (an integer enum, not localized text), so this
/// is locale-independent. Window titles use the stored caption via <see cref="Process.MainWindowTitle"/>,
/// which does not message the target and so does not block on a frozen process.</summary>
public sealed class ProcessInventory : IProcessInventory
{
    public IReadOnlyList<SuspendedProcessInfo> Snapshot()
    {
        var list = new List<SuspendedProcessInfo>();
        Process[] procs;
        try { procs = Process.GetProcesses(); }
        catch (Exception ex) { Log.Debug("ProcThaw", $"Enumerating processes failed: {ex.Message}"); return list; }

        foreach (var p in procs)
        {
            try
            {
                var info = Read(p);
                if (info is { } i) list.Add(i);
            }
            finally { p.Dispose(); }
        }
        return list;
    }

    public SuspendedProcessInfo? Get(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return Read(p);
        }
        catch (Exception ex)
        {
            Log.Debug("ProcThaw", $"Reading PID {pid} failed: {ex.Message}");
            return null;
        }
    }

    private static SuspendedProcessInfo? Read(Process p)
    {
        try
        {
            var threads = p.Threads;
            var total = threads.Count;
            var suspended = 0;
            foreach (ProcessThread t in threads)
            {
                // ThreadState.Wait with WaitReason.Suspended is exactly a thread that was suspended
                // via SuspendThread — the state VrSessionMonitor leaves frozen apps in.
                if (t.ThreadState == System.Diagnostics.ThreadState.Wait && t.WaitReason == ThreadWaitReason.Suspended)
                    suspended++;
            }

            // Responding touches the UI message queue and would block on a frozen GUI app; guard it.
            bool responding;
            try { responding = p.Responding; }
            catch { responding = false; }

            string title;
            try { title = p.MainWindowTitle ?? ""; }
            catch { title = ""; }

            return new SuspendedProcessInfo(p.Id, p.ProcessName, suspended, total, responding, title);
        }
        catch (Exception ex)
        {
            // Protected/system processes (PID 0, 4, csrss, …) deny thread enumeration — skip them.
            Log.Debug("ProcThaw", $"Reading process {p.Id} failed: {ex.Message}");
            return null;
        }
    }
}
