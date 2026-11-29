namespace VrSessionMonitor.Modules.Mcp;

/// <summary>A single process's thread-suspend state, as read locale-independently from each
/// thread's wait reason. <paramref name="SuspendedThreads"/> counts threads sitting in
/// Wait/Suspended; <see cref="FullySuspended"/> is the frozen case VrSessionMonitor's
/// session-suspend produces (every thread suspended), which leaves an app with
/// <paramref name="Responding"/> false and nothing left to resume it.</summary>
public readonly record struct SuspendedProcessInfo(
    int Pid,
    string Name,
    int SuspendedThreads,
    int TotalThreads,
    bool Responding,
    string WindowTitle)
{
    /// <summary>True when the process has threads and every one of them is suspended — i.e. frozen.</summary>
    public bool FullySuspended => TotalThreads > 0 && SuspendedThreads == TotalThreads;
}

/// <summary>The outcome of a resume/suspend request, carrying the process's state read back
/// <em>after</em> the action so an agent can confirm recovery (0 suspended, Responding true)
/// without a second call.</summary>
public sealed record ThawActionResult(
    int Pid,
    string Name,
    bool Success,
    int SuspendedThreads,
    int TotalThreads,
    bool Responding,
    string Message);

/// <summary>A candidate returned by name resolution. Lists state only — resolving a name never
/// suspends or resumes anything; the caller acts by PID.</summary>
public sealed record ProcessCandidate(
    int Pid,
    string Name,
    bool Suspended,
    bool Responding,
    string WindowTitle);
