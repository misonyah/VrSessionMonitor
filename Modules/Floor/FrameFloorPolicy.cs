namespace VrSessionMonitor.Modules.Floor;

/// <summary>Which measurement the OSC button asked for.</summary>
public enum FloorMeasureMode
{
    /// <summary>Lay a controller on the ground; commit the floor at its measured height.</summary>
    Probe,

    /// <summary>Stand upright; commit the floor at HMD height minus the learned eye-height.</summary>
    Standing,
}

/// <summary>One tracked device as the measurement child read it, in RAW tracking space.
/// <paramref name="DeviceClass"/> is OpenVR's ETrackedDeviceClass int (HMD = 1, Controller = 2,
/// GenericTracker = 3).</summary>
public readonly record struct DevicePose(uint Index, int DeviceClass, bool Valid, float RawY);

/// <summary>The policy's verdict: commit a floor (optionally learning a new eye-height), or do
/// nothing and say why.</summary>
public readonly record struct FloorDecision(bool ShouldCommit, float FloorY, double? NewEyeHeight, string? NoOpReason)
{
    public static FloorDecision Commit(float floorY, double? newEyeHeight) => new(true, floorY, newEyeHeight, null);
    public static FloorDecision NoOp(string reason) => new(false, 0f, null, reason);
}

/// <summary>
/// Chooses the floor Y to commit, or refuses with a reason. Pure and device-agnostic so it can be
/// unit-tested without OpenVR: the measurement child reads real poses in raw tracking space and
/// hands them here, and commits whatever this returns.
///
/// Everything is RAW tracking space, because the chaperone commit writes the floor as the raw-space
/// translation of the standing zero pose. Measuring in the standing universe would re-floor at eye
/// level on the second press (the standing universe already carries the committed floor), which is
/// the exact bug this feature removes.
/// </summary>
public static class FrameFloorPolicy
{
    /// <summary>OpenVR ETrackedDeviceClass.Controller. Only controllers are eligible as the floor
    /// probe, so a worn SlimeVR foot tracker at ankle height is never read as the floor.</summary>
    public const int ControllerClass = 2;

    /// <summary>A probe device must be at least this far below the HMD to count as "on the floor",
    /// so a controller held at waist height is not mistaken for the ground.</summary>
    public const float DefaultBelowHmdThresholdMeters = 0.5f;

    public static FloorDecision Decide(
        FloorMeasureMode mode,
        IReadOnlyList<DevicePose> poses,
        float hmdRawY,
        bool hmdValid,
        double storedEyeHeight,
        float belowHmdThreshold = DefaultBelowHmdThresholdMeters)
    {
        if (!hmdValid) return FloorDecision.NoOp("Can't measure — the headset isn't tracking yet.");

        if (mode == FloorMeasureMode.Probe)
        {
            var eligible = poses
                .Where(p => p.Valid && p.DeviceClass == ControllerClass && p.RawY < hmdRawY - belowHmdThreshold)
                .ToList();
            if (eligible.Count == 0)
                return FloorDecision.NoOp("Put a controller on the floor first, then press again.");

            var floorY = eligible.Min(p => p.RawY);
            return FloorDecision.Commit(floorY, hmdRawY - floorY);
        }

        // Standing.
        if (storedEyeHeight <= 0)
            return FloorDecision.NoOp("Do a floor probe once first so I know your height.");

        return FloorDecision.Commit((float)(hmdRawY - storedEyeHeight), null);
    }
}
