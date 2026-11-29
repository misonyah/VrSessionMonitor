using System.Runtime.InteropServices;
using Valve.VR;

namespace VrSessionMonitor.Modules.Frame;

/// <summary>
/// The <c>--playspace-mover</c> child process: a resident OpenVR loop that lets the user grab the
/// playspace with both triggers (legacy grip OR the back buttons bound to the "Playspace Move"
/// action) and drag it in three axes, committing to the live chaperone so the move holds.
///
/// RUNS IN A CHILD PROCESS, deliberately — same reasoning as <see cref="FrameFloorMeasure"/> and
/// <see cref="Modules.Battery.BatteryProbe"/>: OpenVR's interop has taken this whole application down
/// with an uncatchable native access violation, so the resident OpenVR loop must live in a process
/// nothing depends on. The tray never links or initializes OpenVR for this; the supervisor
/// (<see cref="FramePlayspaceMoverSupervisor"/>) starts and kills this child.
///
/// Floor-agnostic: it only shifts the EXISTING standing pose (read, add delta, commit). Setting the
/// floor HEIGHT is the separate FrameFloor feature's job; the two compose (floor with the avatar
/// button, reposition with the triggers). There is no auto-recenter — standing still never snaps you
/// back.
/// </summary>
public static class FramePlayspaceMover
{
    private static void Log(string s) =>
        Console.Error.WriteLine($"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [FrameMover] {s}");

    /// <summary>Entered from <c>VrSessionMonitor.exe --playspace-mover &lt;dllPath&gt; &lt;speed&gt; &lt;intervalMs&gt;</c>.
    /// Loops until the process is killed; returns only on an unrecoverable setup error.</summary>
    public static int RunAsChildProcess(string openVrApiDllPath, double speed, int intervalMs, double smoothing)
    {
        OpenVrNativeGate.HookApiResolver(openVrApiDllPath);
        var ms = Math.Clamp(intervalMs, 10, 250);

        while (true)
        {
            if (!Connect()) { Thread.Sleep(5000); continue; }
            try { RunLoop((float)speed, ms, (float)smoothing); }
            catch (Exception ex) { Log($"loop ended: {ex.Message}"); }
            finally { try { OpenVR.Shutdown(); } catch { /* best effort */ } }
            Thread.Sleep(3000);   // SteamVR likely stopped/restarting; reconnect
        }
    }

    private static bool Connect()
    {
        var e = EVRInitError.None;
        OpenVR.Init(ref e, EVRApplicationType.VRApplication_Background);
        if (e == EVRInitError.None) return true;
        Log($"OpenVR init: {e}");
        return false;
    }

    private static void RunLoop(float speed, int intervalMs, float smoothing)
    {
        var sys = OpenVR.System;
        var cs = OpenVR.ChaperoneSetup;
        var inp = OpenVR.Input;
        if (sys is null || cs is null || inp is null) { Log("OpenVR interfaces unavailable."); return; }

        var stateSize = (uint)Marshal.SizeOf(typeof(VRControllerState_t));
        var gripMask = 1u << (int)EVRButtonId.k_EButton_Grip;

        // Modern SteamVR Input so the Frame's back buttons (/input/bumper — NOT a legacy button) can
        // drive the move, and so input still arrives while the dashboard/an overlay has focus: an
        // action set at overlay-GLOBAL priority is read over the dashboard, which legacy input is not.
        ulong moveSet = 0, moveAction = 0, leftSrc = 0, rightSrc = 0;
        var manifest = Path.Combine(AppContext.BaseDirectory, "PlayspaceMoverActions", "actions.json");
        var me = inp.SetActionManifestPath(manifest);
        var e1 = inp.GetActionSetHandle("/actions/move", ref moveSet);
        var e2 = inp.GetActionHandle("/actions/move/in/Move", ref moveAction);
        inp.GetInputSourceHandle("/user/hand/left", ref leftSrc);
        inp.GetInputSourceHandle("/user/hand/right", ref rightSrc);
        var actions = me == EVRInputError.None && e1 == EVRInputError.None && e2 == EVRInputError.None && moveAction != 0;
        Log($"action input: manifest={me} set={e1} action={e2} -> {(actions ? "enabled (back buttons)" : "grips only")}");

        var activeSets = new[]
        {
            new VRActiveActionSet_t
            {
                ulActionSet = moveSet,
                ulRestrictedToDevice = OpenVR.k_ulInvalidInputValueHandle,
                nPriority = OpenVR.k_nActionSetOverlayGlobalPriorityMin,
            }
        };
        var activeSetSize = (uint)Marshal.SizeOf(typeof(VRActiveActionSet_t));
        var digitalSize = (uint)Marshal.SizeOf(typeof(InputDigitalActionData_t));

        bool ActionHeld(ulong src)
        {
            if (!actions) return false;
            var d = new InputDigitalActionData_t();
            if (inp.GetDigitalActionData(moveAction, ref d, digitalSize, src) != EVRInputError.None) return false;
            return d.bActive && d.bState;
        }
        bool GripHeld(ETrackedControllerRole role)
        {
            var idx = sys.GetTrackedDeviceIndexForControllerRole(role);
            if (idx == OpenVR.k_unTrackedDeviceIndexInvalid) return false;
            var st = new VRControllerState_t();
            if (!sys.GetControllerState(idx, ref st, stateSize)) return false;
            return (st.ulButtonPressed & gripMask) != 0;
        }
        bool HandHeld(ETrackedControllerRole role, ulong src) => GripHeld(role) || ActionHeld(src);

        // Hand position in the RAW universe: frame-stable, so a drag delta measured here does not feed
        // back on itself as the standing origin shifts.
        bool HandRaw(ETrackedControllerRole role, out float x, out float y, out float z)
        {
            x = y = z = 0;
            var idx = sys.GetTrackedDeviceIndexForControllerRole(role);
            if (idx == OpenVR.k_unTrackedDeviceIndexInvalid) return false;
            var poses = new TrackedDevicePose_t[OpenVR.k_unMaxTrackedDeviceCount];
            sys.GetDeviceToAbsoluteTrackingPose(ETrackingUniverseOrigin.TrackingUniverseRawAndUncalibrated, 0f, poses);
            if (!poses[idx].bPoseIsValid) return false;
            x = poses[idx].mDeviceToAbsoluteTracking.m3;
            y = poses[idx].mDeviceToAbsoluteTracking.m7;
            z = poses[idx].mDeviceToAbsoluteTracking.m11;
            return true;
        }

        HmdMatrix34_t WorkingStanding() { var m = new HmdMatrix34_t(); cs.GetWorkingStandingZeroPoseToRawTrackingPose(ref m); return m; }

        // Full working-set commit done once per grab: a standing-only commit is rejected by SteamVR
        // when the working copy has no play area + bounds (the Frame's junk universe), so seed a
        // default box ONLY in that case. A real, configured room-scale chaperone is left untouched —
        // overwriting a stranger's bounds with our box would wreck their playspace. After this, the
        // per-frame moves rewrite only the zero poses (rewriting bounds every frame is what made the
        // drag stutter). The standing pose is committed AS-IS — this never sets the floor height
        // (that's FrameFloor's job).
        void CommitFull(HmdMatrix34_t pose)
        {
            float sx = 0, sz = 0;
            var haveSize = cs.GetWorkingPlayAreaSize(ref sx, ref sz) && sx > 0 && sz > 0;
            cs.GetWorkingCollisionBoundsInfo(out var existing);
            var haveQuads = existing is { Length: > 0 };

            if (!haveSize || !haveQuads)
            {
                const float hx = 1.5f, hz = 1.125f, top = 2.43f, bot = 0f;
                HmdVector3_t V(float x, float y, float z) => new() { v0 = x, v1 = y, v2 = z };
                HmdQuad_t Q(HmdVector3_t a, HmdVector3_t b, HmdVector3_t c, HmdVector3_t d) =>
                    new() { vCorners0 = a, vCorners1 = b, vCorners2 = c, vCorners3 = d };
                cs.SetWorkingPlayAreaSize(hx * 2, hz * 2);
                cs.SetWorkingCollisionBoundsInfo(new[]
                {
                    Q(V(-hx, bot, -hz), V(-hx, top, -hz), V(-hx, top, hz), V(-hx, bot, hz)),
                    Q(V(-hx, bot, hz), V(-hx, top, hz), V(hx, top, hz), V(hx, bot, hz)),
                    Q(V(hx, bot, hz), V(hx, top, hz), V(hx, top, -hz), V(hx, bot, -hz)),
                    Q(V(hx, bot, -hz), V(hx, top, -hz), V(-hx, top, -hz), V(-hx, bot, -hz)),
                });
            }

            cs.SetWorkingStandingZeroPoseToRawTrackingPose(ref pose);
            cs.SetWorkingSeatedZeroPoseToRawTrackingPose(ref pose);
            cs.CommitWorkingCopy(EChaperoneConfigFile.Live);
        }
        void CommitPoseOnly(HmdMatrix34_t pose)
        {
            cs.SetWorkingStandingZeroPoseToRawTrackingPose(ref pose);
            cs.SetWorkingSeatedZeroPoseToRawTrackingPose(ref pose);
            cs.CommitWorkingCopy(EChaperoneConfigFile.Live);
        }

        var policy = new PlayspaceMoverPolicy(speed, smoothing);
        Log($"running: hold both triggers (grips or bound back buttons) to move; release to lock (poll {intervalMs} ms, smoothing {smoothing:F2}).");

        while (true)
        {
            Thread.Sleep(intervalMs);
            if (actions) inp.UpdateActionState(activeSets, activeSetSize);

            var l = HandRaw(ETrackedControllerRole.LeftHand, out var lx, out var ly, out var lz);
            var r = HandRaw(ETrackedControllerRole.RightHand, out var rx, out var ry, out var rz);
            var both = HandHeld(ETrackedControllerRole.LeftHand, leftSrc) && HandHeld(ETrackedControllerRole.RightHand, rightSrc);
            var mid = new Vec3((lx + rx) / 2, (ly + ry) / 2, (lz + rz) / 2);

            var cmd = policy.Step(both, l && r, mid);
            switch (cmd.Kind)
            {
                case MoveKind.Grab:
                    CommitFull(WorkingStanding());   // seed bounds for the pose-only commits that follow
                    break;
                case MoveKind.Move:
                    var m = WorkingStanding();
                    m.m3 += cmd.Dx; m.m7 += cmd.Dy; m.m11 += cmd.Dz;
                    CommitPoseOnly(m);
                    break;
                case MoveKind.Release:
                    var f = WorkingStanding();
                    Log($"locked T=[{f.m3:F3},{f.m7:F3},{f.m11:F3}]");
                    break;
            }
        }
    }
}
