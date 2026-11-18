using System;
using System.Collections.Generic;
using System.Linq;
using VrSessionMonitor.Config;
using VrSessionMonitor.Modules.Audio;
using Xunit;

namespace VrSessionMonitor.Tests;

/// <summary>
/// The recording (microphone) switch is the symmetric twin of the playback switch: the headset's
/// mic becomes the default while in-headset, the away mic is restored on headset-off and shutdown.
/// </summary>
public class SessionAudioRecordingTests
{
    private static readonly AudioDevice Vd = new("{vd}", "Speakers (Virtual Desktop Audio)");
    private static readonly AudioDevice VrMic = new("{vrmic}", "Microphone (Virtual Desktop Audio)");
    private static readonly AudioDevice AwayMic = new("{awaymic}", "Microphone (Desk)");

    private sealed class FakeAvController : IAudioDeviceController
    {
        public List<AudioDevice> Render = new() { Vd };
        public List<AudioDevice> Capture = new() { VrMic, AwayMic };
        public AudioDevice? DefaultPlayback = Vd;
        public AudioDevice? DefaultRecording = AwayMic;
        public readonly Dictionary<string, float> Volume = new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, bool> Muted = new(StringComparer.OrdinalIgnoreCase);
        public readonly List<string> MuteWrites = new();

        public IReadOnlyList<AudioDevice> GetPlaybackDevices() => Render;
        public AudioDevice? GetDefaultPlaybackDevice() => DefaultPlayback;
        public bool SetDefaultPlaybackDevice(string deviceId)
        {
            DefaultPlayback = Render.FirstOrDefault(d => d.Id == deviceId);
            return DefaultPlayback is not null;
        }

        public IReadOnlyList<AudioDevice> GetRecordingDevices() => Capture;
        public AudioDevice? GetDefaultRecordingDevice() => DefaultRecording;
        public bool SetDefaultRecordingDevice(string deviceId)
        {
            DefaultRecording = Capture.FirstOrDefault(d => d.Id == deviceId);
            return DefaultRecording is not null;
        }

        public float GetVolumeScalar(string deviceId) => Volume.TryGetValue(deviceId, out var v) ? v : 0.5f;
        public bool SetVolumeScalar(string deviceId, float scalar) { Volume[deviceId] = scalar; return true; }
        public bool? GetMute(string deviceId) => Muted.TryGetValue(deviceId, out var m) ? m : false;
        public bool SetMute(string deviceId, bool mute) { Muted[deviceId] = mute; MuteWrites.Add($"{deviceId}={mute}"); return true; }
    }

    private static MonitorConfig ConfigWithAwayMic()
    {
        var c = new MonitorConfig();
        c.Audio.Enabled = true;
        c.Audio.SwitchDelaySeconds = 0;
        c.Audio.AwayRecordingDeviceId = AwayMic.Id;
        return c;
    }

    [Fact]
    public void Entering_the_headset_sets_the_profiles_recording_device_as_the_default_mic()
    {
        var fake = new FakeAvController();
        var svc = new SessionAudioService(ConfigWithAwayMic(), fake,
            activeProfile: () => new HeadsetProfile { VrPlaybackDeviceId = Vd.Id, VrRecordingDeviceId = VrMic.Id });
        svc.ApplyContext(ListeningContext.InHeadset);
        Assert.Equal(VrMic.Id, fake.DefaultRecording!.Id);
    }

    [Fact]
    public void Leaving_the_headset_restores_the_away_mic_as_default()
    {
        var fake = new FakeAvController();
        var svc = new SessionAudioService(ConfigWithAwayMic(), fake,
            activeProfile: () => new HeadsetProfile { VrRecordingDeviceId = VrMic.Id });
        svc.ApplyContext(ListeningContext.InHeadset);
        svc.ApplyContext(ListeningContext.Away);
        Assert.Equal(AwayMic.Id, fake.DefaultRecording!.Id);
    }

    [Fact]
    public void A_session_ending_restores_the_away_mic()
    {
        var fake = new FakeAvController();
        var svc = new SessionAudioService(ConfigWithAwayMic(), fake,
            activeProfile: () => new HeadsetProfile { VrRecordingDeviceId = VrMic.Id });
        svc.ApplyContext(ListeningContext.InHeadset);
        svc.OnSessionEnded();
        Assert.Equal(AwayMic.Id, fake.DefaultRecording!.Id);
    }

    [Fact]
    public void With_no_active_profile_the_mic_is_not_switched_to_a_vr_mic()
    {
        var fake = new FakeAvController();
        var svc = new SessionAudioService(ConfigWithAwayMic(), fake, activeProfile: () => null);
        svc.ApplyContext(ListeningContext.InHeadset);
        Assert.NotEqual(VrMic.Id, fake.DefaultRecording?.Id); // nothing per-headset to switch to
    }

    [Fact]
    public void ContextApplied_fires_with_the_applied_context()
    {
        var fake = new FakeAvController();
        var svc = new SessionAudioService(ConfigWithAwayMic(), fake, activeProfile: () => null);
        ListeningContext? seen = null;
        svc.ContextApplied += c => seen = c;
        svc.ApplyContext(ListeningContext.InHeadset);
        Assert.Equal(ListeningContext.InHeadset, seen);
    }

    // Review Focus #1: the mic switch must cover the Communications role (eCommunications = 2),
    // which comms apps (Discord, VRChat) read — while playback must NOT (unchanged: two roles).
    // The real SetDefault* iterate this list, so dropping Communications from capture fails here.
    [Fact]
    public void Capture_default_sets_console_multimedia_and_communications_but_playback_only_two()
    {
        Assert.Equal(new[] { 0, 1, 2 }, AudioDeviceController.DefaultRolesFor(capture: true).ToArray());
        Assert.Equal(new[] { 0, 1 }, AudioDeviceController.DefaultRolesFor(capture: false).ToArray());
    }
}
