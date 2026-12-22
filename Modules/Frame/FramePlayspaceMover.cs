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
/// Drags only shift the EXISTING standing pose (read, add delta, commit). Measuring the floor HEIGHT
/// is the separate FrameFloor feature's job; the two compose (floor with the avatar button, reposition
/// with the triggers). There is no auto-recenter — standing still never snaps you back. The one
/// automatic write is the clean-floor heal when SteamVR reports a broken (Error) chaperone, which the
/// Frame causes on every connect; see <see cref="FloorAutoHealPolicy"/>.
/// </summary>
public static class FramePlayspaceMover
{
    private static void Log(string s) =>
        Console.Error.WriteLine($"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [FrameMover] {s}");

    /// <summary>Entered from <c>VrSessionMonitor.exe --playspace-mover &lt;dllPath&gt; &lt;speed&gt; &lt;intervalMs&gt;
    /// &lt;smoothing&gt; &lt;lockParam&gt; &lt;oscPort&gt; &lt;floorY&gt; &lt;notify&gt; &lt;ghostEnabled&gt; &lt;ghostParam&gt;
    /// &lt;ghostRampSeconds&gt;</c>. Loops until the process is killed; returns only on an unrecoverable
    /// setup error.</summary>
    [DllImport("winmm.dll", EntryPoint = "timeBeginPeriod")]
    private static extern uint TimeBeginPeriod(uint ms);

    public static int RunAsChildProcess(string openVrApiDllPath, double speed, int intervalMs, double smoothing,
        string lockParam, int oscPort, double floorY, bool notify,
        bool ghostEnabled, string ghostParam, double ghostRampSeconds)
    {
        FrameOpenVrResolver.Hook(openVrApiDllPath);
        // Raise the Windows timer resolution to 1 ms: the default ~15.6 ms quantum makes Thread.Sleep
        // tick below the headset refresh and unevenly, which reads as judder when committing the pose.
        try { TimeBeginPeriod(1); } catch { /* winmm unavailable: fall back to the coarse timer */ }
        var ms = Math.Clamp(intervalMs, 5, 250);

        // Never drag alongside another playspace mover: both would answer the same grab and the
        // playspace would jump between their poses. Held for the life of this process, on this thread.
        var writer = new PlayspaceWriterLock();
        if (!writer.TryAcquire(TimeSpan.Zero))
        {
            Log("WARNING: another playspace mover is already running (it holds the playspace-writer lock). "
                + "Two movers make the playspace jump; waiting for it to exit before taking over.");
            while (!writer.TryAcquire(TimeSpan.FromSeconds(5))) { }
            Log("the other playspace mover exited; taking over.");
        }

        StartCameraWatch();

        while (true)
        {
            GC.KeepAlive(writer);   // a collected mutex would silently release the lock
            if (!Connect()) { Thread.Sleep(5000); continue; }
            try { RunLoop((float)speed, ms, (float)smoothing, lockParam, oscPort, floorY, notify, ghostEnabled, ghostParam, ghostRampSeconds); }
            catch (Exception ex) { Log($"loop ended: {ex.Message}"); }
            finally { try { OpenVR.Shutdown(); } catch { /* best effort */ } }
            Thread.Sleep(3000);   // SteamVR likely stopped/restarting; reconnect
        }
    }

    // True while VRChat's camera is open in Flying mode (see UserCameraGate). Written by the watch
    // thread, read by the input loop each tick.
    private static volatile bool s_cameraFlying;
    private static readonly VRActiveActionSet_t[] NoActionSets = Array.Empty<VRActiveActionSet_t>();

    /// <summary>Polls VRChat's OSCQuery for the camera state twice a second on a background thread:
    /// an HTTP round trip — and the port sweep after VRChat restarts — must never stall the input tick.
    /// Any failure reads as "not flying", so the mover keeps working without VRChat.</summary>
    private static void StartCameraWatch() =>
        new Thread(CameraWatchLoop) { IsBackground = true, Name = "mover-camera-watch" }.Start();

    private static void CameraWatchLoop()
    {
        int? port = null;
        var nextDiscovery = 0L;
        using var http = new HttpClient { Timeout = TimeSpan.FromMilliseconds(400) };
        while (true)
        {
            Thread.Sleep(500);
            try
            {
                if (port is null)
                {
                    s_cameraFlying = false;
                    if (Environment.TickCount64 < nextDiscovery) continue;
                    nextDiscovery = Environment.TickCount64 + 5000;
                    port = FindVrChatOscQueryPort();
                    if (port is null) continue;
                }
                var mode = OscQueryNode.ParseInt(
                    http.GetStringAsync($"http://127.0.0.1:{port}{UserCameraGate.ModePath}").GetAwaiter().GetResult());
                var flying = OscQueryNode.ParseBool(
                    http.GetStringAsync($"http://127.0.0.1:{port}{UserCameraGate.FlyingPath}").GetAwaiter().GetResult());
                s_cameraFlying = UserCameraGate.BlocksMover(mode, flying);
            }
            catch
            {
                port = null;   // VRChat closed or restarted on a new port: rediscover
                s_cameraFlying = false;
            }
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

    private static void RunLoop(float speed, int intervalMs, float smoothing, string lockParam, int oscPort,
        double floorY, bool notify, bool ghostEnabled, string ghostParam, double ghostRampSeconds)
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
        ulong moveSet = 0, walkSet = 0, moveAction = 0, leftSrc = 0, rightSrc = 0;
        var manifest = Path.Combine(AppContext.BaseDirectory, "PlayspaceMoverActions", "actions.json");
        // Up to ~30 s: SteamVR's input system can still be starting when this child is launched.
        var me = ActionManifestRegistration.Register(() => inp.SetActionManifestPath(manifest), Thread.Sleep,
            maxAttempts: 30, delayMs: 1000);
        var e1 = inp.GetActionSetHandle("/actions/move", ref moveSet);
        var e2 = inp.GetActionHandle("/actions/move/in/Move", ref moveAction);
        inp.GetInputSourceHandle("/user/hand/left", ref leftSrc);
        inp.GetInputSourceHandle("/user/hand/right", ref rightSrc);
        // Sticks live in a SEPARATE action set so it can be activated ONLY in lock mode. A high-priority
        // set that binds the thumbstick suppresses VRChat's own stick wherever it is active, so binding
        // the sticks in the always-on set stole normal walking even when not locked.
        ulong walkAction = 0, turnAction = 0;
        inp.GetActionSetHandle("/actions/walk", ref walkSet);
        inp.GetActionHandle("/actions/walk/in/Walk", ref walkAction);
        inp.GetActionHandle("/actions/walk/in/Turn", ref turnAction);
        var actions = me == EVRInputError.None && e1 == EVRInputError.None && e2 == EVRInputError.None && moveAction != 0;
        Log($"action input: manifest={me} set={e1} action={e2} sticks={(walkSet != 0 && walkAction != 0 && turnAction != 0)} -> {(actions ? "enabled (back buttons)" : "grips only")}");

        VRActiveActionSet_t ActiveSet(ulong set) => new()
        {
            ulActionSet = set,
            ulRestrictedToDevice = OpenVR.k_ulInvalidInputValueHandle,
            nPriority = OpenVR.k_nActionSetOverlayGlobalPriorityMin,
        };
        // Bumpers always active (to catch the lock-toggle gesture); the stick set is added only while
        // locked so VRChat keeps the thumbstick for normal locomotion otherwise.
        var moveOnlySets = new[] { ActiveSet(moveSet) };
        var moveAndWalkSets = new[] { ActiveSet(moveSet), ActiveSet(walkSet) };
        var activeSetSize = (uint)Marshal.SizeOf(typeof(VRActiveActionSet_t));
        var digitalSize = (uint)Marshal.SizeOf(typeof(InputDigitalActionData_t));
        var analogSize = (uint)Marshal.SizeOf(typeof(InputAnalogActionData_t));

        // Reads a vector2 stick action (x,y). Returns false/zeroed if the action is missing or inactive.
        bool Stick(ulong handle, out float x, out float y)
        {
            x = y = 0;
            if (!actions || handle == 0) return false;
            var d = new InputAnalogActionData_t();
            if (inp.GetAnalogActionData(handle, ref d, analogSize, OpenVR.k_ulInvalidInputValueHandle) != EVRInputError.None || !d.bActive)
                return false;
            x = d.x; y = d.y;
            return true;
        }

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

        // One pose buffer, refreshed once per tick (RefreshPoses) and shared by the head/hand readers.
        // Allocating a 64-slot pose array and re-fetching three times per tick at 125 Hz churned the GC
        // into periodic pauses — the hiccup. Read from this instead.
        var poses = new TrackedDevicePose_t[OpenVR.k_unMaxTrackedDeviceCount];
        void RefreshPoses() => sys.GetDeviceToAbsoluteTrackingPose(ETrackingUniverseOrigin.TrackingUniverseRawAndUncalibrated, 0f, poses);

        // Hand position in the RAW universe: frame-stable, so a drag delta measured here does not feed
        // back on itself as the standing origin shifts.
        bool HandRaw(ETrackedControllerRole role, out float x, out float y, out float z)
        {
            x = y = z = 0;
            var idx = sys.GetTrackedDeviceIndexForControllerRole(role);
            if (idx == OpenVR.k_unTrackedDeviceIndexInvalid || !poses[idx].bPoseIsValid) return false;
            x = poses[idx].mDeviceToAbsoluteTracking.m3;
            y = poses[idx].mDeviceToAbsoluteTracking.m7;
            z = poses[idx].mDeviceToAbsoluteTracking.m11;
            return true;
        }

        // The HMD's raw-space position and horizontal look direction, for head-relative stick walking.
        // fwd/right are flattened onto the floor plane and normalised; px/pz are the pivot for turning.
        // Full 3D look direction (fwX,fwY,fwZ, normalised) plus horizontal right (rX,rZ) and the raw
        // pivot (px,pz). The caller flattens the forward for level walking, or uses it whole to fly
        // along the view. OpenVR: a device looks down its -Z; its +X is to the right.
        bool HeadRaw(out float px, out float pz, out float fwX, out float fwY, out float fwZ, out float rX, out float rZ)
        {
            px = pz = fwX = fwY = fwZ = rX = rZ = 0;
            var h = poses[OpenVR.k_unTrackedDeviceIndex_Hmd];
            if (!h.bPoseIsValid) return false;
            var m = h.mDeviceToAbsoluteTracking;
            px = m.m3; pz = m.m11;
            float fx = -m.m2, fy = -m.m6, fz = -m.m10, rx = m.m0, rz = m.m8;
            var fl = MathF.Sqrt(fx * fx + fy * fy + fz * fz);
            var rl = MathF.Sqrt(rx * rx + rz * rz);
            if (fl < 1e-4f || rl < 1e-4f) return false;
            fwX = fx / fl; fwY = fy / fl; fwZ = fz / fl; rX = rx / rl; rZ = rz / rl;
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
        // Lock mode can drive SEVERAL avatar params at once (comma-separated), all set true on lock and
        // false on unlock — e.g. Go/Stationary (anchor + frees the stick) plus a synced FloorCollider
        // disable so the tail stops clipping the floor for everyone while you fly.
        var paramNames = (lockParam ?? "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var oscParams = paramNames.Select(p => "/avatar/parameters/" + p).ToArray();
        var oscOk = oscParams.Length > 0;

        // On (re)start, read the FIRST lock param's CURRENT value over OSCQuery so the mover agrees with
        // reality after a restart that left the avatar anchored (we don't send OSC false on exit).
        var initial = oscOk ? FetchCurrentBool(paramNames[0]) : null;
        var lockMode = initial ?? false;   // armed by the 1 s hold; drives the sticks and the OSC anchor
        var frozen = lockMode;             // whether the OSC anchor params are currently asserted
        if (initial is bool ib) Log($"fetched lock mode on start: {(ib ? "ON (anchored)" : "off")}");

        // SteamVR notification toast on mode changes, rendered by a notification overlay (XSOverlay /
        // OVR Toolkit, if running). Created once; no-op when notifications are off or no provider exists.
        ulong notifyOverlay = 0;
        if (notify) OpenVR.Overlay?.CreateOverlay("vrsm.frame.mover", "VRSM Mover", ref notifyOverlay);
        uint lastNotifyId = 0;   // the previous toast, dismissed before the next so they don't stack
        void Notify(string text)
        {
            if (!notify || notifyOverlay == 0) return;
            try
            {
                var nt = OpenVR.Notifications;
                if (nt is null) return;
                // Dismiss the previous toast first so a quick run of mode changes replaces one toast
                // in place instead of piling several on top of each other.
                if (lastNotifyId != 0) { nt.RemoveNotification(lastNotifyId); lastNotifyId = 0; }
                var bmp = new NotificationBitmap_t();
                uint id = 0;
                nt.CreateNotification(notifyOverlay, 0, EVRNotificationType.Transient, text,
                    EVRNotificationStyle.Application, ref bmp, ref id);
                lastNotifyId = id;
            }
            catch { /* no notification provider available */ }
        }
        if (initial is bool ib2) Notify($"Frame mover: lock {(ib2 ? "ON" : "off")}");

        void SetAll(bool on) { foreach (var p in oscParams) SendBool(oscPort, p, on); }
        void Freeze()   { if (oscOk && !frozen) { SetAll(true); frozen = true; Log($"anchor ON ({string.Join(", ", oscParams)})"); } }
        void Unfreeze() { if (oscOk && frozen) { SetAll(false); frozen = false; Log("anchor off"); } }

        // Reset target: a CLEAN floor pose — identity rotation, X/Z recentred to 0, floor height Y. This
        // is what reliably un-sticks you, unlike snapping back to a drifted captured pose.
        HmdMatrix34_t CleanFloor() => new() { m0 = 1, m5 = 1, m10 = 1, m7 = (float)floorY };

        // Stick locomotion while anchored (the VrTestRoom model): left stick slides the playspace
        // head-relative, right stick turns (X) and rises/sinks (Y). Active ONLY in lock mode — there
        // Go/Stationary has suppressed VRChat's own stick-walk, so the stick is free to drive us and
        // the motion is a playspace shift (uncollided, through walls). Speeds are deliberate constants.
        const float stickMove = 6.0f;      // m/s at full deflection
        const float stickTurn = 1.92f;     // rad/s (~110°/s)
        const float stickRise = 3.5f;      // m/s vertical
        const float stickDead = 0.15f;
        const float stickEase = 0.35f;     // per-tick low-pass on stick input → smoother accel/stop
        const float sprintMult = 3.0f;     // walk-stick speed multiplier while sprinting (→ 18 m/s)
        var prevNow = 0.0;
        float swx = 0, swy = 0, stx = 0, sty = 0;   // eased stick values

        // Double-flick the walk stick (push, release, push again quickly) to sprint: while sprinting the
        // whole walk-stick translation is multiplied by sprintMult, and it holds until the stick centers.
        // Fed the RAW (deadzoned) walk-stick magnitude so the flick is crisp; turn and vertical rise are
        // separate sticks and unaffected.
        var sprint = new SprintFlick();

        // "Ghost" fade: while flying (lock-mode stick locomotion that slides the playspace through
        // world geometry) ramp an avatar OSC float 0→1 so a Poiyomi fade/dissolve goes transparent as
        // you pass through walls; ramp back to 0 when you stop. The avatar can't sense world geometry
        // itself (VRC Contacts only fire against other avatars), so the mover — which knows the fly
        // state — drives it. Sent only when the quantised value changes, so a still avatar is silent.
        var ghost = ghostEnabled && !string.IsNullOrWhiteSpace(ghostParam) ? new GhostRamp(ghostRampSeconds) : null;
        var ghostAddr = "/avatar/parameters/" + (ghostParam ?? "").Trim();
        float lastGhostSent = -1f;

        Log($"running: hold both to drag; hold both still ~1s = lock mode, ~3s = reset; " +
            $"in lock mode the sticks walk/turn, right-stick vertical needs the right bumper, " +
            $"double-flick the walk stick to sprint {sprintMult:F0}x " +
            $"(poll {intervalMs} ms, smoothing {smoothing:F2}, lockParams '{string.Join(",", paramNames)}', " +
            $"oscPort {oscPort}, floorY {floorY}, notify {notify}, " +
            $"ghost {(ghost is not null ? $"'{ghostParam}' ramp {ghostRampSeconds:F2}s" : "off")}).");

        // Startup auto-heal: if a crashed/killed previous instance left the playspace offset so the head
        // sits underground or absurdly high (standing height outside a plausible 0–3 m), snap to a clean
        // floor so you are never stranded with no mover to reset. A normal setup (eye height ~1–1.8 m)
        // passes untouched.
        RefreshPoses();
        var hmd0 = poses[OpenVR.k_unTrackedDeviceIndex_Hmd];
        if (hmd0.bPoseIsValid)
        {
            var standingY = hmd0.mDeviceToAbsoluteTracking.m7 - WorkingStanding().m7;
            if (standingY < 0f || standingY > 3f)
            {
                CommitFull(CleanFloor());
                Log($"startup auto-heal: standing height {standingY:F2} m implausible → clean floor (Y={floorY})");
                Notify("Frame mover: reset to floor");
            }
        }

        // Connect auto-heal: the Frame's driver mints a chaperone universe with no standing zero pose on
        // every connect (CalibrationState Error_*, floor at eye level, room-setup nag). Polled about once
        // a second; FloorAutoHealPolicy waits for tracking, skips mid-drag and backs off on rejection.
        var chaperone = OpenVR.Chaperone;
        var autoHeal = new FloorAutoHealPolicy();
        var nextCalibrationCheck = 0.0;
        var cameraPaused = false;

        while (true)
        {
            Thread.Sleep(intervalMs);
            // VRChat's camera Flying mode steers with the bumpers and sticks: while it is on, activate no
            // action set (so VRChat gets every input) and ignore grabs. Lock mode and its anchor are kept.
            var paused = s_cameraFlying;
            if (paused != cameraPaused)
            {
                cameraPaused = paused;
                Log(paused ? "VRChat camera is flying: mover input paused" : "VRChat camera stopped flying: mover input resumed");
                Notify(paused ? "Frame mover: paused for camera" : "Frame mover: resumed");
                if (paused) swx = swy = stx = sty = 0;   // no leftover stick glide on resume
            }
            // Capture the stick set only while locked, so VRChat keeps the thumbstick for walking otherwise.
            if (actions) inp.UpdateActionState(paused ? NoActionSets : lockMode ? moveAndWalkSets : moveOnlySets, activeSetSize);
            RefreshPoses();   // one native pose read per tick; HandRaw/HeadRaw just index the buffer

            var l = HandRaw(ETrackedControllerRole.LeftHand, out var lx, out var ly, out var lz);
            var r = HandRaw(ETrackedControllerRole.RightHand, out var rx, out var ry, out var rz);
            var leftHeld = !paused && HandHeld(ETrackedControllerRole.LeftHand, leftSrc);
            var rightHeld = !paused && HandHeld(ETrackedControllerRole.RightHand, rightSrc);
            var both = leftHeld && rightHeld;
            var mid = new Vec3((lx + rx) / 2, (ly + ry) / 2, (lz + rz) / 2);
            var heading = MathF.Atan2(rz - lz, rx - lx);   // yaw of the left→right hand line in the XZ plane
            var now = Environment.TickCount64 / 1000.0;
            var dt = prevNow <= 0 ? 0.0 : Math.Clamp(now - prevNow, 0.0, 0.1);
            prevNow = now;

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
                    Notify($"Frame mover: lock {(lockMode ? "ON" : "off")}");
                    break;
                case GestureEvent.Reset:
                    lockMode = false;
                    Unfreeze();
                    CommitFull(CleanFloor());    // snap to a clean floor pose: identity rot, X/Z 0, floor Y
                    Log($"reset: clean floor, lock mode off (floorY={floorY})");
                    Notify("Frame mover: reset to floor");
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

            if (chaperone is not null && now >= nextCalibrationCheck)
            {
                nextCalibrationCheck = now + 1.0;
                var calibration = chaperone.GetCalibrationState();
                var hmdValid = poses[OpenVR.k_unTrackedDeviceIndex_Hmd].bPoseIsValid;
                if (autoHeal.Step(calibration, hmdValid, policy.Dragging, now))
                {
                    CommitFull(CleanFloor());
                    Log($"auto-heal: calibration {calibration} → clean floor (Y={floorY}) → now {chaperone.GetCalibrationState()}");
                    Notify("Frame mover: floor restored");
                }
            }

            // Stick locomotion, only while anchored (otherwise the sticks belong to VRChat).
            var flyingThisTick = false;   // set when the sticks actually translate the playspace this tick
            if (lockMode && dt > 0 && !paused)
            {
                Stick(walkAction, out var wx, out var wy);
                Stick(turnAction, out var tx, out var ty);
                if (MathF.Abs(wx) < stickDead) wx = 0;
                if (MathF.Abs(wy) < stickDead) wy = 0;
                if (MathF.Abs(tx) < stickDead) tx = 0;
                if (MathF.Abs(ty) < stickDead) ty = 0;

                // Step the sprint detector on the raw (deadzoned) walk-stick magnitude EVERY locked tick
                // so it sees the release between the two flicks and the centering that ends a sprint.
                var sprinting = sprint.Step(MathF.Sqrt(wx * wx + wy * wy), dt);

                // Ease toward the raw stick so starts/stops glide instead of stepping; snap the tiny
                // decaying residual to zero so a centred stick fully stops.
                swx += stickEase * (wx - swx); swy += stickEase * (wy - swy);
                stx += stickEase * (tx - stx); sty += stickEase * (ty - sty);
                if (MathF.Abs(swx) < 0.005f) swx = 0;
                if (MathF.Abs(swy) < 0.005f) swy = 0;
                if (MathF.Abs(stx) < 0.005f) stx = 0;
                if (MathF.Abs(sty) < 0.005f) sty = 0;

                if ((swx != 0 || swy != 0 || stx != 0 || sty != 0)
                    && HeadRaw(out var hpx, out var hpz, out var fX, out var fY, out var fZ, out var rX, out var rZ))
                {
                    // Hold ONLY the left bumper to fly along the full view direction (look up to rise);
                    // otherwise the forward axis is flattened to the floor so you walk level.
                    var fly = leftHeld && !rightHeld;
                    float foX = fX, foY = fY, foZ = fZ;
                    if (!fly)
                    {
                        var hl = MathF.Sqrt(fX * fX + fZ * fZ);
                        if (hl < 1e-4f) { foX = foZ = 0; } else { foX = fX / hl; foZ = fZ / hl; }
                        foY = 0;
                    }

                    var sm = WorkingStanding();
                    var dts = (sprinting ? stickMove * sprintMult : stickMove) * (float)dt;
                    // Right-stick vertical (rise/sink) is GATED by the right bumper, so a bare right
                    // stick only turns; hold the right bumper to lift/drop the playspace. Sprint (armed
                    // by the walk-stick double-flick) multiplies the vertical too, so holding the walk
                    // stick while you rise lifts/drops at the boosted speed.
                    var rise = rightHeld ? sty * (sprinting ? stickRise * sprintMult : stickRise) * (float)dt : 0f;
                    // Negated vs the grab-drag convention so pushing forward WALKS you forward.
                    sm.m3 -= (rX * swx + foX * swy) * dts;
                    sm.m7 -= foY * swy * dts + rise;                                   // view-vertical + right-bumper rise
                    sm.m11 -= (rZ * swx + foZ * swy) * dts;
                    ApplyYawAboutPivot(ref sm, stx * stickTurn * (float)dt, hpx, hpz); // right stick X = turn
                    CommitPoseOnly(sm);
                    // "Flying" for the ghost fade = actual translation through the world (strafe/forward
                    // or a gated vertical move); a pure in-place turn (stx only) is not.
                    flyingThisTick = swx != 0 || swy != 0 || rise != 0;
                }
            }

            // Drive the ghost fade every tick (so it ramps DOWN even after lock mode exits), sending
            // OSC only when the quantised value moves — and always nailing the exact 0 and 1 ends.
            if (ghost is not null && dt > 0)
            {
                var g = ghost.Step(flyingThisTick, dt);
                if (MathF.Abs(g - lastGhostSent) >= 0.01f || (g == 0f && lastGhostSent != 0f) || (g == 1f && lastGhostSent != 1f))
                {
                    SendFloat(oscPort, ghostAddr, g);
                    lastGhostSent = g;
                }
            }
        }
    }

    /// <summary>Sends VRChat an OSC input message setting a bool avatar parameter — GoGo Loco's
    /// <c>Go/Stationary</c> by default, which anchors the avatar in world space so it does not snap to
    /// a wall for other players while you drag the playspace through it. VRChat listens for OSC input on
    /// UDP 127.0.0.1:9000 by default; the message is hand-encoded so the child needs no OSC dependency.
    /// Best-effort: a send failure (VRChat not running, OSC off, avatar without the param) is swallowed —
    /// the drag still works, it just won't anchor the avatar.</summary>
    /// <summary>Reads the avatar's current value for a bool parameter over VRChat's OSCQuery HTTP
    /// service, so the mover can sync its lock state on (re)start. Returns null if VRChat/OSCQuery or
    /// the parameter can't be reached. Best-effort and one-shot; never throws.</summary>
    private static bool? FetchCurrentBool(string param)
    {
        try
        {
            if (FindVrChatOscQueryPort() is not int port) return null;
            using var http = new HttpClient { Timeout = TimeSpan.FromMilliseconds(600) };
            var json = http.GetStringAsync($"http://127.0.0.1:{port}/avatar/parameters/{param}").GetAwaiter().GetResult();
            return OscQueryNode.ParseBool(json);
        }
        catch (Exception ex) { Log($"lock-mode fetch failed: {ex.Message}"); return null; }
    }

    /// <summary>Finds VRChat's OSCQuery HTTP port — it is a dynamic localhost TCP listener — by probing
    /// each loopback listener's <c>/?HOST_INFO</c> for VRChat's name. No mDNS/library dependency.</summary>
    private static int? FindVrChatOscQueryPort()
    {
        try
        {
            var ports = System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties()
                .GetActiveTcpListeners()
                .Where(e => System.Net.IPAddress.IsLoopback(e.Address) || e.Address.Equals(System.Net.IPAddress.Any))
                .Select(e => e.Port).Distinct().ToArray();

            // Probe every loopback listener CONCURRENTLY — a sequential scan with per-port timeouts
            // took ~9 s on a machine with many listeners. HttpClient is safe for concurrent GETs, and
            // its Timeout bounds the whole sweep to one timeout's worth of wall time.
            using var http = new HttpClient { Timeout = TimeSpan.FromMilliseconds(400) };
            var tasks = ports.Select(async port =>
            {
                try
                {
                    var info = await http.GetStringAsync($"http://127.0.0.1:{port}/?HOST_INFO");
                    return info.Contains("VRChat", StringComparison.OrdinalIgnoreCase) ? port : -1;
                }
                catch { return -1; }
            }).ToArray();
            Task.WaitAll(tasks);
            foreach (var t in tasks) if (t.Result > 0) return t.Result;
        }
        catch { /* best effort */ }
        return null;
    }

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

    /// <summary>Sends VRChat an OSC input message setting a float avatar parameter (the ghost fade),
    /// hand-encoded so the child needs no OSC dependency. Best-effort: a send failure is swallowed.</summary>
    private static void SendFloat(int oscPort, string address, float value)
    {
        try
        {
            var packet = BuildOscFloat(address, value);
            using var udp = new System.Net.Sockets.UdpClient();
            udp.Send(packet, packet.Length, "127.0.0.1", oscPort);
        }
        catch (Exception ex) { Log($"OSC {address}={value} failed: {ex.Message}"); }
    }

    /// <summary>Encodes a minimal OSC message with a single float argument: the address padded with
    /// NULs to a 4-byte boundary, the type tag "," + 'f' padded likewise, then the 4-byte big-endian
    /// (OSC is big-endian) IEEE-754 value.</summary>
    private static byte[] BuildOscFloat(string address, float value)
    {
        static int Pad4(int n) => (n + 4) & ~3;   // next multiple of 4, always leaving >=1 NUL

        var addr = System.Text.Encoding.ASCII.GetBytes(address);
        var tag = System.Text.Encoding.ASCII.GetBytes(",f");
        var buf = new byte[Pad4(addr.Length) + Pad4(tag.Length) + 4];

        Array.Copy(addr, 0, buf, 0, addr.Length);
        Array.Copy(tag, 0, buf, Pad4(addr.Length), tag.Length);

        var bytes = BitConverter.GetBytes(value);
        if (BitConverter.IsLittleEndian) Array.Reverse(bytes);
        Array.Copy(bytes, 0, buf, Pad4(addr.Length) + Pad4(tag.Length), 4);
        return buf;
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
