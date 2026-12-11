using VrSessionMonitor.Config;
using VrSessionMonitor.Logging;

namespace VrSessionMonitor.Modules.Frame;

/// <summary>The crash-isolated mover child, as the supervisor drives it. Start/Stop are idempotent at
/// the supervisor level (it checks <see cref="IsRunning"/> first). The real implementation spawns and
/// kills <c>VrSessionMonitor.exe --playspace-mover</c>; tests use a fake.</summary>
public interface IMoverProcess
{
    bool IsRunning { get; }
    void Start();
    void Stop();
}

/// <summary>
/// Decides whether the interactive playspace-mover child should be running, and starts/stops it.
///
/// It runs only while SteamVR is up AND the active headset profile carries the
/// <see cref="HeadsetPartNames.FramePlayspaceMover"/> part — so it is inert on the Quest, inert when
/// the part is off, and gone the moment the VR session ends. The OpenVR work itself is a separate
/// process (<see cref="FramePlayspaceMover"/>), for the same crash-isolation reason as the floor
/// measure: an OpenVR native access violation must not take the tray down. This class owns only the
/// start/stop decision and is fully unit-testable through <see cref="IMoverProcess"/>.
///
/// Wire <see cref="OnSteamVrRunningChanged"/> to <see cref="SteamVrMonitor.FullyRunningChanged"/>.
/// </summary>
public sealed class FramePlayspaceMoverSupervisor : System.IDisposable
{
    private readonly System.Func<HeadsetProfile?> _activeProfile;
    private readonly IMoverProcess _mover;
    private readonly object _lock = new();
    // Set by Dispose: SteamVR events may still arrive while the tray shuts down, and a child started
    // then would never be killed (and would fight the next tray's mover).
    private bool _disposed;
    private bool _steamVrRunning;

    public FramePlayspaceMoverSupervisor(System.Func<HeadsetProfile?> activeProfile, IMoverProcess mover)
    {
        _activeProfile = activeProfile;
        _mover = mover;
    }

    /// <summary>SteamVR started/stopped fully. Starts the child when the active profile wants it,
    /// stops it otherwise. Never throws — a supervisor fault must not break session handling.</summary>
    public void OnSteamVrRunningChanged(bool running)
    {
        lock (_lock) _steamVrRunning = running;
        Reevaluate();
    }

    /// <summary>Re-runs the decision with the last known SteamVR state. Call when the active headset
    /// profile may have changed: when this app starts mid-session, SteamVR is seen running before
    /// the headset has been identified, and without this the mover would never start.</summary>
    public void Reevaluate()
    {
        lock (_lock)
        {
            if (_disposed) return;
            var running = _steamVrRunning;
            try
            {
                var want = running && _activeProfile()?.Part(HeadsetPartNames.FramePlayspaceMover) == true;
                if (want && !_mover.IsRunning)
                {
                    _mover.Start();
                    Log.Info("FrameMover", "Started the interactive playspace mover for this session.");
                }
                else if (!want && _mover.IsRunning)
                {
                    _mover.Stop();
                    Log.Info("FrameMover", "Stopped the interactive playspace mover.");
                }
            }
            catch (System.Exception ex)
            {
                Log.Debug("FrameMover", $"Supervisor tick threw: {ex.Message}");
            }
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
            try { if (_mover.IsRunning) _mover.Stop(); }
            catch (System.Exception ex) { Log.Debug("FrameMover", $"Dispose stop threw: {ex.Message}"); }
        }
    }
}
