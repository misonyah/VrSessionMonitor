using System.Linq;
using VrSessionMonitor.Config;
using Xunit;

namespace VrSessionMonitor.Tests;

public class AudioConfigMigrationTests
{
    private static MonitorConfig Seeded()
    {
        var c = new MonitorConfig();
        HeadsetProfiles.SeedDefaults(c); // quest2 (VirtualDesktop) + frame (SteamLink)
        return c;
    }

    [Fact]
    public void Legacy_vr_device_moves_onto_the_quest_profile_and_clears_the_global()
    {
        var c = Seeded();
        c.Audio.VrDeviceId = "{vd}";
        AudioConfigMigration.Apply(c);
        Assert.Equal("{vd}", HeadsetProfiles.Find(c, HeadsetProfiles.QuestId)!.VrPlaybackDeviceId);
        Assert.Equal("", c.Audio.VrDeviceId);
    }

    [Fact]
    public void Legacy_away_device_moves_to_away_playback()
    {
        var c = Seeded();
        c.Audio.AwayDeviceId = "{senn}";
        AudioConfigMigration.Apply(c);
        Assert.Equal("{senn}", c.Audio.AwayPlaybackDeviceId);
    }

    [Fact]
    public void Migration_is_idempotent_and_never_clobbers_a_set_per_headset_value()
    {
        var c = Seeded();
        HeadsetProfiles.Find(c, HeadsetProfiles.QuestId)!.VrPlaybackDeviceId = "{already}";
        c.Audio.VrDeviceId = "{vd}";
        AudioConfigMigration.Apply(c);
        AudioConfigMigration.Apply(c);
        Assert.Equal("{already}", HeadsetProfiles.Find(c, HeadsetProfiles.QuestId)!.VrPlaybackDeviceId);
        Assert.Equal("", c.Audio.VrDeviceId);
    }

    [Fact]
    public void With_quest_deleted_the_value_falls_back_to_the_first_virtualdesktop_profile()
    {
        var c = Seeded();
        c.Headsets.RemoveAll(h => h.Id == HeadsetProfiles.QuestId); // stays in SeededHeadsetIds, absent from Headsets
        c.Headsets.Add(new HeadsetProfile { Id = "q3", SessionKindName = nameof(HeadsetSessionKind.VirtualDesktop) });
        c.Audio.VrDeviceId = "{vd}";
        AudioConfigMigration.Apply(c);
        Assert.Equal("{vd}", c.Headsets.Single(h => h.Id == "q3").VrPlaybackDeviceId);
        Assert.Equal("", c.Audio.VrDeviceId);
    }

    [Fact]
    public void With_no_virtualdesktop_profile_the_legacy_value_is_left_in_place()
    {
        var c = new MonitorConfig();
        c.Headsets.Add(new HeadsetProfile { Id = "frame", SessionKindName = nameof(HeadsetSessionKind.SteamLink) });
        c.Audio.VrDeviceId = "{vd}";
        AudioConfigMigration.Apply(c);
        Assert.Equal("{vd}", c.Audio.VrDeviceId); // never silently dropped
    }
}
