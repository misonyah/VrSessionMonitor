using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using VrSessionMonitor.Modules;
using Xunit;

namespace VrSessionMonitor.Tests;

/// <summary>Regression from 2026-10-17: SteamVR auto-started Steam, and the steam:// requests for OVR
/// Toolkit and OVR Advanced Settings were sent while Steam was still logging in, so Steam silently
/// dropped them.</summary>
public class SteamUriLauncherTests
{
    private sealed class Harness
    {
        public readonly List<string> Sent = new();
        public readonly List<TimeSpan> Waited = new();
        public bool LoggedIn;
        public int LoggedInAfterChecks = -1;    // becomes logged in after N checks (-1 = use LoggedIn)
        public Func<int, bool> RunningAfterSends = _ => true;
        private int _checks;

        public SteamUriLauncher Build() => new(
            steamLoggedIn: () => LoggedInAfterChecks >= 0 ? _checks++ >= LoggedInAfterChecks : LoggedIn,
            launchUri: Sent.Add,
            isRunning: _ => RunningAfterSends(Sent.Count),
            delay: d => { Waited.Add(d); return Task.CompletedTask; },
            readyTimeout: TimeSpan.FromSeconds(90),
            verifyAfter: TimeSpan.FromSeconds(30));
    }

    /// <summary>Regression from 2026-12-20: the SteamVR-start launcher and the orchestrator both asked
    /// Steam for OVR Toolkit 26 s apart. The app takes ~30 s to appear, so the second "already
    /// running?" check missed it, and the second copy died on "Another instance is already running" -
    /// leaving an error dialog that made every later session think OVR Toolkit was up.</summary>
    [Fact]
    public async Task A_second_launcher_does_not_ask_steam_again_while_the_first_launch_is_in_flight()
    {
        var gate = new SteamLaunchGate();
        var sent = new List<string>();
        var verifying = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        SteamUriLauncher Make(Func<TimeSpan, Task> delay) => new(
            steamLoggedIn: () => true, launchUri: sent.Add, isRunning: _ => true,
            delay: delay, verifyAfter: TimeSpan.FromSeconds(30), gate: gate);

        var first = Make(_ => { verifying.TrySetResult(); return release.Task; })
            .LaunchAsync("1068820", "OVR Toolkit", "OVR Toolkit");
        await verifying.Task;   // the first request is sent and waiting to verify

        var second = await Make(_ => Task.CompletedTask).LaunchAsync("1068820", "OVR Toolkit", "OVR Toolkit");
        release.SetResult();
        await first;

        Assert.True(second);
        Assert.Equal(new[] { "steam://rungameid/1068820" }, sent);
    }

    [Fact]
    public async Task A_finished_launch_does_not_block_the_next_one()
    {
        var gate = new SteamLaunchGate();
        var sent = new List<string>();
        SteamUriLauncher Make() => new(() => true, sent.Add, _ => true, _ => Task.CompletedTask, gate: gate);

        await Make().LaunchAsync("1068820", "OVR Toolkit", "OVR Toolkit");
        await Make().LaunchAsync("1068820", "OVR Toolkit", "OVR Toolkit");

        Assert.Equal(2, sent.Count);
    }

    [Fact]
    public async Task Waits_for_steam_login_before_sending()
    {
        var h = new Harness { LoggedInAfterChecks = 3 };
        var ok = await h.Build().LaunchAsync("1068820", "OVR Toolkit", "OVR Toolkit");
        Assert.True(ok);
        Assert.Equal(new[] { "steam://rungameid/1068820" }, h.Sent);
        Assert.True(h.Waited.Count >= 3);      // polled while Steam was logging in
    }

    [Fact]
    public async Task Retries_once_when_the_app_did_not_appear()
    {
        var h = new Harness { LoggedIn = true, RunningAfterSends = sends => sends >= 2 };
        var ok = await h.Build().LaunchAsync("1009850", "AdvancedSettings", "OVR Advanced Settings");
        Assert.True(ok);
        Assert.Equal(2, h.Sent.Count);
    }

    [Fact]
    public async Task Gives_up_after_one_retry()
    {
        var h = new Harness { LoggedIn = true, RunningAfterSends = _ => false };
        Assert.False(await h.Build().LaunchAsync("1", "X", "X"));
        Assert.Equal(2, h.Sent.Count);
    }

    [Fact]
    public async Task Steam_never_ready_sends_nothing_and_returns_within_the_timeout()
    {
        var h = new Harness { LoggedIn = false };
        Assert.False(await h.Build().LaunchAsync("1", "X", "X"));
        Assert.Empty(h.Sent);
        var total = TimeSpan.Zero;
        foreach (var w in h.Waited) total += w;
        Assert.True(total <= TimeSpan.FromSeconds(91));
    }

    /// <summary>Regression from 2026-12-21: Steam starts OVR Toolkit through its settings app, and the
    /// overlay itself appeared 39 s after the request. One check at 30 s missed it, the retry started
    /// a second copy, and that one died on "Another instance is already running".</summary>
    [Fact]
    public async Task An_app_that_takes_longer_than_one_check_to_appear_is_asked_for_only_once()
    {
        var sent = new List<string>();
        var elapsed = TimeSpan.Zero;
        var launcher = new SteamUriLauncher(
            steamLoggedIn: () => true, launchUri: sent.Add,
            isRunning: _ => elapsed >= TimeSpan.FromSeconds(39),
            delay: d => { elapsed += d; return Task.CompletedTask; },
            verifyAfter: TimeSpan.FromSeconds(30));

        Assert.True(await launcher.LaunchAsync("1068820", "OVR Toolkit", "OVR Toolkit"));

        Assert.Single(sent);
        Assert.True(elapsed < TimeSpan.FromSeconds(41));   // returned as soon as it appeared
    }

    [Fact]
    public async Task No_process_name_means_send_without_verifying()
    {
        var h = new Harness { LoggedIn = true, RunningAfterSends = _ => false };
        Assert.True(await h.Build().LaunchAsync("1", "", "X"));
        Assert.Single(h.Sent);
    }
}
