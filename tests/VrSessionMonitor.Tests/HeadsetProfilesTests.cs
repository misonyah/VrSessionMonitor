using System.IO;
using System.Linq;
using VrSessionMonitor.Config;
using Xunit;

namespace VrSessionMonitor.Tests;

public class HeadsetProfilesTests
{
    [Fact]
    public void Empty_list_synthesizes_quest_profile_from_legacy_network_fields()
    {
        var c = new MonitorConfig();
        c.Network.HeadsetIp = "10.0.0.5";
        c.Network.HeadsetIpSecondary = "192.168.137.20";
        var eff = HeadsetProfiles.Effective(c);
        var q = Assert.Single(eff);
        Assert.Equal(HeadsetProfiles.QuestId, q.Id);
        Assert.Equal(new[] { "10.0.0.5", "192.168.137.20" }, q.DetectHosts);
        Assert.Equal(HeadsetSessionKind.VirtualDesktop, q.SessionKind);
        Assert.True(q.Part(HeadsetPartNames.Adb));
    }

    [Fact]
    public void Seeded_frame_has_floor_part_and_quest_does_not()
    {
        var c = new MonitorConfig();
        HeadsetProfiles.SeedDefaults(c, _ => true);
        Assert.True(HeadsetProfiles.Find(c, HeadsetProfiles.FrameId)!.Part(HeadsetPartNames.FrameFloor));
        Assert.False(HeadsetProfiles.Find(c, HeadsetProfiles.QuestId)!.Part(HeadsetPartNames.FrameFloor));
    }

    [Fact]
    public void SeedDefaults_adds_quest_and_frame_once()
    {
        var c = new MonitorConfig();
        c.Network.HeadsetIp = "10.0.0.5";
        HeadsetProfiles.SeedDefaults(c, _ => true);
        Assert.Equal(new[] { "quest2", "frame" }, c.Headsets.Select(h => h.Id));
        var frame = c.Headsets[1];
        Assert.Equal(HeadsetSessionKind.SteamLink, frame.SessionKind);
        Assert.Equal(new[] { "frame" }, frame.DetectHosts);
        Assert.Equal("", frame.HotspotKeeperTask);   // public repo: no personal defaults

        // User deletes the Frame profile -> must not come back
        c.Headsets.RemoveAt(1);
        HeadsetProfiles.SeedDefaults(c, _ => true);
        Assert.Equal(new[] { "quest2" }, c.Headsets.Select(h => h.Id));
    }

    [Fact]
    public void FrameDefault_seeds_babble_both_tracking_command()
    {
        var c = new MonitorConfig();
        HeadsetProfiles.SeedDefaults(c, _ => true);
        var frame = HeadsetProfiles.Find(c, "frame")!;
        var cmd = Assert.Single(frame.HeadsetCommands);
        Assert.True(cmd.Enabled);
        Assert.Contains("\"mouthTracking\"]=True", cmd.Command);  // enables the Babble mouth toggle (VFT)
        Assert.Contains("default.vrsettings", cmd.Command);  // in the clobber-proof driver default
        Assert.Empty(HeadsetProfiles.Find(c, "quest2")!.HeadsetCommands);  // Quest stays command-free
    }

    [Fact]
    public void SyncQuestFromNetwork_follows_edited_legacy_ip_fields()
    {
        var c = new MonitorConfig();
        c.Network.HeadsetIp = "10.0.0.5";
        HeadsetProfiles.SeedDefaults(c, _ => true);
        c.Network.HeadsetIp = "10.0.0.9";           // Settings tab / auto-detect writes the old field
        c.Network.HeadsetIpSecondary = "192.168.137.20";
        HeadsetProfiles.SyncQuestFromNetwork(c);
        Assert.Equal(new[] { "10.0.0.9", "192.168.137.20" }, HeadsetProfiles.Find(c, "quest2")!.DetectHosts);
        Assert.Equal(new[] { "frame" }, HeadsetProfiles.Find(c, "frame")!.DetectHosts);
    }

    [Fact]
    public void Profile_with_no_hosts_is_not_detectable()
    {
        var c = new MonitorConfig();
        c.Headsets.Add(new HeadsetProfile { Id = "x", DetectHosts = new() { " ", "" } });
        Assert.Empty(HeadsetProfiles.Effective(c).Where(HeadsetProfiles.IsDetectable));
    }

    [Fact]
    public void Find_is_case_insensitive_and_null_safe()
    {
        var c = new MonitorConfig();
        HeadsetProfiles.SeedDefaults(c, _ => true);
        Assert.Equal("frame", HeadsetProfiles.Find(c, "FRAME")!.Id);
        Assert.Null(HeadsetProfiles.Find(c, null));
        Assert.Null(HeadsetProfiles.Find(c, "nope"));
    }

    [Fact]
    public void Round_trips_through_save_and_load()
    {
        var path = Path.Combine(Path.GetTempPath(), $"vsm-hp-{System.Guid.NewGuid():N}.json");
        try
        {
            var c = MonitorConfig.CreateDefault();
            HeadsetProfiles.SeedDefaults(c, _ => true);   // the Frame profile too, whatever modules this build has
            c.PinnedHeadset = "frame";
            c.Headsets[1].HeadsetCommands.Clear();   // drop the seeded Babble eye-only command for this round-trip check
            c.Headsets[1].HeadsetCommands.Add(new HeadsetCommand { Name = "t", Command = "true" });
            c.Save(path);
            var l = MonitorConfig.LoadOrCreateDefault(path);
            Assert.Equal("frame", l.PinnedHeadset);
            Assert.Equal(2, l.Headsets.Count);
            Assert.Equal(HeadsetSessionKind.SteamLink, l.Headsets[1].SessionKind);
            Assert.True(l.Headsets[1].Part(HeadsetPartNames.HotspotKeeper));
            Assert.Equal("true", Assert.Single(l.Headsets[1].HeadsetCommands).Command);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Concurrent_saves_from_several_threads_do_not_throw()
    {
        // LastActiveHeadset is saved from HeadsetMonitor's thread while UI handlers save too.
        var path = Path.Combine(Path.GetTempPath(), $"vsm-hp-{System.Guid.NewGuid():N}.json");
        try
        {
            var c = MonitorConfig.CreateDefault();
            HeadsetProfiles.SeedDefaults(c, _ => true);   // the Frame profile too, whatever modules this build has
            c.Save(path);
            System.Threading.Tasks.Parallel.For(0, 64, new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = 8 }, _ => c.Save(path));
            Assert.Equal(2, MonitorConfig.LoadOrCreateDefault(path).Headsets.Count);
        }
        finally { File.Delete(path); File.Delete(path + ".tmp"); }
    }

    [Fact]
    public void Unknown_session_kind_binds_to_default()
    {
        var path = Path.Combine(Path.GetTempPath(), $"vsm-hp-{System.Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(path, "{\"Headsets\":[{\"Id\":\"q\",\"DetectHosts\":[\"1.2.3.4\"],\"SessionKind\":\"Bogus\"}],\"SeededHeadsetIds\":[\"quest2\",\"frame\"]}");
            var l = MonitorConfig.LoadOrCreateDefault(path);
            Assert.Equal(HeadsetSessionKind.VirtualDesktop, Assert.Single(l.Headsets).SessionKind);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void HeadsetProfile_OpenXrRuntime_defaults_to_empty_and_round_trips()
    {
        Assert.Equal("", new HeadsetProfile().OpenXrRuntime);
        var p = new HeadsetProfile { OpenXrRuntime = @"C:\RT\vdxr.json" };
        Assert.Equal(@"C:\RT\vdxr.json", p.OpenXrRuntime);
    }

    [Fact]
    public void MonitorConfig_SeededOpenXrRuntimeIds_defaults_empty()
    {
        Assert.Empty(new MonitorConfig().SeededOpenXrRuntimeIds);
    }

    [Fact]
    public void HeadsetProfile_audio_device_ids_default_to_empty_and_round_trip()
    {
        Assert.Equal("", new HeadsetProfile().VrPlaybackDeviceId);
        Assert.Equal("", new HeadsetProfile().VrRecordingDeviceId);
        var p = new HeadsetProfile { VrPlaybackDeviceId = "{spk}", VrRecordingDeviceId = "{mic}" };
        Assert.Equal("{spk}", p.VrPlaybackDeviceId);
        Assert.Equal("{mic}", p.VrRecordingDeviceId);
    }

    [Fact]
    public void Seeded_frame_keeps_mic_unmuted_and_quest_does_not()
    {
        var c = new MonitorConfig();
        HeadsetProfiles.SeedDefaults(c, _ => true);
        Assert.True(HeadsetProfiles.Find(c, HeadsetProfiles.FrameId)!.Part(HeadsetPartNames.KeepHeadsetMicUnmuted));
        Assert.False(HeadsetProfiles.Find(c, HeadsetProfiles.QuestId)!.Part(HeadsetPartNames.KeepHeadsetMicUnmuted));
    }

    [Fact]
    public void Loading_a_config_with_the_old_AwayDeviceId_key_migrates_it_to_AwayPlaybackDeviceId()
    {
        var path = Path.Combine(Path.GetTempPath(), "vsm-audiomig-" + Path.GetRandomFileName() + ".json");
        File.WriteAllText(path, "{\"Audio\":{\"Enabled\":true,\"AwayDeviceId\":\"{senn}\",\"VrDeviceId\":\"{vd}\"}}");
        try
        {
            var c = MonitorConfig.LoadOrCreateDefault(path);
            Assert.Equal("{senn}", c.Audio.AwayPlaybackDeviceId);
            Assert.Equal("{vd}", HeadsetProfiles.Find(c, HeadsetProfiles.QuestId)!.VrPlaybackDeviceId);
        }
        finally { File.Delete(path); }
    }
}
