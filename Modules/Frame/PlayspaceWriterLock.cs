namespace VrSessionMonitor.Modules.Frame;

/// <summary>
/// A machine-wide "I am the one writing the playspace" lock.
///
/// Every playspace mover reads the live standing pose, adds the hand delta and commits. Two of them
/// running at once both react to the same grab, each commits a pose computed from its own idea of
/// where the drag started, and the playspace jumps back and forth between them (seen live: two locks
/// half a metre apart in the same second). Any tool that drags the playspace should take this lock
/// under <see cref="DefaultName"/> and stand down while it is held elsewhere.
///
/// A named mutex is owned by the THREAD that acquired it: acquire and release on the same thread.
/// A holder that dies without releasing leaves the mutex abandoned, which the next caller receives as
/// ownership — a crashed mover never blocks its successor.
/// </summary>
public sealed class PlayspaceWriterLock : IDisposable
{
    /// <summary>The shared name. Other tools that move the playspace use this exact string.</summary>
    public const string DefaultName = @"Global\VrPlayspaceWriter";

    private readonly Mutex _mutex;
    private bool _held;

    public PlayspaceWriterLock(string name = DefaultName) => _mutex = new Mutex(false, name);

    public bool IsHeld => _held;

    /// <summary>True when this caller now owns the lock (including taking over an abandoned one).</summary>
    public bool TryAcquire(TimeSpan timeout)
    {
        if (_held) return true;
        try { _held = _mutex.WaitOne(timeout); }
        catch (AbandonedMutexException) { _held = true; }
        return _held;
    }

    public void Release()
    {
        if (!_held) return;
        _held = false;
        try { _mutex.ReleaseMutex(); } catch (ApplicationException) { /* not owned by this thread */ }
    }

    public void Dispose()
    {
        Release();
        _mutex.Dispose();
    }
}
