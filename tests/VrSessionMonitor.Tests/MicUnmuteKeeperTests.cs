using System;
using System.Collections.Generic;
using VrSessionMonitor.Config;
using VrSessionMonitor.Modules.Audio;
using Xunit;

namespace VrSessionMonitor.Tests;

/// <summary>
/// The keeper counters a driver that spuriously re-mutes a configured capture endpoint (the Frame's
/// Steam Streaming Microphone). It only ever unmutes the one configured device, only while its
/// profile is active with the part on, and never re-mutes — mirroring the Anti-goals.
/// </summary>
public class MicUnmuteKeeperTests
{
    private sealed class FakeMuteController : IAudioDeviceController
    {
        public readonly Dictionary<string, bool> Muted = new(StringComparer.OrdinalIgnoreCase);
        public readonly List<string> MuteWrites = new();

        public IReadOnlyList<AudioDevice> GetPlaybackDevices() => Array.Empty<AudioDevice>();
        public AudioDevice? GetDefaultPlaybackDevice() => null;
        public bool SetDefaultPlaybackDevice(string deviceId) => false;
        public IReadOnlyList<AudioDevice> GetRecordingDevices() => Array.Empty<AudioDevice>();
        public AudioDevice? GetDefaultRecordingDevice() => null;
        public bool SetDefaultRecordingDevice(string deviceId) => false;
        public float GetVolumeScalar(string deviceId) => -1;
        public bool SetVolumeScalar(string deviceId, float scalar) => false;
        public bool? GetMute(string deviceId) => Muted.TryGetValue(deviceId, out var m) ? m : null;
        public bool SetMute(string deviceId, bool mute) { Muted[deviceId] = mute; MuteWrites.Add($"{deviceId}={mute}"); return true; }
    }

    private static HeadsetProfile FrameProfile(bool keep = true) => new()
    {
        Id = "frame",
        VrRecordingDeviceId = "{framemic}",
        Parts = new(StringComparer.OrdinalIgnoreCase) { [HeadsetPartNames.KeepHeadsetMicUnmuted] = keep },
    };

    private static MonitorConfig EnabledConfig()
    {
        var c = new MonitorConfig();
        c.Audio.Enabled = true;
        return c;
    }

    [Fact]
    public void A_tick_in_headset_unmutes_the_configured_mic()
    {
        var fake = new FakeMuteController(); fake.Muted["{framemic}"] = true;
        var k = new MicUnmuteKeeper(EnabledConfig(), fake, () => FrameProfile());
        k.OnContextChanged(ListeningContext.InHeadset);
        k.Tick();
        Assert.False(fake.Muted["{framemic}"]);
    }

    [Fact]
    public void It_does_nothing_when_the_part_is_off()
    {
        var fake = new FakeMuteController(); fake.Muted["{framemic}"] = true;
        var k = new MicUnmuteKeeper(EnabledConfig(), fake, () => FrameProfile(keep: false));
        k.OnContextChanged(ListeningContext.InHeadset);
        k.Tick();
        Assert.True(fake.Muted["{framemic}"]);
    }

    [Fact]
    public void It_does_nothing_when_away()
    {
        var fake = new FakeMuteController(); fake.Muted["{framemic}"] = true;
        var k = new MicUnmuteKeeper(EnabledConfig(), fake, () => FrameProfile());
        k.OnContextChanged(ListeningContext.Away);
        k.Tick();
        Assert.True(fake.Muted["{framemic}"]);
    }

    [Fact]
    public void It_only_touches_the_configured_device_and_never_re_mutes()
    {
        var fake = new FakeMuteController();
        fake.Muted["{other}"] = false;          // a different device the user left unmuted
        fake.Muted["{framemic}"] = false;       // already unmuted
        var k = new MicUnmuteKeeper(EnabledConfig(), fake, () => FrameProfile());
        k.OnContextChanged(ListeningContext.InHeadset);
        k.Tick();
        Assert.DoesNotContain(fake.MuteWrites, w => w.Contains("=True")); // never mutes anything
        Assert.DoesNotContain(fake.MuteWrites, w => w.StartsWith("{other}")); // never touches another device
    }

    [Fact]
    public void An_empty_recording_id_is_a_no_op()
    {
        var fake = new FakeMuteController();
        var p = FrameProfile(); p.VrRecordingDeviceId = "";
        var k = new MicUnmuteKeeper(EnabledConfig(), fake, () => p);
        k.OnContextChanged(ListeningContext.InHeadset);
        k.Tick();
        Assert.Empty(fake.MuteWrites);
    }
}
