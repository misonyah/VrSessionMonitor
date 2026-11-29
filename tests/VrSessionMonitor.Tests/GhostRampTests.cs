using VrSessionMonitor.Modules.Frame;
using Xunit;

namespace VrSessionMonitor.Tests;

/// <summary>
/// The ghost-shader fade ramp: while "flying" (lock-mode playspace locomotion through geometry) the
/// value climbs toward 1 over <c>rampSeconds</c>; when not flying it falls back toward 0 at the same
/// rate. The value drives a VRChat avatar OSC float that fades the avatar transparent, so the feel
/// (how fast it fades in/out, that it never over/undershoots) is pinned here rather than in the
/// OpenVR child loop.
/// </summary>
public class GhostRampTests
{
    [Fact]
    public void Starts_at_zero()
    {
        var g = new GhostRamp(rampSeconds: 1.0);
        Assert.Equal(0f, g.Value);
    }

    [Fact]
    public void Flying_ramps_up_toward_one()
    {
        var g = new GhostRamp(rampSeconds: 1.0);
        var v1 = g.Step(flying: true, dtSeconds: 0.25);
        Assert.Equal(0.25f, v1, 3);
        var v2 = g.Step(flying: true, dtSeconds: 0.25);
        Assert.Equal(0.50f, v2, 3);
    }

    [Fact]
    public void Flying_reaches_and_holds_at_one()
    {
        var g = new GhostRamp(rampSeconds: 1.0);
        g.Step(flying: true, dtSeconds: 1.0);
        Assert.Equal(1f, g.Value, 3);
        // Clamps — further flying never exceeds 1.
        g.Step(flying: true, dtSeconds: 1.0);
        Assert.Equal(1f, g.Value, 3);
    }

    [Fact]
    public void Not_flying_ramps_back_down_to_zero()
    {
        var g = new GhostRamp(rampSeconds: 1.0);
        g.Step(flying: true, dtSeconds: 1.0);   // at 1.0
        var v = g.Step(flying: false, dtSeconds: 0.25);
        Assert.Equal(0.75f, v, 3);
        g.Step(flying: false, dtSeconds: 1.0);  // clamps at 0
        Assert.Equal(0f, g.Value, 3);
    }

    [Fact]
    public void Zero_ramp_seconds_snaps_instantly()
    {
        var g = new GhostRamp(rampSeconds: 0.0);
        Assert.Equal(1f, g.Step(flying: true, dtSeconds: 0.001), 3);
        Assert.Equal(0f, g.Step(flying: false, dtSeconds: 0.001), 3);
    }
}
