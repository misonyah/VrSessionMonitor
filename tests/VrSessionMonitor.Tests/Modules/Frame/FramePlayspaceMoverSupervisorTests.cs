using VrSessionMonitor.Config;
using VrSessionMonitor.Modules.Frame;
using Xunit;

namespace VrSessionMonitor.Tests;

/// <summary>
/// The supervisor decides whether the crash-isolated mover child should be running: only while
/// SteamVR is up AND the active headset profile carries the FramePlayspaceMover part. It must be
/// idempotent (never restart a live child) and leave nothing running on the way out.
/// </summary>
public class FramePlayspaceMoverSupervisorTests
{
    private sealed class FakeMover : IMoverProcess
    {
        public int Starts, Stops;
        public bool IsRunning { get; set; }
        public void Start() { Starts++; IsRunning = true; }
        public void Stop() { Stops++; IsRunning = false; }
    }

    private static HeadsetProfile FrameProfile(bool part = true)
    {
        var p = new HeadsetProfile { Id = HeadsetProfiles.FrameId };
        p.Parts[HeadsetPartNames.FramePlayspaceMover] = part;
        return p;
    }

    [Fact]
    public void A_disposed_supervisor_ignores_steamvr_starting()
    {
        // The tray disposes module services while SteamVR monitoring may still raise events; a child
        // started after Dispose would never be killed and would fight the next tray's mover.
        var mover = new FakeMover();
        var sup = new FramePlayspaceMoverSupervisor(() => FrameProfile(), mover);

        sup.Dispose();
        sup.OnSteamVrRunningChanged(true);

        Assert.Equal(0, mover.Starts);
        Assert.False(mover.IsRunning);
    }

    [Fact]
    public void Starts_the_child_when_steamvr_is_up_and_the_part_is_on()
    {
        var mover = new FakeMover();
        var sup = new FramePlayspaceMoverSupervisor(() => FrameProfile(), mover);

        sup.OnSteamVrRunningChanged(true);

        Assert.Equal(1, mover.Starts);
        Assert.True(mover.IsRunning);
    }

    [Fact]
    public void Does_not_start_when_the_part_is_off()
    {
        var mover = new FakeMover();
        var sup = new FramePlayspaceMoverSupervisor(() => FrameProfile(part: false), mover);

        sup.OnSteamVrRunningChanged(true);

        Assert.Equal(0, mover.Starts);
    }

    [Fact]
    public void Does_not_start_when_there_is_no_active_profile()
    {
        var mover = new FakeMover();
        var sup = new FramePlayspaceMoverSupervisor(() => null, mover);

        sup.OnSteamVrRunningChanged(true);

        Assert.Equal(0, mover.Starts);
    }

    [Fact]
    public void Starts_once_the_profile_becomes_known_after_steamvr_was_already_up()
    {
        // Tray restarted mid-session: SteamVR is seen running on the first poll, before the headset
        // ping has identified the Frame. The mover must start when the profile arrives, not never.
        var mover = new FakeMover();
        HeadsetProfile? profile = null;
        var sup = new FramePlayspaceMoverSupervisor(() => profile, mover);

        sup.OnSteamVrRunningChanged(true);
        Assert.Equal(0, mover.Starts);

        profile = FrameProfile();
        sup.Reevaluate();

        Assert.Equal(1, mover.Starts);
    }

    [Fact]
    public void Reevaluate_does_not_start_the_child_while_steamvr_is_down()
    {
        var mover = new FakeMover();
        var sup = new FramePlayspaceMoverSupervisor(() => FrameProfile(), mover);

        sup.Reevaluate();

        Assert.Equal(0, mover.Starts);
    }

    [Fact]
    public void Stops_the_child_when_steamvr_goes_away()
    {
        var mover = new FakeMover();
        var sup = new FramePlayspaceMoverSupervisor(() => FrameProfile(), mover);
        sup.OnSteamVrRunningChanged(true);

        sup.OnSteamVrRunningChanged(false);

        Assert.Equal(1, mover.Stops);
        Assert.False(mover.IsRunning);
    }

    [Fact]
    public void Does_not_restart_a_child_that_is_already_running()
    {
        var mover = new FakeMover();
        var sup = new FramePlayspaceMoverSupervisor(() => FrameProfile(), mover);

        sup.OnSteamVrRunningChanged(true);
        sup.OnSteamVrRunningChanged(true);

        Assert.Equal(1, mover.Starts);
    }

    [Fact]
    public void Dispose_stops_a_running_child()
    {
        var mover = new FakeMover();
        var sup = new FramePlayspaceMoverSupervisor(() => FrameProfile(), mover);
        sup.OnSteamVrRunningChanged(true);

        sup.Dispose();

        Assert.Equal(1, mover.Stops);
        Assert.False(mover.IsRunning);
    }
}
