using VrSessionMonitor.Modules.Frame;
using Xunit;

namespace VrSessionMonitor.Tests;

/// <summary>
/// The playspace mover's drag maths (translate + yaw) and both-held-still gestures, isolated from
/// OpenVR. Both triggers held = grab; moving the hand midpoint drives a scaled translation and
/// twisting the two-hand line drives a 1:1 yaw; releasing locks. Holding both STILL instead fires
/// discrete gestures (toggle lock mode, then reset). These are the rules a user feels, so they are
/// pinned here rather than buried in the OpenVR child loop.
/// </summary>
public class PlayspaceMoverPolicyTests
{
    private static Vec3 V(float x, float y, float z) => new(x, y, z);

    [Fact]
    public void First_held_tick_grabs_and_emits_no_motion()
    {
        var p = new PlayspaceMoverPolicy(speed: 3f);

        var r = p.Step(bothHeld: true, handsValid: true, midpoint: V(0, 1, 0), headingRadians: 0f, nowSeconds: 0);

        Assert.Equal(MoveKind.Grab, r.Move.Kind);
        Assert.True(p.Dragging);
        Assert.Equal(0, r.Move.Dx);
        Assert.Equal(0, r.Move.Dy);
        Assert.Equal(0, r.Move.Dz);
        Assert.Equal(0, r.Move.Dyaw);
        Assert.Equal(GestureEvent.None, r.Gesture);
    }

    [Fact]
    public void Moving_the_midpoint_while_held_emits_a_speed_scaled_delta()
    {
        var p = new PlayspaceMoverPolicy(speed: 3f);
        p.Step(true, true, V(0, 1, 0), 0f, 0);                        // grab (anchor here)

        var r = p.Step(true, true, V(0.1f, 1.2f, -0.05f), 0f, 0.04); // hands moved +0.1,+0.2,-0.05 from anchor

        Assert.Equal(MoveKind.Move, r.Move.Kind);
        Assert.Equal(0.3f, r.Move.Dx, 3);     // 0.1 * 3
        Assert.Equal(0.6f, r.Move.Dy, 3);     // 0.2 * 3  (vertical works)
        Assert.Equal(-0.15f, r.Move.Dz, 3);   // -0.05 * 3
        Assert.Equal(0f, r.Move.Dyaw, 3);     // heading unchanged → no yaw
        Assert.True(r.DragConfirmed);          // moved past the threshold → a real drag
    }

    [Fact]
    public void Anchor_advances_each_tick_so_deltas_are_incremental()
    {
        var p = new PlayspaceMoverPolicy(speed: 1f);
        p.Step(true, true, V(0, 1, 0), 0f, 0);             // grab
        p.Step(true, true, V(0.1f, 1, 0), 0f, 0.04);       // +0.1 from anchor

        var r = p.Step(true, true, V(0.15f, 1, 0), 0f, 0.08);   // only +0.05 more, not +0.15

        Assert.Equal(MoveKind.Move, r.Move.Kind);
        Assert.Equal(0.05f, r.Move.Dx, 3);
    }

    [Fact]
    public void Twisting_the_two_hand_line_yaws_one_to_one()
    {
        var p = new PlayspaceMoverPolicy(speed: 1f);
        p.Step(true, true, V(0, 1, 0), 0f, 0);                    // grab, heading 0

        var r = p.Step(true, true, V(0, 1, 0), 0.5f, 0.04);       // same midpoint, hands twisted +0.5 rad

        Assert.Equal(0.5f, r.Move.Dyaw, 3);   // 1:1, no gain
        Assert.Equal(0f, r.Move.Dx, 3);       // no translation
    }

    [Fact]
    public void Yaw_is_incremental_like_translation()
    {
        var p = new PlayspaceMoverPolicy(speed: 1f);
        p.Step(true, true, V(0, 1, 0), 0f, 0);
        p.Step(true, true, V(0, 1, 0), 0.5f, 0.04);               // +0.5

        var r = p.Step(true, true, V(0, 1, 0), 0.8f, 0.08);       // only +0.3 more
        Assert.Equal(0.3f, r.Move.Dyaw, 3);
    }

    [Fact]
    public void Yaw_wraps_across_pi_without_a_full_turn_jump()
    {
        var p = new PlayspaceMoverPolicy(speed: 1f);
        p.Step(true, true, V(0, 1, 0), 3.0f, 0);                  // grab near +pi

        var r = p.Step(true, true, V(0, 1, 0), -3.0f, 0.04);      // crossed pi to near -pi
        Assert.Equal(0.2832f, r.Move.Dyaw, 3);                   // short way (~ +0.283), not -6.0
    }

    [Fact]
    public void Yaw_smoothing_converges_with_no_steady_state_error()
    {
        var p = new PlayspaceMoverPolicy(speed: 1f, smoothing: 0.5f);
        p.Step(true, true, V(0, 1, 0), 0f, 0);                    // grab, heading 0

        var sum = 0f;
        for (var i = 0; i < 40; i++)
            sum += p.Step(true, true, V(0, 1, 0), 0.5f, 0.04 + i * 0.01).Move.Dyaw;  // hold a +0.5 twist

        Assert.Equal(0.5f, sum, 3);          // total yaw = the real twist; no loss
    }

    [Fact]
    public void Smoothing_attenuates_the_first_step_instead_of_jumping()
    {
        var p = new PlayspaceMoverPolicy(speed: 1f, smoothing: 0.5f);
        p.Step(true, true, V(0, 1, 0), 0f, 0);               // grab at origin

        var r = p.Step(true, true, V(0.1f, 1, 0), 0f, 0.04); // hand +0.1, but low-passed

        Assert.Equal(MoveKind.Move, r.Move.Kind);
        Assert.Equal(0.05f, r.Move.Dx, 3);                   // 0.5 * 0.1, not the full jump
    }

    [Fact]
    public void Smoothing_converges_to_the_full_offset_with_no_steady_state_error()
    {
        var p = new PlayspaceMoverPolicy(speed: 1f, smoothing: 0.5f);
        p.Step(true, true, V(0, 1, 0), 0f, 0);               // grab

        var sum = 0f;
        for (var i = 0; i < 40; i++)
            sum += p.Step(true, true, V(0.1f, 1, 0), 0f, 0.04 + i * 0.01).Move.Dx;  // hand held steady at +0.1

        Assert.Equal(0.1f, sum, 3);                          // total travel = the real offset; reach intact
    }

    [Fact]
    public void Smoothing_damps_alternating_jitter_below_its_raw_amplitude()
    {
        var p = new PlayspaceMoverPolicy(speed: 1f, smoothing: 0.3f);
        p.Step(true, true, V(0, 1, 0), 0f, 0);               // grab at origin

        // Hand shaking +/-0.1 each tick: unsmoothed this emits up to +/-0.2 (anchor chases the noise).
        var maxAbs = 0f;
        for (var i = 0; i < 20; i++)
        {
            var jitter = (i % 2 == 0) ? 0.1f : -0.1f;
            maxAbs = Math.Max(maxAbs, Math.Abs(p.Step(true, true, V(jitter, 1, 0), 0f, 0.04 + i * 0.01).Move.Dx));
        }

        Assert.True(maxAbs < 0.1f, $"jitter not damped below raw amplitude: {maxAbs}");
    }

    [Fact]
    public void Releasing_after_a_drag_emits_release_and_clears_dragging()
    {
        var p = new PlayspaceMoverPolicy(speed: 3f);
        p.Step(true, true, V(0, 1, 0), 0f, 0);

        var r = p.Step(bothHeld: false, handsValid: true, midpoint: V(0, 1, 0), headingRadians: 0f, nowSeconds: 0.1);

        Assert.Equal(MoveKind.Release, r.Move.Kind);
        Assert.False(p.Dragging);
    }

    [Fact]
    public void Idle_when_not_held_and_not_dragging_does_nothing()
    {
        var p = new PlayspaceMoverPolicy(speed: 3f);

        var r = p.Step(bothHeld: false, handsValid: true, midpoint: V(0, 1, 0), headingRadians: 0f, nowSeconds: 0);

        Assert.Equal(MoveKind.None, r.Move.Kind);
        Assert.False(p.Dragging);
    }

    [Fact]
    public void Held_but_hands_not_tracking_does_not_start_a_drag()
    {
        var p = new PlayspaceMoverPolicy(speed: 3f);

        var r = p.Step(bothHeld: true, handsValid: false, midpoint: V(0, 1, 0), headingRadians: 0f, nowSeconds: 0);

        Assert.Equal(MoveKind.None, r.Move.Kind);
        Assert.False(p.Dragging);
    }

    [Fact]
    public void Invalid_hands_mid_drag_emit_no_motion_without_jumping_the_anchor()
    {
        var p = new PlayspaceMoverPolicy(speed: 1f);
        p.Step(true, true, V(0, 1, 0), 0f, 0);                   // grab, anchor origin
        var dropout = p.Step(true, false, V(5, 5, 5), 0f, 0.04); // tracking lost: ignore the bogus midpoint

        Assert.Equal(MoveKind.None, dropout.Move.Kind);
        Assert.True(p.Dragging);                                 // still holding

        var r = p.Step(true, true, V(0.1f, 1, 0), 0f, 0.08);     // back: delta measured from the real anchor
        Assert.Equal(MoveKind.Move, r.Move.Kind);
        Assert.Equal(0.1f, r.Move.Dx, 3);
    }

    // ---- Both-held-still gestures ------------------------------------------------------------

    [Fact]
    public void Holding_both_still_past_the_mode_time_toggles_lock_mode_once()
    {
        var p = new PlayspaceMoverPolicy(speed: 1f, modeHoldSeconds: 1.0, resetHoldSeconds: 3.0);
        p.Step(true, true, V(0, 1, 0), 0f, 0.0);                 // grab, start the hold

        Assert.Equal(GestureEvent.None, p.Step(true, true, V(0, 1, 0), 0f, 0.5).Gesture);   // not yet
        Assert.Equal(GestureEvent.ModeToggle, p.Step(true, true, V(0, 1, 0), 0f, 1.0).Gesture);
        Assert.Equal(GestureEvent.None, p.Step(true, true, V(0, 1, 0), 0f, 1.2).Gesture);   // fires only once
    }

    [Fact]
    public void Holding_both_still_past_the_reset_time_fires_reset_after_the_mode_toggle()
    {
        var p = new PlayspaceMoverPolicy(speed: 1f, modeHoldSeconds: 1.0, resetHoldSeconds: 3.0);
        p.Step(true, true, V(0, 1, 0), 0f, 0.0);                 // grab

        Assert.Equal(GestureEvent.ModeToggle, p.Step(true, true, V(0, 1, 0), 0f, 1.0).Gesture);
        Assert.Equal(GestureEvent.Reset, p.Step(true, true, V(0, 1, 0), 0f, 3.0).Gesture);
        Assert.Equal(GestureEvent.None, p.Step(true, true, V(0, 1, 0), 0f, 3.5).Gesture);   // reset fires once
    }

    [Fact]
    public void Moving_past_the_threshold_suppresses_gestures_and_confirms_a_drag()
    {
        var p = new PlayspaceMoverPolicy(speed: 1f, modeHoldSeconds: 1.0, moveThresholdMeters: 0.04f);
        p.Step(true, true, V(0, 1, 0), 0f, 0.0);                 // grab

        // Moved well past the threshold, and well past the mode time — but it's a drag, so no gesture.
        var r = p.Step(true, true, V(0.2f, 1, 0), 0f, 1.5);
        Assert.Equal(GestureEvent.None, r.Gesture);
        Assert.True(r.DragConfirmed);

        // Still a drag; DragConfirmed only fires on the tick it is first recognised.
        Assert.False(p.Step(true, true, V(0.3f, 1, 0), 0f, 1.6).DragConfirmed);
    }

    [Fact]
    public void Arm_lock_mode_then_move_drags_without_re_firing_the_gesture()
    {
        var p = new PlayspaceMoverPolicy(speed: 1f, modeHoldSeconds: 1.0, moveThresholdMeters: 0.04f);
        p.Step(true, true, V(0, 1, 0), 0f, 0.0);                             // grab, hold still

        Assert.Equal(GestureEvent.ModeToggle, p.Step(true, true, V(0, 1, 0), 0f, 1.0).Gesture);  // armed

        var r = p.Step(true, true, V(0.1f, 1, 0), 0f, 1.2);                  // now move → drag, frozen
        Assert.True(r.DragConfirmed);
        Assert.Equal(GestureEvent.None, r.Gesture);
    }

    [Fact]
    public void A_fresh_hold_can_fire_its_gestures_again()
    {
        var p = new PlayspaceMoverPolicy(speed: 1f, modeHoldSeconds: 1.0);
        p.Step(true, true, V(0, 1, 0), 0f, 0.0);                             // grab
        p.Step(true, true, V(0, 1, 0), 0f, 1.0);                             // mode toggle
        p.Step(false, true, V(0, 1, 0), 0f, 1.1);                           // release

        p.Step(true, true, V(0, 1, 0), 0f, 2.0);                             // grab again
        Assert.Equal(GestureEvent.ModeToggle, p.Step(true, true, V(0, 1, 0), 0f, 3.0).Gesture);
    }
}
