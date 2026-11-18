using VrSessionMonitor.Config;
using VrSessionMonitor.Logging;

namespace VrSessionMonitor.Modules.Audio;

/// <summary>
/// Opt-in counter to a capture endpoint that re-mutes itself. The Frame's Steam Streaming Microphone
/// comes up muted and spuriously re-mutes, so while that profile is active (and its
/// <see cref="HeadsetPartNames.KeepHeadsetMicUnmuted"/> part is on) this re-asserts that one
/// device's endpoint mute to off on a short periodic tick.
///
/// Deliberately narrow (Anti-goals): it only ever unmutes the single configured
/// <see cref="HeadsetProfile.VrRecordingDeviceId"/>, only while in-headset, only when actually
/// muted (no redundant write), and it NEVER re-mutes — on the way out it leaves the device as-is,
/// because re-muting could silence a user who wants to talk. The documented trade-off: that one
/// device won't stay user-muted while active; mute in-app, or turn the part off.
/// </summary>
public sealed class MicUnmuteKeeper : IDisposable
{
    public const int TickIntervalSeconds = 5;

    private readonly MonitorConfig _config;
    private readonly IAudioDeviceController _controller;
    private readonly Func<HeadsetProfile?> _activeProfile;

    private readonly object _lock = new();
    private ListeningContext _context = ListeningContext.Away;
    private System.Threading.Timer? _timer;

    public MicUnmuteKeeper(MonitorConfig config, IAudioDeviceController controller, Func<HeadsetProfile?> activeProfile)
    {
        _config = config;
        _controller = controller;
        _activeProfile = activeProfile;
    }

    /// <summary>Starts the periodic unmute on <see cref="ListeningContext.InHeadset"/>, stops it
    /// otherwise. Subscribe to <see cref="SessionAudioService.ContextApplied"/>.</summary>
    public void OnContextChanged(ListeningContext context)
    {
        lock (_lock)
        {
            _context = context;
            if (context == ListeningContext.InHeadset)
            {
                var interval = TickIntervalSeconds * 1000;
                _timer ??= new System.Threading.Timer(_ => Tick(), null, interval, interval);
            }
            else
            {
                _timer?.Dispose();
                _timer = null;
            }
        }
    }

    /// <summary>One unmute pass. Public so tests drive it without the timer. Never throws.</summary>
    public void Tick()
    {
        try
        {
            if (!_config.Audio.Enabled) return;
            lock (_lock) { if (_context != ListeningContext.InHeadset) return; }

            var p = _activeProfile();
            if (p is null || !p.Part(HeadsetPartNames.KeepHeadsetMicUnmuted)) return;

            var id = p.VrRecordingDeviceId;
            if (string.IsNullOrWhiteSpace(id)) return;

            // Only when actually muted: no redundant write, and never an un-asked-for mute.
            if (_controller.GetMute(id) == true && _controller.SetMute(id, false))
                Log.Info("Audio", $"Re-unmuted the headset mic ({id}) that re-muted itself.");
        }
        catch (Exception ex)
        {
            Log.Debug("Audio", $"Mic-unmute tick threw: {ex.Message}");
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _timer?.Dispose();
            _timer = null;
        }
    }
}
