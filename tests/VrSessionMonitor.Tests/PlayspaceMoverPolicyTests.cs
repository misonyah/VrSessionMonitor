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
