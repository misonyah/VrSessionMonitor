using System;
using VrSessionMonitor.Modules;
using Xunit;

namespace VrSessionMonitor.Tests;

/// <summary>
/// A single firmware auto_reset is normal and self-corrects. But a foot tracker whose extension
/// sensor has latched dead keeps firing auto_resets that never stick — the case that actually needs
/// a physical power-cycle. The detector turns "N resets within a window" into one actionable alert,
/// without nagging (a cooldown), and tracks each tracker independently.
/// </summary>
public class RepeatedResetDetectorTests
{
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(120);
    private static readonly TimeSpan Cooldown = TimeSpan.FromMinutes(10);
    private static RepeatedResetDetector New() => new(threshold: 3, window: Window, cooldown: Cooldown);

    [Fact]
    public void A_single_reset_does_not_alert()
    {
        var d = New();
        Assert.False(d.Observe("AA", DateTime.UtcNow));
    }

    [Fact]
    public void Reaching_the_threshold_within_the_window_alerts_once()
    {
        var d = New();
        var t = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        Assert.False(d.Observe("AA", t));
        Assert.False(d.Observe("AA", t.AddSeconds(5)));
        Assert.True(d.Observe("AA", t.AddSeconds(10)));   // 3rd within 120s -> alert
    }

    [Fact]
    public void Resets_spread_beyond_the_window_never_reach_the_threshold()
    {
        var d = New();
        var t = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        Assert.False(d.Observe("AA", t));
        Assert.False(d.Observe("AA", t.AddSeconds(200)));   // first aged out
        Assert.False(d.Observe("AA", t.AddSeconds(400)));   // still only 1 in-window
    }

    [Fact]
    public void After_alerting_it_stays_quiet_during_the_cooldown()
    {
        var d = New();
        var t = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        d.Observe("AA", t); d.Observe("AA", t.AddSeconds(5));
        Assert.True(d.Observe("AA", t.AddSeconds(10)));     // alert
        Assert.False(d.Observe("AA", t.AddSeconds(15)));    // still failing, but within cooldown -> quiet
        Assert.False(d.Observe("AA", t.AddSeconds(60)));
    }

    [Fact]
    public void It_alerts_again_after_the_cooldown_if_still_failing()
    {
        var d = New();
        var t = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        d.Observe("AA", t); d.Observe("AA", t.AddSeconds(5));
        Assert.True(d.Observe("AA", t.AddSeconds(10)));                 // first alert
        var later = t.AddMinutes(11);                                   // past cooldown
        d.Observe("AA", later); d.Observe("AA", later.AddSeconds(5));
        Assert.True(d.Observe("AA", later.AddSeconds(10)));             // alerts again
    }

    [Fact]
    public void Trackers_are_tracked_independently()
    {
        var d = New();
        var t = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        d.Observe("AA", t); d.Observe("AA", t.AddSeconds(5));
        Assert.False(d.Observe("BB", t.AddSeconds(6)));    // BB's first, independent of AA
        Assert.True(d.Observe("AA", t.AddSeconds(10)));    // AA still reaches its own threshold
    }
}
