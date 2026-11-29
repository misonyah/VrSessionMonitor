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

    /// <summary>Entered from <c>VrSessionMonitor.exe --playspace-mover &lt;dllPath&gt; &lt;speed&gt; &lt;intervalMs&gt;
    /// &lt;smoothing&gt; &lt;lockParam&gt; &lt;oscPort&gt;</c>. Loops until the process is killed; returns only on an
    /// unrecoverable setup error.</summary>
    public static int RunAsChildProcess(string openVrApiDllPath, double speed, int intervalMs, double smoothing,
        string lockParam, int oscPort)
    {
        OpenVrNativeGate.HookApiResolver(openVrApiDllPath);
        var ms = Math.Clamp(intervalMs, 10, 250);

        while (true)
        {
            if (!Connect()) { Thread.Sleep(5000); continue; }
            try { RunLoop((float)speed, ms, (float)smoothing, lockParam, oscPort); }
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

    private static void RunLoop(float speed, int intervalMs, float smoothing, string lockParam, int oscPort)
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

        // "Home" = the standing pose when this session's loop started, so a reset gesture puts the
        // playspace back where it was before any dragging this run — the "reset offset" the user wants.
        var home = WorkingStanding();
        var lockMode = false;    // armed by the 1 s hold; makes a drag send the GGL freeze over OSC
        var frozen = false;      // whether we have an outstanding OSC freeze to clear
        var oscParam = string.IsNullOrWhiteSpace(lockParam) ? "" : "/avatar/parameters/" + lockParam.Trim();
        var oscOk = oscParam.Length > 0;

        void Freeze()   { if (oscOk && !frozen) { SendBool(oscPort, oscParam, true); frozen = true; Log($"anchor ON ({oscParam})"); } }
        void Unfreeze() { if (oscOk && frozen) { SendBool(oscPort, oscParam, false); frozen = false; Log("anchor off"); } }

        Log($"running: hold both to drag; hold both still ~1s = lock mode, ~3s = reset " +
            $"(poll {intervalMs} ms, smoothing {smoothing:F2}, lockParam '{lockParam}', oscPort {oscPort}).");

        while (true)
        {
            Thread.Sleep(intervalMs);
            if (actions) inp.UpdateActionState(activeSets, activeSetSize);

            var l = HandRaw(ETrackedControllerRole.LeftHand, out var lx, out var ly, out var lz);
            var r = HandRaw(ETrackedControllerRole.RightHand, out var rx, out var ry, out var rz);
            var both = HandHeld(ETrackedControllerRole.LeftHand, leftSrc) && HandHeld(ETrackedControllerRole.RightHand, rightSrc);
            var mid = new Vec3((lx + rx) / 2, (ly + ry) / 2, (lz + rz) / 2);
            var heading = MathF.Atan2(rz - lz, rx - lx);   // yaw of the left→right hand line in the XZ plane
            var now = Environment.TickCount64 / 1000.0;

            var tick = policy.Step(both, l && r, mid, heading, now);

            switch (tick.Gesture)
            {
                case GestureEvent.ModeToggle:
                    // Lock mode is a PERSISTENT anchor: toggling it on freezes the avatar and keeps it
                    // frozen across as many drag/release cycles as you like, so you can reposition the
                    // playspace repeatedly while the avatar stays put. Toggle off (or reset) to release.
                    lockMode = !lockMode;
                    if (lockMode) Freeze(); else Unfreeze();
                    Log($"lock mode {(lockMode ? "ON (anchored)" : "off")}");
                    break;
                case GestureEvent.Reset:
                    lockMode = false;
                    Unfreeze();
                    CommitFull(home);            // put the playspace back where the loop started
                    Log($"reset: offset cleared, lock mode off, home T=[{home.m3:F3},{home.m7:F3},{home.m11:F3}]");
                    break;
            }

            switch (tick.Move.Kind)
            {
                case MoveKind.Grab:
                    CommitFull(WorkingStanding());   // seed bounds for the pose-only commits that follow
                    break;
                case MoveKind.Move:
                    var m = WorkingStanding();
                    ApplyYawAboutPivot(ref m, tick.Move.Dyaw, mid.X, mid.Z);   // twist to rotate about the hands
                    m.m3 += tick.Move.Dx; m.m7 += tick.Move.Dy; m.m11 += tick.Move.Dz;
                    CommitPoseOnly(m);
                    break;
                case MoveKind.Release:
                    // The anchor is NOT released here — lock mode persists across drags until you
                    // toggle it off or reset.
                    var f = WorkingStanding();
                    Log($"locked T=[{f.m3:F3},{f.m7:F3},{f.m11:F3}]");
                    break;
            }
        }
    }

    /// <summary>Sends VRChat an OSC input message setting a bool avatar parameter — GoGo Loco's
    /// <c>Go/Stationary</c> by default, which anchors the avatar in world space so it does not snap to
    /// a wall for other players while you drag the playspace through it. VRChat listens for OSC input on
    /// UDP 127.0.0.1:9000 by default; the message is hand-encoded so the child needs no OSC dependency.
    /// Best-effort: a send failure (VRChat not running, OSC off, avatar without the param) is swallowed —
    /// the drag still works, it just won't anchor the avatar.</summary>
    /// <summary>Rotates the standing pose by <paramref name="dyaw"/> radians about the vertical axis,
    /// pivoting on the raw-space point (px,pz) — the hand midpoint — so the world turns around the user
    /// rather than around the tracking origin. Composes onto the existing rotation and translation.</summary>
    private static void ApplyYawAboutPivot(ref HmdMatrix34_t m, float dyaw, float px, float pz)
    {
        if (dyaw == 0f) return;
        var c = MathF.Cos(dyaw);
        var s = MathF.Sin(dyaw);

        // newR = Ry(dyaw) * R  — only the X and Z basis rows change; the Y row is untouched.
        float m0 = c * m.m0 + s * m.m8, m1 = c * m.m1 + s * m.m9, m2 = c * m.m2 + s * m.m10;
        float m8 = -s * m.m0 + c * m.m8, m9 = -s * m.m1 + c * m.m9, m10 = -s * m.m2 + c * m.m10;

        // t' = Ry(dyaw) * (t - P) + P, in XZ only (Y translation unchanged).
        float dx = m.m3 - px, dz = m.m11 - pz;
        float tx = c * dx + s * dz + px;
        float tz = -s * dx + c * dz + pz;

        m.m0 = m0; m.m1 = m1; m.m2 = m2;
        m.m8 = m8; m.m9 = m9; m.m10 = m10;
        m.m3 = tx; m.m11 = tz;
    }

    private static void SendBool(int oscPort, string address, bool value)
    {
        try
        {
            var packet = BuildOscBool(address, value);
            using var udp = new System.Net.Sockets.UdpClient();
            udp.Send(packet, packet.Length, "127.0.0.1", oscPort);
        }
        catch (Exception ex) { Log($"OSC {address}={value} failed: {ex.Message}"); }
    }

    /// <summary>Encodes a minimal OSC message with a single boolean argument: the address padded with
    /// NULs to a 4-byte boundary, then the type tag "," + 'T' (true) or 'F' (false) padded likewise. An
    /// OSC bool carries no argument data — the type tag itself is the value.</summary>
    private static byte[] BuildOscBool(string address, bool value)
    {
        static int Pad4(int n) => (n + 4) & ~3;   // next multiple of 4, always leaving >=1 NUL

        var addr = System.Text.Encoding.ASCII.GetBytes(address);
        var tag = System.Text.Encoding.ASCII.GetBytes(value ? ",T" : ",F");
        var buf = new byte[Pad4(addr.Length) + Pad4(tag.Length)];

        Array.Copy(addr, 0, buf, 0, addr.Length);
        Array.Copy(tag, 0, buf, Pad4(addr.Length), tag.Length);
        return buf;
    }
}
