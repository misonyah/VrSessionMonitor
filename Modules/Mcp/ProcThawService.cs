using VrSessionMonitor.Modules.Suspend;

namespace VrSessionMonitor.Modules.Mcp;

/// <summary>
/// The proc-thaw MCP server's core logic, independent of the MCP transport so it is unit-testable.
/// Composes the thread-suspend reader (<see cref="IProcessInventory"/>) with VrSessionMonitor's own
/// <see cref="IProcessSuspender"/> — so resume/suspend here are the exact inverse of what the app's
/// session-suspend does to freeze things (per-thread Suspend/ResumeThread, walking the nested
/// suspend count to zero).
///
/// Safety rule: every mutating operation takes an int PID and validates the process exists, failing
/// soft with a clear message otherwise. Name resolution (<see cref="FindByName"/>) only lists
/// candidates and never acts, so there is no path to blanket-suspend an image name.
/// </summary>
public sealed class ProcThawService
{
    private readonly IProcessInventory _inventory;
    private readonly IProcessSuspender _suspender;

    public ProcThawService(IProcessInventory inventory, IProcessSuspender suspender)
    {
        _inventory = inventory;
        _suspender = suspender;
    }

    /// <summary>Running processes with at least one suspended thread, most-suspended first, so a
    /// fully frozen app (every thread suspended) sorts above a partially suspended one.</summary>
    public IReadOnlyList<SuspendedProcessInfo> ListSuspended() =>
        _inventory.Snapshot()
            .Where(p => p.SuspendedThreads > 0 && p.TotalThreads > 0)
            .OrderByDescending(p => (double)p.SuspendedThreads / p.TotalThreads)
            .ThenByDescending(p => p.SuspendedThreads)
            .ThenBy(p => p.Pid)
            .ToList();

    /// <summary>Resume a process by PID (the frozen-Unity recovery case).</summary>
    public ThawActionResult Resume(int pid) => Act(pid, resume: true);

    /// <summary>Suspend a process by PID.</summary>
    public ThawActionResult Suspend(int pid) => Act(pid, resume: false);

    private ThawActionResult Act(int pid, bool resume)
    {
        var verb = resume ? "resume" : "suspend";

        if (!_suspender.IsRunning(pid))
            return new ThawActionResult(pid, "", Success: false, 0, 0, Responding: false,
                $"No running process with PID {pid} — nothing to {verb}.");

        var before = _inventory.Get(pid);
        var ok = resume ? _suspender.Resume(pid) : _suspender.Suspend(pid);
        var after = _inventory.Get(pid);
        var name = after?.Name ?? before?.Name ?? "";

        var message = ok
            ? $"Requested {verb} of PID {pid} ({name})."
            : $"Could not {verb} any thread of PID {pid} ({name}) — it may be protected or already exiting.";

        return new ThawActionResult(
            pid, name, ok,
            after?.SuspendedThreads ?? before?.SuspendedThreads ?? 0,
            after?.TotalThreads ?? before?.TotalThreads ?? 0,
            after?.Responding ?? false,
            message);
    }

    /// <summary>Resolve an image name to candidate PIDs with their suspend state, so a caller can
    /// pick the right PID and then act by PID. Performs no suspend/resume.</summary>
    public IReadOnlyList<ProcessCandidate> FindByName(string name)
    {
        var pids = _suspender.GetProcessIds(name);
        var list = new List<ProcessCandidate>(pids.Count);
        foreach (var pid in pids)
        {
            if (_inventory.Get(pid) is { } i)
                list.Add(new ProcessCandidate(i.Pid, i.Name, i.FullySuspended, i.Responding, i.WindowTitle));
            else
                list.Add(new ProcessCandidate(pid, name, _suspender.IsSuspended(pid), Responding: false,
                    _suspender.GetMainWindowTitle(pid)));
        }
        return list;
    }
}
