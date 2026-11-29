namespace VrSessionMonitor.Modules.Frame;

/// <summary>
/// A 0..1 fade value that climbs toward 1 while "flying" (lock-mode playspace locomotion through
/// world geometry) and falls back toward 0 otherwise, both at a rate of 1/<c>rampSeconds</c> per
/// second. Pure and OpenVR-free so the feel is unit-testable; the child loop steps it each tick and
/// pushes the value to a VRChat avatar OSC float that fades the avatar transparent (the "ghost"
/// effect) as you pass through walls. A <c>rampSeconds</c> of 0 snaps instantly.
/// </summary>
public sealed class GhostRamp
{
    private readonly double _rampSeconds;

    public GhostRamp(double rampSeconds) => _rampSeconds = Math.Max(0.0, rampSeconds);

    /// <summary>Current fade value in [0,1].</summary>
    public float Value { get; private set; }

    /// <summary>Advances the fade toward 1 (flying) or 0 (not) by <paramref name="dtSeconds"/> worth
    /// of ramp, clamped to [0,1], and returns the new value.</summary>
    public float Step(bool flying, double dtSeconds)
    {
        var target = flying ? 1f : 0f;
        if (_rampSeconds <= 0.0 || dtSeconds <= 0.0)
        {
            Value = target;
            return Value;
        }

        var stepAmount = (float)(dtSeconds / _rampSeconds);
        if (Value < target) Value = Math.Min(target, Value + stepAmount);
        else if (Value > target) Value = Math.Max(target, Value - stepAmount);
        return Value;
    }
}
