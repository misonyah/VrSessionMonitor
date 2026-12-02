using System;
using System.Collections.Generic;
using VrSessionMonitor.Config;
using VrSessionMonitor.Modules.Floor;
using VrSessionMonitor.Modules.ModuleSystem;
using Xunit;

namespace VrSessionMonitor.Tests;

public class FrameFloorServiceTests
{
    private sealed class FakeRunner : IFloorMeasureRunner
    {
        private readonly FloorMeasureResult _result;
        public FakeRunner(FloorMeasureResult result) => _result = result;
        public int Calls { get; private set; }
        public FloorMeasureMode LastMode { get; private set; }
        public FloorMeasureResult Measure(FloorMeasureMode mode, double storedEyeHeight)
        {
            Calls++;
            LastMode = mode;
            return _result;
        }
    }

    private sealed class FakeChatbox : IChatbox
    {
        public List<string> Sent { get; } = new();
        public void Send(string text) => Sent.Add(text);
    }

    private static HeadsetProfile FrameProfile(bool part = true)
    {
        var p = new HeadsetProfile { Id = "frame" };
        p.Parts[HeadsetPartNames.FrameFloor] = part;
        return p;
    }

    private static FrameFloorService Service(IFloorMeasureRunner runner, IChatbox chat,
        Func<HeadsetProfile?>? activeProfile = null, Action? save = null, Action<Action>? dispatch = null)
        => new(new MonitorConfig(), activeProfile ?? (() => FrameProfile()), runner, chat, save, dispatch ?? (a => a()));

    private const string Probe = "/avatar/parameters/VRSM/FloorProbe";
    private const string Standing = "/avatar/parameters/VRSM/FloorStanding";

    [Fact]
    public void A_rising_edge_on_the_probe_param_runs_a_probe_and_stores_eye_height()
    {
        var runner = new FakeRunner(new FloorMeasureResult("committed", -1.70, 1.60, null));
        var chat = new FakeChatbox();
        var saved = 0;
        var svc = Service(runner, chat, save: () => saved++);
        svc.OnParameter(Probe, true);
        Assert.Equal(FloorMeasureMode.Probe, runner.LastMode);
        Assert.Equal(1.60, svc.Config.FrameFloor.LearnedEyeHeightMeters, 3);
        Assert.True(saved > 0);
        Assert.Contains(chat.Sent, t => t.Contains("floor", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void A_held_or_repeated_true_commits_only_once()
    {
        var runner = new FakeRunner(new FloorMeasureResult("committed", -1.70, 1.60, null));
        var svc = Service(runner, new FakeChatbox());
        svc.OnParameter(Probe, true);
        svc.OnParameter(Probe, true);   // resend, no falling edge between
        Assert.Equal(1, runner.Calls);
    }

    [Fact]
    public void Releasing_and_pressing_again_commits_a_second_time()
    {
        var runner = new FakeRunner(new FloorMeasureResult("committed", -1.70, 1.60, null));
        var svc = Service(runner, new FakeChatbox());
        svc.OnParameter(Probe, true);
        svc.OnParameter(Probe, false);
        svc.OnParameter(Probe, true);
        Assert.Equal(2, runner.Calls);
    }

    [Fact]
    public void A_noop_result_chatboxes_the_reason_and_stores_nothing()
    {
        var runner = new FakeRunner(new FloorMeasureResult("noop", 0, null, "Put a controller on the floor first"));
        var chat = new FakeChatbox();
        var svc = Service(runner, chat);
        svc.OnParameter(Standing, true);
        Assert.Equal(0, svc.Config.FrameFloor.LearnedEyeHeightMeters);
        Assert.Contains(chat.Sent, t => t.Contains("controller", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void A_failed_child_chatboxes_failure_stores_nothing_and_never_throws()
    {
        var runner = new FakeRunner(new FloorMeasureResult("failed", 0, null, "SteamVR isn't running."));
        var chat = new FakeChatbox();
        var svc = Service(runner, chat);
        svc.OnParameter(Probe, true);   // must not throw
        Assert.Equal(0, svc.Config.FrameFloor.LearnedEyeHeightMeters);
        Assert.NotEmpty(chat.Sent);
    }

    [Fact]
    public void Nothing_runs_when_the_active_profile_lacks_the_floor_part()
    {
        var runner = new FakeRunner(new FloorMeasureResult("committed", -1.70, 1.60, null));
        var svc = Service(runner, new FakeChatbox(), activeProfile: () => FrameProfile(part: false));
        svc.OnParameter(Probe, true);
        Assert.Equal(0, runner.Calls);
    }

    [Fact]
    public void A_standing_press_runs_a_standing_measure()
    {
        var runner = new FakeRunner(new FloorMeasureResult("committed", -1.40, null, null));
        var svc = Service(runner, new FakeChatbox());
        svc.OnParameter(Standing, true);
        Assert.Equal(FloorMeasureMode.Standing, runner.LastMode);
    }

    [Fact]
    public void OnParameter_dispatches_the_measurement_instead_of_running_it_inline()
    {
        // The measurement must not run on the OSC receive thread (it spawns a child and blocks).
        var runner = new FakeRunner(new FloorMeasureResult("committed", -1.70, 1.60, null));
        var captured = new List<Action>();
        var svc = Service(runner, new FakeChatbox(), dispatch: captured.Add);
        svc.OnParameter(Probe, true);
        Assert.Equal(0, runner.Calls);   // dispatched off-thread, not run inline
        Assert.Single(captured);
        captured[0]();
        Assert.Equal(1, runner.Calls);
    }

    [Fact]
    public void A_second_press_while_a_measurement_is_in_flight_is_ignored()
    {
        var runner = new FakeRunner(new FloorMeasureResult("committed", -1.70, 1.60, null));
        var captured = new List<Action>();
        var svc = Service(runner, new FakeChatbox(), dispatch: captured.Add);
        svc.OnParameter(Probe, true);    // scheduled, in-flight
        svc.OnParameter(Probe, false);
        svc.OnParameter(Probe, true);    // still in flight -> ignored (no second child)
        Assert.Single(captured);
        captured[0]();                   // completes -> clears in-flight
        svc.OnParameter(Probe, false);
        svc.OnParameter(Probe, true);    // re-armed
        Assert.Equal(2, captured.Count);
    }

    // CommitNow is the on-demand entry (a tray menu action / a global hotkey) for the exact spot the
    // OSC button can't reach: stuck at SteamVR Room Setup before VRChat has loaded, so there is no
    // avatar and no OSC. It runs the SAME guarded, single-flight, off-thread path as a button press.

    [Fact]
    public void CommitNow_runs_the_requested_measure_through_the_guarded_path()
    {
        var runner = new FakeRunner(new FloorMeasureResult("committed", -1.60, null, null));
        var svc = Service(runner, new FakeChatbox());
        svc.CommitNow(FloorMeasureMode.Standing);
        Assert.Equal(1, runner.Calls);
        Assert.Equal(FloorMeasureMode.Standing, runner.LastMode);
    }

    [Fact]
    public void CommitNow_respects_the_floor_part_guard()
    {
        var runner = new FakeRunner(new FloorMeasureResult("committed", -1.60, null, null));
        var svc = Service(runner, new FakeChatbox(), activeProfile: () => FrameProfile(part: false));
        svc.CommitNow(FloorMeasureMode.Standing);
        Assert.Equal(0, runner.Calls);
    }

    [Fact]
    public void CommitNow_dispatches_off_thread_and_is_single_flight()
    {
        var runner = new FakeRunner(new FloorMeasureResult("committed", -1.60, null, null));
        var captured = new List<Action>();
        var svc = Service(runner, new FakeChatbox(), dispatch: captured.Add);
        svc.CommitNow(FloorMeasureMode.Standing);   // scheduled, in-flight
        svc.CommitNow(FloorMeasureMode.Standing);   // still in flight -> ignored
        Assert.Single(captured);
        Assert.Equal(0, runner.Calls);
        captured[0]();
        Assert.Equal(1, runner.Calls);
    }
}
