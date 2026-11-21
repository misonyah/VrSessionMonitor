using System.Globalization;
using VrSessionMonitor.Config;
using VrSessionMonitor.Logging;

namespace VrSessionMonitor.Modules.Floor;

/// <summary>Runs one floor measurement in a crash-isolated child process.</summary>
public interface IFloorMeasureRunner
{
    FloorMeasureResult Measure(FloorMeasureMode mode, double storedEyeHeight);
}

/// <summary>Sends a VRChat in-headset chatbox line.</summary>
public interface IChatbox
{
    void Send(string text);
}

/// <summary>
/// Turns the two avatar OSC buttons into floor commits. Edge-triggered: a commit happens only on a
/// false→true transition of a param, so a held toggle or an OSC resend does not re-commit. On a
/// successful probe it stores the learned eye-height; every outcome is reported in the chatbox. The
/// actual OpenVR work is a crash-isolated child (<see cref="IFloorMeasureRunner"/>); this class only
/// decides when to run it and what to persist/say, so it is fully unit-testable.
///
/// Nothing here is automatic — the floor moves only when the user presses a button. This is what
/// removes the old daemon's per-universe auto-re-commit that fought the user and the space dragger.
/// </summary>
public sealed class FrameFloorService
{
    private readonly MonitorConfig _config;
    private readonly System.Func<HeadsetProfile?> _activeProfile;
    private readonly IFloorMeasureRunner _runner;
    private readonly IChatbox _chatbox;
    private readonly System.Action? _save;
    private readonly System.Action<System.Action> _dispatch;

    private readonly Dictionary<string, bool> _last = new(System.StringComparer.OrdinalIgnoreCase);
    private int _inFlight;   // 0 = idle, 1 = a measurement child is running

    /// <param name="dispatch">Runs the measurement work off the caller's thread. Defaults to
    /// <see cref="System.Threading.Tasks.Task.Run(System.Action)"/> — the OSC receive loop must not
    /// block while a child process does OpenVR init + a chaperone commit (seconds, up to a 15 s
    /// timeout). Tests pass a synchronous or deferred dispatcher.</param>
    public FrameFloorService(
        MonitorConfig config,
        System.Func<HeadsetProfile?> activeProfile,
        IFloorMeasureRunner runner,
        IChatbox chatbox,
        System.Action? save = null,
        System.Action<System.Action>? dispatch = null)
    {
        _config = config;
        _activeProfile = activeProfile;
        _runner = runner;
        _chatbox = chatbox;
        _save = save;
        _dispatch = dispatch ?? (a => System.Threading.Tasks.Task.Run(a));
    }

    /// <summary>The config this service reads/writes — exposed for tests.</summary>
    public MonitorConfig Config => _config;

    /// <summary>Attach to <c>VrChatOscListener.ParameterReceived</c>. Never throws — a bad OSC value
    /// must not stop the receive loop.</summary>
    public void OnParameter(string address, object? value)
    {
        try
        {
            var mode = Match(address);
            if (mode is null) return;

            var now = ToBool(value);
            var was = _last.TryGetValue(address, out var v) && v;
            _last[address] = now;

            if (now && !was) DispatchTrigger(mode.Value);   // rising edge only
        }
        catch (System.Exception ex)
        {
            Log.Debug("FrameFloor", $"OSC handler threw: {ex.Message}");
        }
    }

    /// <summary>On-demand commit for the spot the OSC button can't reach: stuck at SteamVR Room Setup
    /// before VRChat loads, so there is no avatar and no OSC. A tray menu action / global hotkey calls
    /// this. Same guarded, single-flight, off-thread path as a button press — the active profile must
    /// still carry the <see cref="HeadsetPartNames.FrameFloor"/> part, and Standing still needs a
    /// learned eye-height (chatbox feedback simply no-ops when VRChat isn't up to receive it).</summary>
    public void CommitNow(FloorMeasureMode mode) => DispatchTrigger(mode);

    /// <summary>Runs the measurement off the OSC thread, with a single-flight guard so a second press
    /// while a child is still measuring is dropped rather than spawning an overlapping commit.</summary>
    private void DispatchTrigger(FloorMeasureMode mode)
    {
        if (System.Threading.Interlocked.CompareExchange(ref _inFlight, 1, 0) != 0) return;

        _dispatch(() =>
        {
            try { Trigger(mode); }
            catch (System.Exception ex) { Log.Debug("FrameFloor", $"Measurement threw: {ex.Message}"); }
            finally { System.Threading.Interlocked.Exchange(ref _inFlight, 0); }
        });
    }

    private FloorMeasureMode? Match(string address)
    {
        if (IsParam(address, _config.FrameFloor.ProbeParam)) return FloorMeasureMode.Probe;
        if (IsParam(address, _config.FrameFloor.StandingParam)) return FloorMeasureMode.Standing;
        return null;
    }

    private static bool IsParam(string address, string bareName) =>
        !string.IsNullOrWhiteSpace(bareName) &&
        string.Equals(address, "/avatar/parameters/" + bareName, System.StringComparison.OrdinalIgnoreCase);

    private static bool ToBool(object? value) => value switch
    {
        bool b => b,
        int i => i != 0,
        long l => l != 0,
        float f => f >= 0.5f,
        double d => d >= 0.5,
        _ => false,
    };

    private void Trigger(FloorMeasureMode mode)
    {
        if (_activeProfile()?.Part(HeadsetPartNames.FrameFloor) != true) return;

        var result = _runner.Measure(mode, _config.FrameFloor.LearnedEyeHeightMeters);

        if (string.Equals(result.Status, "committed", System.StringComparison.OrdinalIgnoreCase))
        {
            if (mode == FloorMeasureMode.Probe && result.EyeHeight is double eye && eye > 0)
            {
                _config.FrameFloor.LearnedEyeHeightMeters = eye;
                _save?.Invoke();
            }

            Chat($"VRSM floor set to {result.FloorY.ToString("0.00", CultureInfo.InvariantCulture)} m");
            Log.Info("FrameFloor", $"{mode} committed floor at {result.FloorY:0.000} m.");
        }
        else if (!string.IsNullOrWhiteSpace(result.Reason))
        {
            Chat(result.Reason!);
            Log.Info("FrameFloor", $"{mode} {result.Status}: {result.Reason}");
        }
    }

    private void Chat(string text)
    {
        if (_config.FrameFloor.ChatboxFeedback) _chatbox.Send(text);
    }
}
