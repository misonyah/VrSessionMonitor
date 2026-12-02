using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using VrSessionMonitor.Config;
using VrSessionMonitor.Modules;
using VrSessionMonitor.Modules.ModuleSystem;
using VrSessionMonitor.Tests.Fakes;
using Xunit;

namespace VrSessionMonitor.Tests;

/// <summary>
/// The orchestrator-owned session pipeline: module-contributed phases run in registration order in
/// their slot, a phase can opt out per profile, one failing phase never aborts the session, and a
/// headset kind no compiled-in module provides runs nothing at all (never another kind's flow).
/// </summary>
public class SessionPipelineTests
{
    private sealed class RecordingPhase : ISessionPhase
    {
        private readonly List<string> _log;
        public RecordingPhase(string name, List<string> log) { Name = name; _log = log; }
        public string Name { get; }
        public SessionPhaseSlot Slot => SessionPhaseSlot.HeadsetLink;
        public bool Applies { get; init; } = true;
        public bool Throws { get; init; }
        public bool AppliesTo(HeadsetProfile profile) => Applies;
        public Task RunAsync(HeadsetProfile profile)
        {
            _log.Add(Name);
            if (Throws) throw new InvalidOperationException($"{Name} boom");
            return Task.CompletedTask;
        }
    }

    private sealed class Ctx
    {
        public MonitorConfig Config = new();
        public FakeProcessLauncher Launcher = new();
        public DateTime Now = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        public List<string> Uris = new();
        public List<string> Ran = new();

        public SessionOrchestrator Build(IEnumerable<ISessionPhase> phases, Func<HeadsetSessionKind, bool>? kindSupported = null)
        {
            Config.Polling.ProcessLaunchTimeoutMs = 50;
            Config.Polling.ProcessPollIntervalMs = 10;
            Config.SessionFlow.SlimeVrLaunchDelayMs = 0;
            HeadsetProfiles.SeedDefaults(Config, _ => true);
            return new SessionOrchestrator(Config, new SlimeVrTrackerMonitor(Config), new UpdateChecker(Config), new AdbController(Config),
                launcher: Launcher, clock: () => Now, streamWaiter: _ => Task.FromResult(true),
                preflightOverride: () => Task.CompletedTask,
                launchUri: u => { Uris.Add(u); if (u.EndsWith("/250820")) Launcher.Running.Add("vrserver"); },
                phases: phases,
                kindSupported: kindSupported ?? (_ => true));
        }
    }

    [Fact]
    public async Task HeadsetLink_phases_run_in_registration_order_for_a_steamlink_profile()
    {
        var c = new Ctx();
        var o = c.Build(new ISessionPhase[] { new RecordingPhase("A", c.Ran), new RecordingPhase("B", c.Ran) });
        await o.RunSessionStartAsync("frame");
        Assert.Equal(new[] { "A", "B" }, c.Ran);
        Assert.Equal(SessionState.Complete, o.State);
    }

    [Fact]
    public async Task A_phase_that_does_not_apply_to_the_profile_is_skipped()
    {
        var c = new Ctx();
        var o = c.Build(new ISessionPhase[] { new RecordingPhase("A", c.Ran), new RecordingPhase("B", c.Ran) { Applies = false } });
        await o.RunSessionStartAsync("frame");
        Assert.Equal(new[] { "A" }, c.Ran);
    }

    [Fact]
    public async Task A_throwing_phase_is_logged_and_the_flow_still_completes()
    {
        var c = new Ctx();
        var o = c.Build(new ISessionPhase[] { new RecordingPhase("A", c.Ran) { Throws = true }, new RecordingPhase("B", c.Ran) });
        await o.RunSessionStartAsync("frame");
        Assert.Equal(new[] { "A", "B" }, c.Ran);
        Assert.Equal(SessionState.Complete, o.State);
        Assert.Contains("steam://rungameid/250820", c.Uris);
    }

    [Fact]
    public async Task Unsupported_session_kind_runs_nothing_and_raises_HeadsetNotSupported()
    {
        var c = new Ctx();
        var o = c.Build(new ISessionPhase[] { new RecordingPhase("A", c.Ran) },
            kindSupported: k => k == HeadsetSessionKind.VirtualDesktop);
        string? message = null;
        o.HeadsetNotSupported += (_, m) => message = m;

        await o.RunSessionStartAsync("frame");

        Assert.Empty(c.Ran);
        Assert.Empty(c.Uris);
        Assert.Empty(c.Launcher.EnsureRunningCalls);
        Assert.Equal(SessionState.Idle, o.State);
        Assert.NotNull(message);
        Assert.Contains("not included in this build", message);
    }

    [Fact]
    public async Task Quest_profile_runs_the_virtual_desktop_flow_with_no_module_phases()
    {
        var c = new Ctx();
        var o = c.Build(Array.Empty<ISessionPhase>());
        await o.RunSessionStartAsync("quest2");
        Assert.Contains("VirtualDesktop.Streamer", c.Launcher.EnsureRunningCalls);
    }
}
