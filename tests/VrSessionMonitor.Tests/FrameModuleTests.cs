using System.Linq;
using VrSessionMonitor.Config;
using VrSessionMonitor.Modules.Frame;
using VrSessionMonitor.Modules.ModuleSystem;
using VrSessionMonitor.Tests.Fakes;
using VrSessionMonitor.Tray;
using Xunit;

namespace VrSessionMonitor.Tests;

/// <summary>
/// What the Steam Frame module contributes once attached: its session kind, its two child-process
/// modes, the floor OSC buttons (only when a profile wants the floor fix), the Frame-link status row,
/// its two session phases, and the opt-in services. None of this touches OpenVR or SSH until a
/// service is started, so it is checked without a headset.
/// </summary>
public class FrameModuleTests
{
    private static MonitorConfig Config(bool floor, bool mover)
    {
        var config = MonitorConfig.CreateDefault();
        HeadsetProfiles.SeedDefaults(config);
        var frame = HeadsetProfiles.Find(config, HeadsetProfiles.FrameId)!;
        frame.Parts[HeadsetPartNames.FrameFloor] = floor;
        frame.Parts[HeadsetPartNames.FramePlayspaceMover] = mover;
        return config;
    }

    private static ModuleContext Context(MonitorConfig config, IChatbox? chatbox = null) => new(
        config,
        SaveConfig: () => { },
        Headset: new FakeHeadsetMonitor(),
        SteamVrServerRunning: () => false,
        OnSteamVrFullyRunningChanged: _ => { },
        ActiveSessionProfile: () => null,
        Chatbox: chatbox,
        Notify: _ => true);

    [Fact]
    public void Declares_the_SteamLink_session_kind()
    {
        Assert.Equal(new[] { HeadsetSessionKind.SteamLink }, new FrameModule().SessionKinds);
    }

    [Fact]
    public void Registers_both_child_modes()
    {
        Assert.Equal(new[] { "--floor-measure", "--playspace-mover" }, new FrameModule().ChildModes.Keys.OrderBy(k => k));
    }

    [Fact]
    public void Osc_parameters_are_the_floor_buttons_only_when_a_profile_enables_FrameFloor()
    {
        var off = Config(floor: false, mover: false);
        Assert.Empty(new FrameModule().OscParameters(off));

        var on = Config(floor: true, mover: false);
        Assert.Equal(new[] { on.FrameFloor.ProbeParam, on.FrameFloor.StandingParam }, new FrameModule().OscParameters(on));
    }

    [Fact]
    public void Attach_contributes_the_frame_link_row_and_both_session_phases()
    {
        var contributions = new FrameModule().Attach(Context(Config(floor: false, mover: false)));

        var row = Assert.Single(contributions.StatusRows);
        Assert.Equal("Frame link", row.Name);
        Assert.Equal(new ModuleStatus("—", StatusLevel.Unknown), row.Read());
        Assert.Equal(new[] { "Headset commands", "Hotspot keeper" }, contributions.SessionPhases.Select(p => p.Name));
    }

    [Fact]
    public void Attach_adds_the_mover_service_only_when_a_profile_enables_the_part()
    {
        Assert.Single(new FrameModule().Attach(Context(Config(floor: false, mover: false))).Services);
        Assert.Equal(2, new FrameModule().Attach(Context(Config(floor: false, mover: true))).Services.Count);
    }

    [Fact]
    public void Attach_with_no_chatbox_still_wires_the_floor_handler()
    {
        var contributions = new FrameModule().Attach(Context(Config(floor: true, mover: false), chatbox: null));

        var handler = Assert.Single(contributions.OscHandlers);
        handler("/avatar/parameters/Unrelated", true);
    }
}
