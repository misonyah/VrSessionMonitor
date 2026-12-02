using VrSessionMonitor.Modules.Frame;
using Xunit;

namespace VrSessionMonitor.Tests;

/// <summary>
/// The "double-flick → sprint" stick gesture: push the walk stick past the push threshold, let it
/// return near center, then push again within the window → sprint. Sprint holds while the stick stays
/// off-center and ends the instant it returns to center. A single sustained push never sprints. Pure
/// and OpenVR-free so the feel (what counts as a flick, how it ends) is pinned here, not in the child
/// loop. Magnitudes are the deadzoned stick deflection (0..1); dt advances the double-tap window.
/// </summary>
public class SprintFlickTests
{
    // Short window so the double-tap must be deliberate; thresholds give hysteresis between
    // "pushed" (>=0.5) and "centered" (<0.2).
    private static SprintFlick New() => new(windowSeconds: 0.4, pushThreshold: 0.5f, centerThreshold: 0.2f);

    [Fact]
    public void Starts_not_sprinting()
    {
        var s = New();
        Assert.False(s.Sprinting);
    }

    [Fact]
    public void Single_sustained_push_never_sprints()
    {
        var s = New();
        for (var i = 0; i < 20; i++) Assert.False(s.Step(magnitude: 1.0f, dtSeconds: 0.05));
    }

    [Fact]
    public void Double_flick_within_window_sprints()
    {
        var s = New();
        Assert.False(s.Step(1.0f, 0.05));   // flick 1: push
        Assert.False(s.Step(0.0f, 0.05));   // flick 1: release to center
        Assert.True(s.Step(1.0f, 0.05));    // flick 2 (within window) → sprint
    }

    [Fact]
    public void Sprint_holds_while_stick_stays_pushed()
    {
        var s = New();
        s.Step(1.0f, 0.05);
        s.Step(0.0f, 0.05);
        Assert.True(s.Step(1.0f, 0.05));    // sprint armed
        for (var i = 0; i < 20; i++) Assert.True(s.Step(0.8f, 0.05));   // still pushed → still sprinting
    }

    [Fact]
    public void Centering_the_stick_ends_sprint()
    {
        var s = New();
        s.Step(1.0f, 0.05);
        s.Step(0.0f, 0.05);
        Assert.True(s.Step(1.0f, 0.05));    // sprinting
        Assert.False(s.Step(0.0f, 0.05));   // centered → sprint ends
    }

    [Fact]
    public void Second_push_after_the_window_does_not_sprint()
    {
        var s = New();
        s.Step(1.0f, 0.05);                 // flick 1: push
        s.Step(0.0f, 0.05);                 // flick 1: release, window starts
        s.Step(0.0f, 0.5);                  // window (0.4s) elapses while centered
        Assert.False(s.Step(1.0f, 0.05));   // too-slow second push → no sprint
    }

    [Fact]
    public void Default_window_is_a_snappy_quarter_second()
    {
        // The mover constructs `new SprintFlick()`, so the default window is what you feel in VR: a
        // ~0.3s gap between flicks is too slow, a ~0.2s gap sprints.
        var slow = new SprintFlick();
        slow.Step(1.0f, 0.05); slow.Step(0.0f, 0.05);
        slow.Step(0.0f, 0.3);                       // 0.3s gap
        Assert.False(slow.Step(1.0f, 0.05));

        var quick = new SprintFlick();
        quick.Step(1.0f, 0.05); quick.Step(0.0f, 0.05);
        quick.Step(0.0f, 0.2);                      // 0.2s gap
        Assert.True(quick.Step(1.0f, 0.05));
    }

    [Fact]
    public void Re_arm_with_another_double_flick_after_ending()
    {
        var s = New();
        s.Step(1.0f, 0.05); s.Step(0.0f, 0.05);
        Assert.True(s.Step(1.0f, 0.05));    // first sprint
        Assert.False(s.Step(0.0f, 0.05));   // ended at center
        s.Step(1.0f, 0.05); s.Step(0.0f, 0.05);
        Assert.True(s.Step(1.0f, 0.05));    // re-armed
    }
}
