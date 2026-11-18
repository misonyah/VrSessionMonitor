using System;
using VrSessionMonitor.Modules.Floor;
using Xunit;

namespace VrSessionMonitor.Tests;

public class FrameFloorPolicyTests
{
    private static DevicePose Ctl(float y, bool valid = true) => new(2, 2, valid, y);   // Controller class
    private static DevicePose Trk(float y, bool valid = true) => new(5, 3, valid, y);   // GenericTracker class

    [Fact]
    public void Probe_commits_the_lowest_valid_controller_and_learns_eye_height()
    {
        var d = FrameFloorPolicy.Decide(FloorMeasureMode.Probe,
            new[] { Ctl(-1.70f), Ctl(-0.20f) }, hmdRawY: -0.10f, hmdValid: true, storedEyeHeight: 0);
        Assert.True(d.ShouldCommit);
        Assert.Equal(-1.70f, d.FloorY, 3);
        Assert.Equal(1.60, d.NewEyeHeight!.Value, 3);   // hmdRawY - floorY = -0.10 - (-1.70)
    }

    [Fact]
    public void Probe_ignores_foot_trackers_even_when_lower()
    {
        // A worn tracker at ankle height (-1.75) sits below the floored controller (-1.70); must be ignored.
        var d = FrameFloorPolicy.Decide(FloorMeasureMode.Probe,
            new[] { Trk(-1.75f), Ctl(-1.70f) }, hmdRawY: -0.10f, hmdValid: true, storedEyeHeight: 0);
        Assert.Equal(-1.70f, d.FloorY, 3);
    }

    [Fact]
    public void Probe_with_no_controller_below_the_hmd_is_a_noop()
    {
        var d = FrameFloorPolicy.Decide(FloorMeasureMode.Probe,
            new[] { Ctl(-0.30f) }, hmdRawY: -0.10f, hmdValid: true, storedEyeHeight: 0); // 0.2 m below < 0.5 threshold
        Assert.False(d.ShouldCommit);
        Assert.Contains("floor", d.NoOpReason!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Standing_uses_stored_eye_height()
    {
        var d = FrameFloorPolicy.Decide(FloorMeasureMode.Standing,
            Array.Empty<DevicePose>(), hmdRawY: 0.20f, hmdValid: true, storedEyeHeight: 1.60);
        Assert.True(d.ShouldCommit);
        Assert.Equal(-1.40f, d.FloorY, 3);              // hmdRawY - eyeHeight
        Assert.Null(d.NewEyeHeight);                     // standing never re-learns
    }

    [Fact]
    public void Standing_without_a_learned_eye_height_is_a_noop()
    {
        var d = FrameFloorPolicy.Decide(FloorMeasureMode.Standing,
            Array.Empty<DevicePose>(), hmdRawY: 0.20f, hmdValid: true, storedEyeHeight: 0);
        Assert.False(d.ShouldCommit);
        Assert.Contains("probe", d.NoOpReason!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void An_invalid_hmd_pose_is_a_noop_for_both_modes()
    {
        foreach (var mode in new[] { FloorMeasureMode.Probe, FloorMeasureMode.Standing })
            Assert.False(FrameFloorPolicy.Decide(mode, new[] { Ctl(-1.7f) }, 0f, hmdValid: false, 1.6).ShouldCommit);
    }
}
