using System.Text;
using System.Text.Json;
using Valve.VR;

namespace VrSessionMonitor.Modules.Floor;

/// <summary>
/// The <c>--floor-measure</c> child process. Reads tracked-device poses in RAW tracking space via
/// the managed Valve.VR binding, runs <see cref="FrameFloorPolicy"/>, and commits the chaperone
/// working set (the daemon's ApplyFix) with the measured floorY. Writes exactly one
/// <see cref="FloorMeasureResult"/> as JSON to stdout.
///
/// RUNS IN A CHILD PROCESS, deliberately — the same reasoning as <see cref="Modules.Battery.BatteryProbe"/>:
/// OpenVR's function-table interop has crashed this whole application with an unhandled native access
/// violation that no try/catch can catch, so the only real protection is for it to land in a
/// throwaway process. The tray process never links or initializes OpenVR for this feature.
/// </summary>
public static class FrameFloorMeasure
{
    /// <summary>Entered from <c>VrSessionMonitor.exe --floor-measure &lt;mode&gt; &lt;eyeHeight&gt; &lt;dllPath&gt;</c>.
    /// Prints one JSON line and returns 0; the parent reads the JSON Status, not the exit code.</summary>
    public static int RunAsChildProcess(FloorMeasureMode mode, double storedEyeHeight, string openVrApiDllPath)
    {
        try
        {
            Console.OutputEncoding = Encoding.UTF8;
            var result = Measure(mode, storedEyeHeight, openVrApiDllPath);
            Console.WriteLine(JsonSerializer.Serialize(result));
            return 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine(JsonSerializer.Serialize(new FloorMeasureResult("failed", 0, null, ex.Message)));
            return 0;
        }
    }

    private static FloorMeasureResult Measure(FloorMeasureMode mode, double storedEyeHeight, string openVrApiDllPath)
    {
        // A plain LoadLibrary of the Steam path does NOT satisfy .NET's bare-name P/Invoke resolution
        // (it threw DllNotFoundException unless openvr_api.dll sat next to the exe); a DllImportResolver
        // pointed at the absolute path does.
        OpenVrNativeGate.HookApiResolver(openVrApiDllPath);

        var initError = EVRInitError.None;
        OpenVR.Init(ref initError, EVRApplicationType.VRApplication_Background);
        if (initError != EVRInitError.None)
        {
            // These mean "no running SteamVR to talk to"; anything else is a real fault worth seeing.
            var notRunning = initError is EVRInitError.Init_NoServerForBackgroundApp
                or EVRInitError.Init_PathRegistryNotFound
                or EVRInitError.Init_NoServerForAppContainer
                or EVRInitError.Init_HmdNotFound
                or EVRInitError.Init_HmdNotFoundPresenceFailed;
            return new FloorMeasureResult("failed", 0, null,
                notRunning ? "SteamVR isn't running." : $"OpenVR init failed: {initError}");
        }

        try
        {
            var sys = OpenVR.System;
            var cs = OpenVR.ChaperoneSetup;
            if (sys is null || cs is null)
                return new FloorMeasureResult("failed", 0, null, "OpenVR interfaces are unavailable.");

            var poses = new TrackedDevicePose_t[OpenVR.k_unMaxTrackedDeviceCount];
            sys.GetDeviceToAbsoluteTrackingPose(ETrackingUniverseOrigin.TrackingUniverseRawAndUncalibrated, 0f, poses);

            var hmd = poses[OpenVR.k_unTrackedDeviceIndex_Hmd];
            var hmdRawY = hmd.mDeviceToAbsoluteTracking.m7;
            var hmdValid = hmd.bPoseIsValid;

            var devicePoses = new List<DevicePose>((int)OpenVR.k_unMaxTrackedDeviceCount);
            for (uint i = 0; i < OpenVR.k_unMaxTrackedDeviceCount; i++)
            {
                var p = poses[i];
                devicePoses.Add(new DevicePose(i, (int)sys.GetTrackedDeviceClass(i), p.bPoseIsValid, p.mDeviceToAbsoluteTracking.m7));
            }

            var decision = FrameFloorPolicy.Decide(mode, devicePoses, hmdRawY, hmdValid, storedEyeHeight);
            if (!decision.ShouldCommit)
                return new FloorMeasureResult("noop", 0, null, decision.NoOpReason);

            ApplyFix(cs, decision.FloorY);
            return new FloorMeasureResult("committed", decision.FloorY, decision.NewEyeHeight, null);
        }
        finally
        {
            try { OpenVR.Shutdown(); } catch { /* best effort */ }
        }
    }

    /// <summary>Commits a full chaperone working set (play area + collision bounds + standing/seated
    /// zero pose) with the measured raw-space floorY. Lifted from SteamFrameFloorFix's ApplyFix: a
    /// standing-only commit is rejected by SteamVR and stays in Error, so the bounds and play area
    /// are required for the floor to take.</summary>
    private static void ApplyFix(CVRChaperoneSetup cs, float floorY)
    {
        const float hx = 1.5f, hz = 1.125f;   // 3.0 x 2.25 m play area
        cs.SetWorkingPlayAreaSize(hx * 2, hz * 2);

        const float top = 2.43f, bot = 0f;
        HmdVector3_t V(float x, float y, float z) => new() { v0 = x, v1 = y, v2 = z };
        HmdQuad_t Q(HmdVector3_t a, HmdVector3_t b, HmdVector3_t c, HmdVector3_t d) =>
            new() { vCorners0 = a, vCorners1 = b, vCorners2 = c, vCorners3 = d };
        var quads = new[]
        {
            Q(V(-hx, bot, -hz), V(-hx, top, -hz), V(-hx, top, hz), V(-hx, bot, hz)),
            Q(V(-hx, bot, hz), V(-hx, top, hz), V(hx, top, hz), V(hx, bot, hz)),
            Q(V(hx, bot, hz), V(hx, top, hz), V(hx, top, -hz), V(hx, bot, -hz)),
            Q(V(hx, bot, -hz), V(hx, top, -hz), V(-hx, top, -hz), V(-hx, bot, -hz)),
        };
        cs.SetWorkingCollisionBoundsInfo(quads);

        var m = new HmdMatrix34_t { m0 = 1, m5 = 1, m10 = 1, m7 = floorY };
        cs.SetWorkingStandingZeroPoseToRawTrackingPose(ref m);
        cs.SetWorkingSeatedZeroPoseToRawTrackingPose(ref m);
        cs.CommitWorkingCopy(EChaperoneConfigFile.Live);
    }
}
