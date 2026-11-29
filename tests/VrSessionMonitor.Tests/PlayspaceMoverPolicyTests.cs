using VrSessionMonitor.Modules.Frame;
using Xunit;

namespace VrSessionMonitor.Tests;

/// <summary>
/// The playspace mover's drag maths, isolated from OpenVR. Both triggers held = grab; moving the hand
/// midpoint while held drives a scaled standing-pose delta; releasing locks. These are the rules a
/// user feels, so they are pinned here rather than buried in the OpenVR child loop.
/// </summary>
public class PlayspaceMoverPolicyTests
{
    private static Vec3 V(float x, float y, float z) => new(x, y, z);

    [Fact]
    public void First_held_tick_grabs_and_emits_no_motion()
    {
        var p = new PlayspaceMoverPolicy(speed: 3f);

        var cmd = p.Step(bothHeld: true, handsValid: true, midpoint: V(0, 1, 0));

        Assert.Equal(MoveKind.Grab, cmd.Kind);
        Assert.True(p.Dragging);
        Assert.Equal(0, cmd.Dx);
        Assert.Equal(0, cmd.Dy);
        Assert.Equal(0, cmd.Dz);
    }

    [Fact]
    public void Moving_the_midpoint_while_held_emits_a_speed_scaled_delta()
    {
        var p = new PlayspaceMoverPolicy(speed: 3f);
        p.Step(true, true, V(0, 1, 0));                       // grab (anchor here)

        var cmd = p.Step(true, true, V(0.1f, 1.2f, -0.05f));  // hands moved +0.1,+0.2,-0.05 from anchor

        Assert.Equal(MoveKind.Move, cmd.Kind);
        Assert.Equal(0.3f, cmd.Dx, 3);     // 0.1 * 3
        Assert.Equal(0.6f, cmd.Dy, 3);     // 0.2 * 3  (vertical works)
        Assert.Equal(-0.15f, cmd.Dz, 3);   // -0.05 * 3
    }

    [Fact]
    public void Anchor_advances_each_tick_so_deltas_are_incremental()
    {
        var p = new PlayspaceMoverPolicy(speed: 1f);
        p.Step(true, true, V(0, 1, 0));             // grab
        p.Step(true, true, V(0.1f, 1, 0));          // +0.1 from anchor

        var cmd = p.Step(true, true, V(0.15f, 1, 0));   // only +0.05 more, not +0.15

        Assert.Equal(MoveKind.Move, cmd.Kind);
        Assert.Equal(0.05f, cmd.Dx, 3);
    }

    [Fact]
    public void Smoothing_attenuates_the_first_step_instead_of_jumping()
    {
        var p = new PlayspaceMoverPolicy(speed: 1f, smoothing: 0.5f);
        p.Step(true, true, V(0, 1, 0));                   // grab at origin

        var cmd = p.Step(true, true, V(0.1f, 1, 0));      // hand +0.1, but low-passed

        Assert.Equal(MoveKind.Move, cmd.Kind);
        Assert.Equal(0.05f, cmd.Dx, 3);                   // 0.5 * 0.1, not the full jump
    }

    [Fact]
    public void Smoothing_converges_to_the_full_offset_with_no_steady_state_error()
    {
        var p = new PlayspaceMoverPolicy(speed: 1f, smoothing: 0.5f);
        p.Step(true, true, V(0, 1, 0));                   // grab

        var sum = 0f;
        for (var i = 0; i < 40; i++)
            sum += p.Step(true, true, V(0.1f, 1, 0)).Dx;  // hand held steady at +0.1

        Assert.Equal(0.1f, sum, 3);                       // total travel = the real offset; reach intact
    }

    [Fact]
    public void Smoothing_damps_alternating_jitter_below_its_raw_amplitude()
    {
        var p = new PlayspaceMoverPolicy(speed: 1f, smoothing: 0.3f);
        p.Step(true, true, V(0, 1, 0));                   // grab at origin

        // Hand shaking +/-0.1 each tick: unsmoothed this emits up to +/-0.2 (anchor chases the noise).
        var maxAbs = 0f;
        for (var i = 0; i < 20; i++)
        {
            var jitter = (i % 2 == 0) ? 0.1f : -0.1f;
            maxAbs = Math.Max(maxAbs, Math.Abs(p.Step(true, true, V(jitter, 1, 0)).Dx));
        }

        Assert.True(maxAbs < 0.1f, $"jitter not damped below raw amplitude: {maxAbs}");
    }

    [Fact]
    public void Releasing_after_a_drag_emits_release_and_clears_dragging()
    {
        var p = new PlayspaceMoverPolicy(speed: 3f);
        p.Step(true, true, V(0, 1, 0));

        var cmd = p.Step(bothHeld: false, handsValid: true, midpoint: V(0, 1, 0));

        Assert.Equal(MoveKind.Release, cmd.Kind);
        Assert.False(p.Dragging);
    }

    [Fact]
    public void Idle_when_not_held_and_not_dragging_does_nothing()
    {
        var p = new PlayspaceMoverPolicy(speed: 3f);

        var cmd = p.Step(bothHeld: false, handsValid: true, midpoint: V(0, 1, 0));

        Assert.Equal(MoveKind.None, cmd.Kind);
        Assert.False(p.Dragging);
    }

    [Fact]
    public void Held_but_hands_not_tracking_does_not_start_a_drag()
    {
        var p = new PlayspaceMoverPolicy(speed: 3f);

        var cmd = p.Step(bothHeld: true, handsValid: false, midpoint: V(0, 1, 0));

        Assert.Equal(MoveKind.None, cmd.Kind);
        Assert.False(p.Dragging);
    }

    [Fact]
    public void Invalid_hands_mid_drag_emit_no_motion_without_jumping_the_anchor()
    {
        var p = new PlayspaceMoverPolicy(speed: 1f);
        p.Step(true, true, V(0, 1, 0));                 // grab, anchor origin
        var dropout = p.Step(true, false, V(5, 5, 5));  // tracking lost: ignore the bogus midpoint

        Assert.Equal(MoveKind.None, dropout.Kind);
        Assert.True(p.Dragging);                        // still holding

        var cmd = p.Step(true, true, V(0.1f, 1, 0));    // back: delta measured from the real anchor
        Assert.Equal(MoveKind.Move, cmd.Kind);
        Assert.Equal(0.1f, cmd.Dx, 3);
    }
}
