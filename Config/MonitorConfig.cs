using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Configuration;
using VrSessionMonitor.Logging;

namespace VrSessionMonitor.Config;

public sealed class TrackerConfig
{
    public string Name { get; set; } = "";
    public string Ip { get; set; } = "";
    public string Mac { get; set; } = "";
    public bool HasExtension { get; set; }
}

public sealed class EyeCameraConfig
{
    public string Name { get; set; } = "";
    public string Ip { get; set; } = "";
    /// <summary>Exact section label text in Baballonia's ("Project Babble") UI — e.g. "Left Eye
    /// Camera" — used to scope UI-automation restart to the right Start/Stop Camera buttons,
    /// since all three sections (Left/Right/Face) share identically-named, unlabeled buttons.</summary>
    public string BaballoniaSectionLabel { get; set; } = "";
}

public sealed class EyeCameraAutoRestartConfig
{
    public bool Enabled { get; set; } = true;
    /// <summary>Minimum time between automated Stop+Start attempts for the same camera, so a
    /// persistently-dead camera doesn't get spam-clicked.</summary>
    public int CooldownMs { get; set; } = 45000;
    /// <summary>Delay between clicking Stop Camera and Start Camera, giving Babble time to
    /// actually tear down the capture before reinitializing it.</summary>
    public int StopToStartDelayMs { get; set; } = 800;
    /// <summary>How long with every configured eye camera unreachable (ping-confirmed, not just
    /// "not streaming") before BaballoniaLifecycleManager auto-closes Baballonia. Gated by
    /// BaballoniaLifecycleConfig.Enabled, not here — this is just the timing.</summary>
    public int AutoCloseAfterAllOfflineMs { get; set; } = 30000;

    /// <summary>Safety valve matching the pattern in FaceTrackingAutoFixConfig and
    /// SteamVrStuckSessionConfig, which this auto-restart was previously missing entirely.
    /// Confirmed live 2026-08-17/18: a left eye camera whose firmware had failed (outputting an
    /// error code as its frame instead of an image — a genuine hardware fault) stayed reachable on
    /// the network but never streamed once for an entire 2h11m session. With no failure ceiling,
    /// the Stop+Start automation fired 170 times and produced 171 errors that buried the real
    /// face-tracking signals in the same log. No amount of clicking Baballonia's buttons can fix
    /// broken hardware, so after this many consecutive restart attempts that never result in the
    /// camera actually streaming, back off for <see cref="GiveUpCooldownMs"/> instead of retrying
    /// forever. 0 disables the ceiling (retry indefinitely, the old behavior).</summary>
    public int GiveUpAfterAttempts { get; set; } = 5;

    /// <summary>How long to stop attempting restarts for a camera that hit
    /// <see cref="GiveUpAfterAttempts"/>, before trying the ladder again from scratch in case
    /// conditions changed. A camera actually streaming again, or going offline and coming back
    /// (a real power-cycle — new evidence), clears the backoff immediately regardless.</summary>
    public int GiveUpCooldownMs { get; set; } = 600000; // 10 minutes
}

/// <summary>Confirmed live 2026-07-30: EyeTrackingMonitor's "streaming" check (an ESTABLISHED TCP
/// connection from Baballonia to the camera) can read true for both eye cameras while VRChat's own
/// eye-tracking OSC parameters (EyeLeftX/EyeRightX/EyeY/eyelids) sit completely frozen — verified
/// directly via VRChat's own OSCQuery /avatar/parameters endpoint: zero of 31 eye parameters
/// changed across two snapshots while 35 other avatar parameters (including face/mouth tracking
/// from the separate SRanipal pipeline) changed in the same window. Same "TCP established doesn't
/// mean data is flowing" blind spot already found for SRanipal's loopback connection and VRChat's
/// own post-restart OSC readiness, just one hop further downstream this time — inside Baballonia's
/// own camera-tracking loop, invisible to the network-level streaming check entirely. A manual
/// Stop+Start Camera cycle on both eyes fixed it in under 10s once diagnosed; this automates that
/// diagnosis + fix.</summary>
public sealed class EyeTrackingOscFreshnessConfig
{
    public bool Enabled { get; set; } = true;
    /// <summary>How often to actually query VRChat's OSCQuery endpoint — deliberately much less
    /// frequent than the plain ping-based checks above, since this involves a real HTTP round trip
    /// (and a netstat-based port lookup) rather than a cheap local check.</summary>
    public int CheckIntervalMs { get; set; } = 10000;
    /// <summary>How long EyeLeftX/EyeRightX/EyeY/EyeLidLeft/EyeLidRight must stay bit-for-bit
    /// identical across checks (with both cameras still reporting online+streaming the whole time)
    /// before treating it as frozen rather than a legitimately still gaze — a real human blinks
    /// often enough that all five values staying frozen together for this long is a strong signal,
    /// not a coincidence.</summary>
    public int StaleThresholdMs { get; set; } = 25000;
}

public sealed class BaballoniaLifecycleConfig
{
    /// <summary>Toggled live from the tray menu ("Auto-start/stop Baballonia") and persisted to
    /// appsettings.json immediately on change. Gates BOTH BaballoniaLaunchTrigger's auto-launch (when
    /// an eye camera is detected and Baballonia isn't running) and EyeTrackingMonitor's
    /// auto-close (after AutoCloseAfterAllOfflineMs with every eye camera unreachable). When
    /// false, Baballonia's start/stop is entirely manual — everything else (camera detection,
    /// per-camera auto-restart) keeps running regardless.</summary>
    public bool Enabled { get; set; } = true;
}

public sealed class FaceTrackingAutoFixConfig
{
    public bool Enabled { get; set; } = true;

    /// <summary>Independent of <see cref="Enabled"/>: when the Vive Facial Tracker's camera attaches
    /// AFTER sr_runtime.exe / VRCFaceTracking already started (e.g. VirtualHere's share came up
    /// late), the module never picks it up on its own — VRCFaceTracking attempts its SRanipal
    /// connection once at startup and never retries. When true (default), that specific
    /// camera-just-appeared-while-not-connected edge triggers a one-shot sr_runtime + VRCFaceTracking
    /// restart (the same no-UAC relaunch path the stalled-connection fix uses), so the module
    /// reloads with the camera present. Fires even when <see cref="Enabled"/> is false, since it's a
    /// narrow edge-triggered recovery, not the broader stalled-connection kill loop. The
    /// <see cref="CooldownMs"/> throttle applies so rapid camera attach/detach flapping can't loop.</summary>
    public bool RestartOnCameraReappear { get; set; } = true;

    /// <summary>Minimum time between automated sr_runtime.exe kill+relaunch attempts, so a
    /// persistently broken link doesn't get kill-looped.</summary>
    public int CooldownMs { get; set; } = 45000;
    /// <summary>How long the module&lt;-&gt;SRanipal connection must stay dead (with both
    /// processes alive and a module loaded) before treating it as a real stall rather than a
    /// brief blip.</summary>
    public int SustainedDisconnectMs { get; set; } = 10000;
    /// <summary>Confirmed live 2026-07-16: killing and relaunching sr_runtime.exe ALONE never
    /// recovered the connection across 6+ consecutive attempts over 14+ minutes —
    /// ModuleConnectedToSRanipal read false on every single check immediately following a
    /// relaunch, even with ViveCameraDevicePresent staying true the entire time (so it wasn't a
    /// USB/device-attach issue either). Root cause: VRCFaceTracking's module process appears to
    /// attempt its SRanipal connection once, at its own startup, and never retries on its own —
    /// a fresh sr_runtime listening on the same ports doesn't matter if nothing ever asks it for
    /// a new connection. After this many consecutive failed sr_runtime-only attempts, also kill
    /// VRCFaceTracking.exe itself (not relaunched here — VrcFaceTrackingLifecycleManager owns
    /// that and will bring it back within one of its own poll cycles since a tracker is still
    /// present), forcing every module to reload and actually retry the connection.</summary>
    public int EscalateToVrcFaceTrackingRestartAfterAttempts { get; set; } = 2;
    /// <summary>Safety valve: if even the escalated fix (sr_runtime + VRCFaceTracking restart)
    /// keeps failing this many times in a row, stop attempting automated recovery for
    /// <see cref="GiveUpCooldownMs"/> instead of hammering both processes forever with no effect
    /// — at that point the problem is very likely upstream (VirtualHere on the headset side, the
    /// physical USB link) and no amount of local process restarting can fix it. Logged loudly
    /// and surfaced via a SteamVR toast so it's actually noticed instead of cycling silently.</summary>
    public int GiveUpAfterAttempts { get; set; } = 4;
    /// <summary>How long to back off after <see cref="GiveUpAfterAttempts"/> is reached before
    /// trying the whole escalation ladder again from scratch, in case conditions changed (replug,
    /// headset-side VirtualHere restart, etc.) without anyone toggling the monitor.</summary>
    public int GiveUpCooldownMs { get; set; } = 300000;
    /// <summary>Same OSC ground-truth technique as EyeTrackingOscFreshnessConfig, applied to the
    /// face/mouth side: ModuleConnectedToSRanipal is just a TCP-established check and can read true
    /// while VRChat's own face-tracking parameters (JawOpen/JawX/MouthX/LipPucker) sit frozen. When
    /// this fires, it's treated exactly like ModuleConnectedToSRanipal reading false — same
    /// sustained-timer, cooldown, and escalation ladder above, just a better-informed trigger.</summary>
    public bool OscFreshnessEnabled { get; set; } = true;
    /// <summary>How often to actually query VRChat's OSCQuery endpoint — deliberately less frequent
    /// than this monitor's own ~5s poll cycle, since this is a real HTTP round trip plus a netstat
    /// port lookup, not a cheap local check.</summary>
    public int OscFreshnessCheckIntervalMs { get; set; } = 10000;
    /// <summary>How long JawOpen/JawX/MouthX/LipPucker/etc. must stay bit-for-bit identical across
    /// checks before treating the face-tracking OSC output as frozen rather than a legitimately
    /// neutral/resting face.</summary>
    public int OscFreshnessStaleThresholdMs { get; set; } = 25000;
}

/// <summary>Confirmed live 2026-07-27: the "SRanipalService" Windows Service (Automatic start
/// type) was found Stopped while sr_runtime.exe (a separate process) kept running as an orphaned
/// shell — this monitor's only SRanipal health checks are sr_runtime.exe's process presence and
/// an ESTABLISHED TCP connection to it, neither of which has any visibility into this service at
/// all. A dead SRanipalService with sr_runtime.exe still alive is indistinguishable, from this
/// monitor's existing checks, from a genuinely healthy pipeline — the loopback TCP connection to
/// sr_runtime can stay "ESTABLISHED" as a zombie link (TCP has no way to notice a dead peer
/// without traffic/keepalives, same caveat already documented for EyeCameraStatus.Streaming, just
/// never applied to this hop). Restarting VRCFaceTracking.exe or sr_runtime.exe alone can't fix a
/// dead backing service; only the legacy ft.cmd's full kill-and-cold-start ritual did, which
/// restarts sr_runtime.exe from an environment where the service happens to come back too. This
/// config adds a direct, explicit health check + restart for the service itself instead of relying
/// on that side effect.</summary>
public sealed class SRanipalServiceConfig
{
    public bool Enabled { get; set; } = true;
    public string ServiceName { get; set; } = "SRanipalService";
    /// <summary>Minimum time between automated service-start attempts, so a service that's
    /// Disabled or fails to start under the current (possibly unprivileged) account doesn't get
    /// hammered every ~5s poll cycle — an access-denied failure is logged once per cooldown window
    /// instead of on every check.</summary>
    public int RestartCooldownMs { get; set; } = 60000;
    /// <summary>On startup, checks whether the current Windows user already has an explicit ACE on
    /// this service and, if not, requests one elevation (a single UAC prompt) to grant Start/Stop
    /// rights via `sc sdset` — see SRanipalServicePermissions. This is what lets the recovery above
    /// actually succeed while this app itself keeps running unelevated. Once granted it persists in
    /// the service's own security descriptor, so this only ever prompts once (or again if declined
    /// last time).</summary>
    public bool GrantStartStopPermissionOnStartup { get; set; } = true;
}

/// <summary>Detects the exact SteamVR failure mode found live on 2026-07-21: vrserver.exe and
/// vrcompositor.exe come up and stay running as OS processes, but never produce any real log
/// output (vrserver.txt/vrcompositor.txt stayed 0 bytes / untouched since the previous day) —
/// a stuck/zombie session that showed up in the headset as a solid black view and prevented
/// SlimeVR's SteamVR driver from registering. The manual fix was killing vrserver/vrmonitor/
/// vrcompositor and relaunching via the steam://rungameid/250820 protocol; this automates that.</summary>
public sealed class SteamVrStuckSessionConfig
{
    public bool Enabled { get; set; } = true;
    /// <summary>How long to wait after vrserver+vrcompositor are BOTH first seen running before
    /// judging whether they ever wrote real log output — a fresh, healthy SteamVR needs a few
    /// seconds to start logging, so checking immediately would false-positive.</summary>
    public int GracePeriodMs { get; set; } = 45000;
    /// <summary>Safety valve matching the pattern in FaceTrackingAutoFixConfig: after this many
    /// consecutive restart attempts still end up stuck, stop and back off for
    /// <see cref="GiveUpCooldownMs"/> instead of endlessly relaunching a SteamVR that isn't going
    /// to come up healthy no matter how many times it's kicked.</summary>
    public int GiveUpAfterAttempts { get; set; } = 2;
    public int GiveUpCooldownMs { get; set; } = 300000;
}

public sealed class VrcFaceTrackingLifecycleConfig
{
    /// <summary>VRCFaceTracking is launched whenever the Vive Facial Tracker or either eye
    /// camera is detected present, and shut down after ShutdownDelayMs of neither being present
    /// — rather than running unconditionally. sr_runtime.exe/vhui64.exe get the same treatment
    /// via VirtualHereSRanipalLifecycleConfig below, not unconditional crash-recovery anymore
    /// (that was the 2026-08-09 bug this config was added to fix).</summary>
    public bool Enabled { get; set; } = true;
    public int ShutdownDelayMs { get; set; } = 30000;
    /// <summary>Confirmed live 2026-07-16: VRCFaceTracking.exe's own parent process can silently
    /// wedge its OSC output after a long continuous run — one real incident froze both mouth and
    /// eye movement in-avatar simultaneously after exactly 3h26m of unbroken uptime (WMI
    /// CreationDate matched to the second), while every existing health signal kept reading fine
    /// the whole time: ModuleConnectedToSRanipal stayed true, Baballonia's own UI showed live
    /// camera capture, EyeTrackingMonitor showed both cameras streaming. The freeze was in
    /// neither module's link to its own backend (both individually healthy) but in however the
    /// parent aggregates/forwards that data to OSC — invisible to every signal this monitor has,
    /// since none of them observe the parent's actual output freshness, only presence/connection
    /// state. A plain restart fixed it in seconds.
    ///
    /// Real OSC-output-freshness detection was considered and rejected as impractical: sampling
    /// this process's own I/O perf counters was already confirmed elsewhere in this codebase to
    /// read 0 for .NET's IOCP-based async socket I/O (see FaceTrackingMonitor's history notes),
    /// and a second process can't passively "sniff" UDP unicast traffic already destined for
    /// another process's bound socket without a packet-capture driver (WinDivert/Npcap) — a heavy
    /// dependency for one edge case. So this is a bounded-uptime preventive restart instead: a
    /// deliberately blunt, well-understood mitigation (the same shape as periodic pod restarts or
    /// liveness-probe fallback timers) for a failure mode that's real but too expensive to detect
    /// precisely. Only fires while a tracker is actually present (so it relaunches immediately via
    /// the normal presence-based path below, not left down) and is based on a single observed data
    /// point, so the default has real margin below the 3h26m failure and may need tuning if it
    /// either fires too eagerly or turns out too conservative. 0 disables it.</summary>
    public int MaxContinuousUptimeMs { get; set; } = 10800000; // 3 hours
    /// <summary>Confirmed live 2026-07-27: the VRChat-restart staleness refresh (see
    /// VrcFaceTrackingLifecycleManager.CheckVrChatRestart) fired 1-2s after a new VRChat instance's
    /// process object first appeared — long before VRChat's own OSC service is actually up. The
    /// fresh VRCFaceTracking that came back immediately after made a one-shot OSC handshake attempt
    /// against a VRChat that wasn't listening yet, and (matching the same "never retries" behavior
    /// documented for the SRanipal side) silently never established real output — every health
    /// signal this monitor has stayed green (SRanipal-side connection, module count, Vive tracker)
    /// the entire time, since none of them observe the VRChat-facing hop at all. Requiring the new
    /// VRChat instance to have been running at least this long before triggering the refresh gives
    /// its OSC service realistic time to come up first.</summary>
    public int MinVrChatUptimeBeforeRestartMs { get; set; } = 20000;
}

/// <summary>Replaces VRCOSC.exe's old manual launch/kill in vd.cmd/kill.cmd with presence-based
/// lifecycle management: launched the moment VRChat.exe is seen running, closed entirely
/// (not just its internal "stop running" state — the whole process) after VRChat has been gone
/// for ShutdownDelayMs. This is independent of VRCOSC's own internal "start when VRChat is
/// detected" setting, which only governs whether its modules start doing work once VRCOSC is
/// already open — it says nothing about whether the VRCOSC.exe process itself is alive, which is
/// what this class actually owns.</summary>
public sealed class VrcOscLifecycleConfig
{
    public bool Enabled { get; set; } = true;
    /// <summary>Mirrors VrcFaceTrackingLifecycleConfig.ShutdownDelayMs — avoids killing (and then
    /// relaunching) VRCOSC across a quick VRChat restart, which would otherwise bounce its OSC
    /// connection for no reason.</summary>
    public int ShutdownDelayMs { get; set; } = 30000;

    /// <summary>When true (default), auto-click "Yes" on VRCOSC's own "Update Available" dialog so
    /// it applies the update itself instead of sitting there blocking, waiting for a manual click.
    /// Handled by UI Automation against the dialog window (same approach as the Baballonia camera
    /// buttons). Set false to leave the prompt alone (dismiss it yourself, or handle updates
    /// manually).</summary>
    public bool AutoAcceptUpdatePrompt { get; set; } = true;
}

/// <summary>Added 2026-08-09 after vhui64.exe/sr_runtime.exe were found running indefinitely with
/// no headset connected and no VR session active at all — they used to get unconditional
/// crash-recovery in FaceTrackingMonitor (launch if not running, no matter what), which meant
/// nothing ever actually stopped them once started. See VirtualHereSRanipalLifecycleManager for
/// the presence signal used (headset online, OR the Vive tracker device already actively
/// present so an existing desktop-mode session isn't interrupted).</summary>
public sealed class VirtualHereSRanipalLifecycleConfig
{
    public bool Enabled { get; set; } = true;
    /// <summary>Deliberately longer than VrcFaceTrackingLifecycleConfig.ShutdownDelayMs (30s) —
    /// vhui64.exe/sr_runtime.exe are cheap to leave running for a bit in case the headset comes
    /// back shortly (e.g. a brief WiFi drop), and relaunching sr_runtime.exe specifically has a
    /// real cost (fresh SRanipal init, UAC-prompt-suppression dance) worth avoiding on a false
    /// "session ended" read.</summary>
    public int ShutdownDelayMs { get; set; } = 300000; // 5 minutes
}

public sealed class SlimeVrLifecycleConfig
{
    /// <summary>Auto-stop SlimeVR (slimevr.exe + its java child) once you're done with VR.
    /// "Done" = SteamVR not running AND headset offline AND the trackers have been motionless for
    /// IdleWindowMs — all three, held for ShutdownDelayMs. This manager only STOPS SlimeVR;
    /// launching stays with SessionOrchestrator.</summary>
    public bool Enabled { get; set; } = true;
    /// <summary>How long all three signals (SteamVR off, headset off, trackers idle) must stay
    /// inactive before SlimeVR is stopped. Matches VirtualHereSRanipalLifecycle's 5 min.</summary>
    public int ShutdownDelayMs { get; set; } = 300000;
    /// <summary>How often to poll SlimeVR's SolarXR WebSocket for tracker rotations.</summary>
    public int PollIntervalMs { get; set; } = 2000;
    /// <summary>Trackers must stay within IdleAngleThresholdDeg for this long to count as idle.</summary>
    public int IdleWindowMs { get; set; } = 120000;
    /// <summary>Per-tracker angular change (degrees) under this over the window = "still". Set above
    /// the IMU noise floor so a resting-but-powered tracker reads as idle.</summary>
    public double IdleAngleThresholdDeg { get; set; } = 2.0;
}

public enum OptimizationMode { Off, Manual, Auto }

/// <summary>Persisted per-check state for the Optimizations tab (see
/// docs/superpowers/specs/2026-08-16-optimizations-tab-design.md). CapturedOriginalValues is
/// populated by the owning IOptimization on first Apply and consumed on Revert — keys are
/// implementation-defined (e.g. RegistryValueTarget.StorageKey), values are always
/// string-serialized so the whole entry round-trips through plain JSON.</summary>
public sealed class OptimizationEntry
{
    public OptimizationMode Mode { get; set; } = OptimizationMode.Off;
    /// <summary>True once the one-time elevation grant (if any) for this check has succeeded —
    /// see RegistryAccessGrant/IServiceController.GrantControlPermissionAsync. For checks with a
    /// static target set this is never re-requested once true. For checks with a DYNAMIC target
    /// set (RegistryValueOptimization's tcp-low-latency-tuning, ServiceStateOptimization's
    /// stray-vm-services-stopped), this reflects whether every target CURRENTLY known was granted
    /// as of the last EnsureAccessGrantedAsync call — see GrantedTargets, which those two checks
    /// consult to grant only newly-appeared targets rather than re-requesting everything.</summary>
    public bool AccessGranted { get; set; }
    /// <summary>Per-target record of which specific grant targets (HKLM subkey paths, service
    /// names) have already been successfully granted — lets RegistryValueOptimization/
    /// ServiceStateOptimization diff a freshly-enumerated target set against what's already
    /// covered and only request elevation for the new ones (e.g. a newly-connected network
    /// adapter, or a service installed after the first grant). Unused by checks with a static
    /// target set (PowerPlanOptimization, UsbSelectiveSuspendOptimization), which keep using the
    /// plain AccessGranted bool.</summary>
    public HashSet<string> GrantedTargets { get; set; } = new();
    public Dictionary<string, string?> CapturedOriginalValues { get; set; } = new();
}

/// <summary>Keyed by each IOptimization's stable Id (see OptimizationRegistry) — never rename an
/// existing Id, since it's the persistence key here.</summary>
public sealed class OptimizationsConfig
{
    public Dictionary<string, OptimizationEntry> Entries { get; set; } = new();
}

/// <summary>
/// Filesystem locations. Two groups live here with different lifetimes.
///
/// The per-app launch targets (*Exe and *SteamAppId below) are RETIRED as of the ManagedApps
/// model: ManagedApp.Target is what actually launches, and these are read by exactly two things —
/// ManagedAppDefaults seeding, and MonitorConfig.LaunchTargetFor's fallback. They survive because
/// deleting the properties would make the JSON deserializer silently ignore those keys in an
/// existing appsettings.json, discarding customized paths on upgrade rather than migrating them.
/// Once configs have been rewritten by Save() (which happens on any settings change), they can go.
/// Do not add new reads of them; call LaunchTargetFor instead.
///
/// The rest (OpenVrApiDllPath, SteamVrLogDirectory, AdbExe, LogDirectory) are not app launches and
/// are staying — they have nothing to do with the managed-app model.
/// </summary>
public sealed class PathsConfig
{
    public string SteamExe { get; set; } = @"C:\Program Files (x86)\Steam\steam.exe";
    public string VirtualDesktopStreamerExe { get; set; } = @"C:\Program Files\Virtual Desktop Streamer\VirtualDesktop.Streamer.exe";
    public string VrChatLaunchExe { get; set; } = @"C:\Program Files (x86)\Steam\steamapps\common\VRChat\launch.exe";
    public string SlimeVrExe { get; set; } = @"C:\Program Files (x86)\Steam\steamapps\common\SlimeVR\slimevr.exe";
    public string VrcFaceTrackingExe { get; set; } = @"C:\Program Files (x86)\Steam\steamapps\common\VRCFaceTracking\VRCFaceTracking.exe";
    /// <summary>Confirmed live 2026-07-24 — this is where the installer actually puts it on this
    /// machine, previously only launched/killed by hand via vd.cmd/kill.cmd.</summary>
    public string VrcOscExe { get; set; } = @"C:\Users\<user>\AppData\Local\VRCOSC\VRCOSC.exe";
    public string BaballoniaExe { get; set; } = @"C:\Program Files (x86)\Steam\steamapps\common\Baballonia\Baballonia.Desktop.exe";
    public string VirtualHereClientExe { get; set; } = @"C:\Programs\vhui64.exe";
    public string SRanipalExe { get; set; } = @"C:\Programs\SRanipal\sr_runtime.exe";
    public string OpenVrApiDllPath { get; set; } = @"C:\Program Files (x86)\Steam\steamapps\common\SteamVR\bin\win64\openvr_api.dll";
    /// <summary>SteamVR's actual log directory — read from this machine's
    /// %LOCALAPPDATA%\openvr\openvrpaths.vrpath ("log" entry) rather than assumed, since it can
    /// differ from the SteamVR install path. Used only for the stuck-session check (see
    /// SteamVrStuckSessionConfig) — vrserver.txt/vrcompositor.txt never getting written despite
    /// the process running is exactly the black-screen bug found live on 2026-07-21.</summary>
    public string SteamVrLogDirectory { get; set; } = @"C:\Program Files (x86)\Steam\logs";
    /// <summary>OVR Toolkit's Steam App ID (confirmed live 2026-07-22 via its appmanifest_*.acf —
    /// also matches the `steam.overlay.1068820` references seen in VRChat's own log). Launched via
    /// steam://rungameid/&lt;this&gt; rather than its exe path directly — a direct exe launch was
    /// found to silently skip OVR Toolkit's own admin-elevation handshake ("Process is not running
    /// as admin or has failed to get the right elevation level!"), causing its bridge process and
    /// WebSocket server to fail and the whole app to exit shortly after starting. Launching through
    /// Steam avoids that (Steam handles the elevation per its own per-app compatibility settings).</summary>
    public string OvrToolkitSteamAppId { get; set; } = "1068820";
    /// <summary>XSOverlay's Steam App ID. Launched via steam://rungameid/&lt;this&gt; exactly like
    /// OVR Toolkit (same elevation-handshake reasoning). Value 1173510 is XSOverlay's known Steam id;
    /// confirm against the real appmanifest/process once XSOverlay is installed (it wasn't installed
    /// as of 2026-08-10).</summary>
    public string XSOverlaySteamAppId { get; set; } = "1173510";
    /// <summary>VRChat's Steam App ID (well-known/public). Added 2026-08-09 when VRChat's launch
    /// switched from directly wrapping VrChatLaunchExe (via VD Streamer) to steam://rungameid — a
    /// direct exe launch was found to bypass Steam Input's per-game binding activation entirely,
    /// since that only fires for games launched through Steam's own protocol. Confirmed the same
    /// class of bug already fixed for OVR Toolkit above. The tradeoff: VRChat's background-mode
    /// launch args (see SessionFlow.VrChatBackgroundMode) can no longer be passed dynamically per
    /// launch — steam:// takes no arguments, so they must be set once as this app's static Steam
    /// "Launch Options" instead (right-click VRChat in Steam > Properties > Launch Options).</summary>
    public string VrChatSteamAppId { get; set; } = "438100";
    /// <summary>Wherever your ADB install puts it — e.g. SideQuest bundles its own under
    /// "...\SideQuest\resources\app.asar.unpacked\build\platform-tools\adb.exe". Left blank by
    /// default; ADB integration is entirely best-effort and degrades gracefully if unset (see
    /// AdbController).</summary>
    public string AdbExe { get; set; } = "";
    /// <summary>RETIRED — use Logging.Directory. Read only to find where logs used to be written,
    /// so the retention window can be applied there once. Being relative by default, this resolved
    /// against the working directory rather than a fixed location, which is how it ended up
    /// persisted as a path inside the source repo.</summary>
    public string LogDirectory { get; set; } = "";
}

public sealed class NetworkConfig
{
    /// <summary>Your headset's LAN IP — give it a DHCP reservation so it doesn't change.
    /// Blank by default; the headset-detection ping loop simply never succeeds until this is
    /// set, which is a safe/inert default (see HeadsetMonitor).</summary>
    public string HeadsetIp { get; set; } = "";
    /// <summary>Optional fallback IP, checked when HeadsetIp doesn't respond — e.g. a headset that
    /// can be on either your normal WiFi or the PC's own hotspot depending on which one it
    /// associated with, each giving it a different DHCP-reserved address. Blank/inert by default;
    /// leave empty if your headset only ever has one address. HeadsetMonitor treats the headset as
    /// online if EITHER address responds, and reports whichever one actually answered.</summary>
    public string HeadsetIpSecondary { get; set; } = "";
    public string HeadsetName { get; set; } = "";
    public int VirtualDesktopPort { get; set; } = 38830;
    public int SlimeVrTrackerPort { get; set; } = 6969;
    public int FirmwareNotifyUdpPort { get; set; } = 6970;
    public int AdbPort { get; set; } = 5555;
    public int EyeCameraHttpPort { get; set; } = 80;
    /// <summary>SRanipal's own local TCP listening ports (127.0.0.1) — confirmed live 2026-07-16
    /// via netstat (sr_runtime.exe listens on 1000-1011; the face-tracking VRCFaceTracking
    /// module connects to 1001/1002 in practice). Used to detect a real module&lt;-&gt;SRanipal
    /// connection rather than trusting process-presence alone.</summary>
    public int SRanipalPortRangeStart { get; set; } = 1000;
    public int SRanipalPortRangeEnd { get; set; } = 1011;
}

public sealed class PollingConfig
{
    /// <summary>
    /// How many polls ManagedAppWindowService keeps re-applying a window rule that hasn't taken
    /// effect before giving up on that app instance. The window-rule loop runs every
    /// ProcessPollIntervalMs * 2, so at the 1000ms default this is 90 * 2s = 3 minutes.
    ///
    /// Exists because some apps take a long time to replace their startup window with the real
    /// one — VRChat was seen accepting a minimise ~2s after launch and then opening its actual
    /// window unminimised, and OVR Toolkit gave up at the previous 24-second ceiling. Raising it
    /// is nearly free: a rule stops retrying the moment the state is satisfied, so only apps that
    /// were going to fail anyway spend the extra polls.
    ///
    /// 0 or less falls back to the built-in default.
    /// </summary>
    public int WindowRuleMaxAttempts { get; set; } = 90;

    public int HeadsetPingIntervalMs { get; set; } = 5000;
    public int HeadsetPingTimeoutMs { get; set; } = 800;
    /// <summary>Consecutive failed pings required before HeadsetMonitor actually declares the
    /// headset offline. Same debounce pattern as EyeCameraOfflineDebounceFailures below, added
    /// after the same class of bug: confirmed live 2026-08-07 that with no debounce, an isolated
    /// dropped ICMP packet (headset connected via the PC's own WiFi hotspot rather than the usual
    /// router, which has more latency/loss) flipped online-to-offline for a single ~5s cycle, and
    /// the very next successful ping flipped it straight back — Home Assistant's HeadsetOnActions/
    /// HeadsetOffActions fire on every transition, so this was toggling real lights on and off
    /// every 20-45s while the headset sat mostly-connected but occasionally missed one ping. Only
    /// the online-to-offline direction is debounced; a single successful ping still brings the
    /// headset back online immediately, matching the eye-camera precedent's reasoning.
    /// Raised 3 -> 8 on 2026-08-14: an idle Quest 2 (screen off, not worn, WiFi radio power-saving)
    /// was observed duty-cycling — answering pings for ~40s bursts, then going silent for 16-22s —
    /// for 7+ consecutive minutes. That 16-22s silent gap already exceeds the old 3-failure/15s
    /// threshold, so the old value still declared it offline every cycle and re-toggled the lights
    /// on the very next successful ping. 8 failures = 40s comfortably clears the largest observed
    /// gap (22s) with margin for jitter.</summary>
    public int HeadsetOfflineDebounceFailures { get; set; } = 8;
    public int TrackerCheckIntervalMs { get; set; } = 10000;
    public int TrackerPingTimeoutMs { get; set; } = 500;
    /// <summary>Consecutive failed pings required before SlimeVrTrackerMonitor declares a tracker
    /// offline. Third instance of the same debounce pattern as HeadsetOfflineDebounceFailures
    /// above and EyeCameraOfflineDebounceFailures below, and added for the same reason: the
    /// tracker monitor counted ConsecutiveFailures but never consulted it, so a single dropped
    /// ICMP packet flipped a tracker's status straight to offline and the next successful ping
    /// flipped it back. Reported after a real session on 2026-09-11, where tracker status "kept
    /// flipping even though they were active".
    ///
    /// These boards are the most flap-prone of the three: ESP8266 on WiFi, battery powered, with
    /// radio power-saving, and a session puts other WiFi traffic alongside them. Only the
    /// online-to-offline direction waits; one successful ping restores a tracker immediately, as
    /// with the headset and eye camera. At the 10s poll interval, 3 failures = 30s of genuine
    /// silence before a tracker is called offline.</summary>
    public int TrackerOfflineDebounceFailures { get; set; } = 3;
    public int ProcessPollIntervalMs { get; set; } = 1000;
    public int ProcessLaunchTimeoutMs { get; set; } = 60000;
    public int UpdateCheckIntervalMinutes { get; set; } = 120;
    /// <summary>How often to ping eye camera IPs while Baballonia isn't running yet, purely to
    /// detect "cameras just powered on" fast enough to auto-launch Baballonia promptly. Separate
    /// from the normal 5s peripheral-check cadence, which only matters once Baballonia is
    /// already up.</summary>
    public int EyeCameraPreLaunchPingIntervalMs { get; set; } = 1000;
    /// <summary>Consecutive failed pings required before EyeTrackingMonitor actually declares a
    /// camera offline. Confirmed live 2026-07-16: with no debounce, an isolated dropped ICMP
    /// packet flipped Online to false for a single ~5s cycle, and the very next successful ping
    /// then read as an offline-to-online transition — which forces a cooldown-bypassing camera
    /// restart by design (see EyeTrackingMonitor class doc). Result: real logs showed forced
    /// restarts firing every 16-22s for cameras that were never actually down. Only the
    /// online-to-offline direction is debounced; a single successful ping still brings a camera
    /// back online immediately (recovering fast is safe — only false "went offline" blips caused
    /// the problem).</summary>
    public int EyeCameraOfflineDebounceFailures { get; set; } = 3;
}

public sealed class UpdateCheckConfig
{
    public bool Enabled { get; set; } = true;
    public bool CheckVrChat { get; set; } = true;
    public bool CheckSlimeVr { get; set; } = true;
    public bool CheckVirtualDesktopStreamer { get; set; } = true;
    public bool CheckVrcFaceTracking { get; set; } = true;
    /// <summary>VRCOSC's own startup update check pops a blocking dialog that requires a manual
    /// click to dismiss — fatal for an unattended automated launch, same class of problem
    /// documented on ProcessLauncher's suppressUacPrompt. Checking here first and surfacing it as
    /// a tray notification (see TrayApplicationContext's UpdateFindingsAvailable handler) gives a
    /// chance to update manually ahead of time, before it can block an actual session launch.</summary>
    public bool CheckVrcOsc { get; set; } = true;
    public string SlimeVrGithubRepo { get; set; } = "SlimeVR/SlimeVR-Server";
    public string VrcFaceTrackingGithubRepo { get; set; } = "benaclejames/VRCFaceTracking";
    public string VrcOscGithubRepo { get; set; } = "VolcanicArts/VRCOSC";
}

public sealed class SessionFlowConfig
{
    /// <summary>Toggled live from the tray menu ("Auto-start VRChat") and persisted to
    /// appsettings.json immediately on change. When false, SessionOrchestrator still does everything
    /// else (VD Streamer, Steam, SlimeVR) but skips launching VRChat itself.</summary>
    public bool AutoLaunchVrChat { get; set; } = true;

    /// <summary>When true (default), the launch chain waits for a confirmed Virtual Desktop video
    /// stream from the headset before launching Steam/VRChat/SlimeVR/overlay — the gate that keeps
    /// SteamVR from starting on a headset that's merely powered on but not actually streaming.
    /// Set false for a SteamVR-direct rig (headset over Link/wired, or SteamVR started by hand, with
    /// no Virtual Desktop stream to wait for): the chain then proceeds as soon as the headset is
    /// reachable, so the overlay + VRChat actually auto-launch instead of timing out on a stream
    /// that never comes. The ping-flap / new-session guards still apply. Takes effect next session.</summary>
    public bool RequireVdStream { get; set; } = true;

    /// <summary>Which VR overlay to auto-launch each session (None / OVR Toolkit / XSOverlay).
    /// Chosen from the Settings window's overlay picker. Replaces the old single-overlay
    /// auto-launch bool (fully migrated as of Task 3); defaults to XSOverlay. Takes effect on the
    /// next session (config changes need an app restart).</summary>
    public VrOverlayChoice VrOverlay { get; set; } = VrOverlayChoice.XSOverlay;

    /// <summary>Toggled live from the tray menu ("VRChat: background mode"). When true, VRChat
    /// launches windowed at a small resolution instead of fullscreen — for when you're not
    /// actually going to view it through Virtual Desktop and just want it running (e.g. for
    /// OSC/avatar work) in the background, minimized. No FPS cap - VRChat runs at whatever rate
    /// it wants, the point is just staying out of the way visually, not saving render cost.</summary>
    public bool VrChatBackgroundMode { get; set; } = false;
    public int VrChatBackgroundWidth { get; set; } = 640;
    public int VrChatBackgroundHeight { get; set; } = 480;
    public int VrChatBackgroundMonitor { get; set; } = 1;

    /// <summary>Confirmed live 2026-07-22: once SteamVR loads SlimeVR's own OpenVR driver
    /// (SlimeVR-Bindings-Provider.exe), that driver auto-launches the full SlimeVR.exe GUI itself
    /// (with a `-- --steam` arg) roughly 25s later — entirely independent of this app. Launching
    /// SlimeVR immediately (the old behavior) raced that auto-launch and produced two real GUI
    /// windows. Waiting this long before our own launch attempt gives the driver's auto-launch a
    /// chance to land first, so our own EnsureRunningAsync's "already running" check just skips —
    /// while still launching it ourselves as a safety net if that auto-launch doesn't happen.</summary>
    public int SlimeVrLaunchDelayMs { get; set; } = 35000;

    /// <summary>Guards SessionOrchestrator's VD-Streamer-PID "already completed the launch chain
    /// for this instance" skip (see _launchChainCompletedForVdPid) — that skip only makes sense
    /// for a genuine short ping flap (Quest's Wi-Fi blipping for a few seconds while VD Streamer
    /// itself is never touched), not a real new session after the headset was off for a while.
    /// Confirmed live 2026-07-26: VD Streamer survived an entire ~11-hour overnight gap without
    /// restarting, so the PID-match skip fired on the next morning's genuine "headset online" and
    /// silently skipped launching VRChat entirely. If the headset was offline for at least this
    /// long before coming back, the launch chain reruns regardless of whether VD Streamer's PID
    /// is unchanged. Comfortably above every observed real flap (~5s in practice) and comfortably
    /// below any gap that represents an actual new session.</summary>
    public int MinHeadsetOfflineDurationForNewSessionMs { get; set; } = 90000;
}

/// <summary>One VRChat group whose instances should toggle an avatar OSC parameter while you're
/// in them. Detected by tailing VRChat's own log file for the group ID VRChat embeds directly in
/// an instance's join line (e.g. "...~group(grp_xxxxx)~groupAccessType(members)") - no VRChat API
/// login needed, since the same instance-location string VRCX itself parses already carries it.</summary>
public sealed class GroupAutomationEntry
{
    /// <summary>VRChat group ID, e.g. "grp_xxxxxxxx-xxxx-xxxx-xxxx-xxxxxxxxxxxx".</summary>
    public string GroupId { get; set; } = "";
    /// <summary>Just a label for the Settings UI - not sent anywhere.</summary>
    public string DisplayName { get; set; } = "";
    /// <summary>Avatar OSC parameter name (sent as /avatar/parameters/&lt;ParamName&gt;).</summary>
    public string ParamName { get; set; } = "";
    /// <summary>Value sent while in the group: "true"/"false", an int ("3") or a float ("0.5").
    /// Empty = true (the only behaviour before this field existed). Leaving the group sends the
    /// type's default — see Modules/GroupAutomationValue.</summary>
    public string Value { get; set; } = "";
    /// <summary>When true, set THIS group as your VRChat represented group (nameplate) while you're
    /// in its instance. Only listed groups with this on are ever auto-represented; leaving one falls
    /// back to VrChatGroupAutomationConfig.FallbackRepresentGroupId (or clears representation).</summary>
    public bool Represent { get; set; } = false;
}

public sealed class VrChatGroupAutomationConfig
{
    public bool Enabled { get; set; } = false;
    public List<GroupAutomationEntry> Groups { get; set; } = new();
    /// <summary>Group ID represented when you're not in a listed Represent=true group's instance.
    /// Empty = clear representation (represent nothing) in that case. Represent actions require a
    /// logged-in VRCX session on this machine (see VrcxSessionProvider) — no login = represent is
    /// skipped, OSC toggles still work.</summary>
    public string FallbackRepresentGroupId { get; set; } = "";
}

public sealed class AdbConfig
{
    public bool Enabled { get; set; } = true;
    public bool AutoLaunchVirtualDesktopApp { get; set; } = true;
    public string VirtualDesktopPackageName { get; set; } = "com.virtualdesktop.vr";
}

/// <summary>Which VR desktop overlay the session-start flow auto-launches. Launched via
/// steam://rungameid/&lt;app id&gt; (see PathsConfig.OvrToolkitSteamAppId's doc for why Steam,
/// not a direct exe). Notifications are unaffected — those go through OpenVR's overlay-independent
/// IVRNotifications (see SteamVrNotifier), not the overlay app.</summary>
public enum VrOverlayChoice { None, OvrToolkit, XSOverlay }

// LightAction/LightSetting deliberately sit OUTSIDE the INCLUDE_HOME_ASSISTANT guard below: they
// are pure value types with no Home Assistant dependency, and the test project doesn't define that
// constant, so anything inside the guard can't be unit-tested. Keeping the parsing out here is what
// makes LightSetting's backward-compatibility guarantees testable without entangling the
// -p:IncludeHomeAssistant=false build.
public enum LightAction { NoChange, On, Off }

public static class LightActionExtensions
{
    public static LightAction ParseOrDefault(this string? value) =>
        Enum.TryParse<LightAction>(value, ignoreCase: true, out var parsed) ? parsed : LightAction.NoChange;

    public static string ToConfigString(this LightAction action) => action.ToString();
}

/// <summary>
/// One light's configured reaction to a trigger event: what to do, and (for <see cref="LightAction.On"/>)
/// what colour and brightness to use.
///
/// Persisted as a single string inside the existing Dictionary&lt;string,string&gt; action maps rather
/// than as a nested object, so configs written before colour/brightness existed keep loading
/// untouched — a bare "On" parses to exactly the old behaviour (no colour, brightness 100, which is
/// the value HomeAssistantLightsManager used to hardcode). Format: "Action|#RRGGBB|Brightness",
/// with either optional: "On", "On|#FF8800", "On|#FF8800|75", "On||40".
/// </summary>
/// <param name="Rgb">Packed 0xRRGGBB, or null to leave the light's colour alone. Deliberately an
/// int rather than a System.Drawing.Color so the config layer carries no UI dependency.</param>
public sealed record LightSetting(LightAction Action, int? Rgb, int BrightnessPct)
{
    public const int DefaultBrightnessPct = 100;

    public static LightSetting Parse(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return new LightSetting(LightAction.NoChange, null, DefaultBrightnessPct);

        var parts = raw.Split('|');
        var action = parts[0].Trim().ParseOrDefault();

        int? rgb = null;
        if (parts.Length > 1)
        {
            var colour = parts[1].Trim().TrimStart('#');
            // A malformed colour is dropped rather than failing the whole value — losing the colour
            // is recoverable, losing the On/Off action would silently stop the light reacting at all.
            if (colour.Length == 6 && int.TryParse(colour, System.Globalization.NumberStyles.HexNumber,
                    System.Globalization.CultureInfo.InvariantCulture, out var parsedRgb))
                rgb = parsedRgb;
        }

        var brightness = DefaultBrightnessPct;
        if (parts.Length > 2 && int.TryParse(parts[2].Trim(), out var parsedBrightness))
            brightness = parsedBrightness;

        // 0% is indistinguishable from Off but leaves the light "on" — clamp to a visible minimum
        // so a mis-set brightness can't look like a broken light.
        brightness = Math.Clamp(brightness, 1, 100);

        return new LightSetting(action, rgb, brightness);
    }

    /// <summary>Serialises back to the bare legacy form when nothing beyond the action is set, so
    /// enabling this feature doesn't rewrite every existing entry into a noisier format.</summary>
    public string ToConfigString() =>
        Rgb is null && BrightnessPct == DefaultBrightnessPct
            ? Action.ToConfigString()
            : $"{Action.ToConfigString()}|{(Rgb is int c ? $"#{c:X6}" : "")}|{BrightnessPct}";
}

#if INCLUDE_HOME_ASSISTANT
/// <summary>See docs/superpowers/specs/2026-07-26-home-assistant-lights-design.md. Three
/// independent light maps (entityId -> LightSetting string), one per trigger event: headset coming
/// online (also re-applied when AFK ends), headset going offline, and AFK starting (HMD proximity
/// OR VRChat's own AFK OSC parameter, OR'd — see HomeAssistantLightsManager). Values parse via
/// LightSetting.Parse, so entries predating colour/brightness still load as plain On/Off/NoChange.</summary>
public sealed class HomeAssistantConfig
{
    public bool Enabled { get; set; } = false;
    public string BaseUrl { get; set; } = "";
    public string AccessToken { get; set; } = "";
    public string SelectedAreaId { get; set; } = "";
    public Dictionary<string, string> HeadsetOnActions { get; set; } = new();
    public Dictionary<string, string> HeadsetOffActions { get; set; } = new();
    public Dictionary<string, string> AfkActions { get; set; } = new();
    public int AfkConsecutiveReadsBeforeFlip { get; set; } = 3;
    public int AfkPollIntervalMs { get; set; } = 2000;
    /// <summary>
    /// How long VRChat's own /avatar/parameters/AFK must stay set before it counts as AFK.
    /// VRChat raises that parameter whenever it loses focus — which includes opening the SteamVR
    /// dashboard — so without a hold-down the lights change every time you check the Steam menu.
    ///
    /// 30s comes from this machine's own logs: of 54 recorded AFK periods the median was 12
    /// seconds and 63% were under 30, while genuine ones ran to 25 minutes. The cost is that real
    /// AFK takes this long to register, which for lighting is not worth optimising away.
    ///
    /// Set to 0 to disable the hold entirely and flip immediately, as it behaved before.
    /// Only the OSC source is held: HmdActivityMonitor's proximity signal has its own
    /// consecutive-reads debounce and already reports the headset as worn while the dashboard is
    /// open, so it needs no delay.
    /// </summary>
    public int AfkOscHoldSeconds { get; set; } = 30;
}
#endif

/// <summary>
/// Heart rate, read from VRCOSC's Bluetooth Heartrate module over OSC.
///
/// The parameter names are whatever the user set in that module's own settings, so they are
/// configurable rather than assumed. The defaults here are the values read from this machine's
/// VRCOSC config on 2026-08-28 — which are also the module's own defaults.
///
/// There is no battery setting because the module publishes no battery value; see
/// HeartrateMonitor for why no other route to it exists either.
/// </summary>
public sealed class HeartrateConfig
{
    /// <summary>Off by default — it only does anything with VRCOSC running and configured.</summary>
    public bool Enabled { get; set; }

    /// <summary>Bool parameter that reports whether the strap is connected. VRCOSC calls this
    /// setting "connected"; its default parameter name is HR.</summary>
    public string ConnectedParameter { get; set; } = "HR";

    /// <summary>Int parameter carrying beats per minute. VRCOSC calls this setting "value"; its
    /// default parameter name is HRValue.</summary>
    public string BpmParameter { get; set; } = "HRValue";

    /// <summary>
    /// How long a reading stays believable. VRCOSC sends only on change, so a strap that dies
    /// mid-session simply stops sending: without this, its last reading would sit on screen
    /// indefinitely, looking live. Generous, because a resting heart rate genuinely can hold the
    /// same integer value for a while.
    /// </summary>
    public int StaleAfterSeconds { get; set; } = 60;
}

/// <summary>
/// Follows the default playback device to where the user's ears are: the headset while it is on,
/// their normal headphones once it comes off.
///
/// Devices are chosen by the user from a live list rather than matched on name, because endpoint
/// names are long, near-identical between similar hardware, and change when Windows re-enumerates.
/// Ids are stable and exact.
/// </summary>
/// <summary>
/// The Steam Frame measured floor fix (the FrameFloor part). VRSM commits the chaperone floor on an
/// avatar OSC button, from a measured height. All user-tunable values live here; device ids do not —
/// the probe reads live poses. Empty/zero defaults do nothing until the part is enabled and a button
/// is pressed.
/// </summary>
public sealed class FrameFloorConfig
{
    /// <summary>Avatar bool parameter (bare name, no /avatar/parameters/ prefix) whose rising edge
    /// runs a controller-on-floor probe.</summary>
    public string ProbeParam { get; set; } = "VRSM/FloorProbe";

    /// <summary>Avatar bool parameter whose rising edge runs a stand-and-press commit using the
    /// learned eye-height.</summary>
    public string StandingParam { get; set; } = "VRSM/FloorStanding";

    /// <summary>Eye-height (metres) learned from the last probe: HMD raw-Y minus the measured floor.
    /// A frame-independent physical delta, so it stays valid across Frame re-localizations and
    /// sessions. 0 = not yet learned; the standing button no-ops until a probe sets it.</summary>
    public double LearnedEyeHeightMeters { get; set; }

    /// <summary>Send an in-headset VRChat chatbox line confirming each commit / no-op.</summary>
    public bool ChatboxFeedback { get; set; } = true;
}

/// <summary>
/// The Steam Frame interactive playspace mover (the FramePlayspaceMover part). While that part is on
/// and SteamVR is up, a crash-isolated child lets you hold both triggers and drag the playspace.
/// Tunables only — no device ids; all defaults are safe and headset-agnostic.
/// </summary>
public sealed class FramePlayspaceMoverConfig
{
    /// <summary>Hand-movement → playspace-movement gain. 1 = the playspace tracks your hands 1:1;
    /// higher pulls you further per hand sweep. Kept modest so a stranger's first grab isn't violent.</summary>
    public double DragSpeed { get; set; } = 3.0;

    /// <summary>Low-pass smoothing on the hand midpoint before the gain, in (0,1]. 1 = raw (jittery on
    /// the Frame's noisy inside-out tracking); lower damps the shake at the cost of a little lag.
    /// Converges on the full offset with no steady-state error, so it does not reduce reach.</summary>
    public double DragSmoothing { get; set; } = 0.35;

    /// <summary>Input/commit poll interval in milliseconds. 40 ms (~25 Hz) is smooth without hammering
    /// the chaperone commit.</summary>
    public int PollIntervalMs { get; set; } = 40;

    /// <summary>Bool avatar parameters toggled over OSC while lock mode is on — all set true when lock
    /// engages, false when it releases/resets. Default is GoGo Loco's <c>Go/Stationary</c> (anchors the
    /// avatar locally and frees the thumbstick for the mover). Add your avatar's own params here, e.g. a
    /// synced floor-collider disable like <c>FloorCollider/Disabled$&lt;hash&gt;</c> so your tail stops
    /// clipping the floor while flying — those names are avatar-specific, so they live here, not in the
    /// default. Named without the <c>/avatar/parameters/</c> prefix, which the sender adds. Defaults to
    /// just <c>Go/Stationary</c> when left empty (applied at use, see ChildProcessMover). The default is
    /// deliberately an EMPTY list, not <c>{ "Go/Stationary" }</c>: the configuration binder APPENDS bound
    /// items to a pre-populated list rather than replacing it, which duplicated the entry every load.</summary>
    public List<string> LockModeParams { get; set; } = new();

    /// <summary>UDP port VRChat listens on for OSC input. 9000 is VRChat's default.</summary>
    public int OscPort { get; set; } = 9000;

    /// <summary>The standing-pose floor height (metres) the 3 s reset snaps to — a clean pose with
    /// identity rotation and X/Z recentred to 0, so reset reliably un-sticks you from the floor/geometry
    /// rather than returning to a drifted spot.</summary>
    public double ResetFloorY { get; set; } = -1.65;

    /// <summary>Show a SteamVR notification toast when lock mode switches / resets. Needs a notification
    /// overlay (XSOverlay / OVR Toolkit) running to render; harmless no-op otherwise.</summary>
    public bool Notifications { get; set; } = true;

    /// <summary>"Ghost shader" effect: while flying (lock-mode stick locomotion that slides the
    /// playspace through world geometry), ramp an avatar OSC float 0→1 so a Poiyomi fade/dissolve can
    /// make the avatar go transparent as you pass through walls, then ramp back to 0 when you stop.
    /// Off by default — it only does anything with a matching avatar parameter set up. The avatar side
    /// (a synced float driving <c>_Alpha</c>/<c>_DissolveAlpha</c> via a Direct BlendTree) is separate;
    /// this just drives the parameter.</summary>
    public bool GhostEnabled { get; set; } = false;

    /// <summary>Avatar OSC float parameter (bare name, no <c>/avatar/parameters/</c> prefix) ramped
    /// 0..1 while flying. Make it synced so other players see you fade. Default matches the avatar-side
    /// design.</summary>
    public string GhostParam { get; set; } = "Ghost";

    /// <summary>Seconds for the ghost float to fade fully in (0→1) or out (1→0). 0 snaps instantly.</summary>
    public double GhostRampSeconds { get; set; } = 0.25;
}

public sealed class AudioConfig
{
    /// <summary>Off by default: this changes a system-wide setting, which should be deliberate.</summary>
    public bool Enabled { get; set; }

    /// <summary>Legacy, bind-only: the old single global VR playback endpoint. Kept settable so the
    /// configuration binder still fills it from an existing appsettings.json, but [JsonIgnore] stops
    /// Save from writing it back — AudioConfigMigration moves its value onto the Quest profile's
    /// <see cref="HeadsetProfile.VrPlaybackDeviceId"/> on load, then clears it. Per-headset now.</summary>
    [JsonIgnore]
    public string VrDeviceId { get; set; } = "";

    /// <summary>Legacy, bind-only: the old away endpoint. Bound from old JSON, not re-saved
    /// ([JsonIgnore]); AudioConfigMigration copies it into <see cref="AwayPlaybackDeviceId"/> on load.</summary>
    [JsonIgnore]
    public string AwayDeviceId { get; set; } = "";

    /// <summary>The normal playback device restored once the headset is off (the user's desk
    /// headphones). Global — the same regardless of which headset was in use.</summary>
    public string AwayPlaybackDeviceId { get; set; } = "";

    /// <summary>The normal recording device restored once the headset is off (the user's desk mic).
    /// Global, symmetric with <see cref="AwayPlaybackDeviceId"/>.</summary>
    public string AwayRecordingDeviceId { get; set; } = "";

    /// <summary>Endpoints that must never become the default, enforced even when Windows selects
    /// one on its own — which it does whenever hardware arrives.</summary>
    public List<string> NeverDefaultDeviceIds { get; set; } = new();

    /// <summary>
    /// How long the headset must stay off before audio moves.
    ///
    /// Deliberately far shorter than the Home Assistant AFK hold (30s): waiting half a minute in
    /// silence after lifting the headset would be infuriating, while lights genuinely should not
    /// react to a glance at the dashboard. A few seconds is enough to stop it flapping when the
    /// headset is briefly moved. 0 switches immediately.
    /// </summary>
    public int SwitchDelaySeconds { get; set; } = 3;

    /// <summary>
    /// Raise the headset device to full volume when switching to it, so it is clearly audible.
    ///
    /// Sets the LEVEL only and never touches the mute flag. Those are separate pieces of state: a
    /// device muted on purpose has to stay muted when its level changes. Raising the level of a
    /// muted device is silent and harmless; unmuting one that was deliberately silenced is not.
    /// </summary>
    public bool SetVrDeviceToFullVolume { get; set; } = true;

    /// <summary>The level to use, 0-100. Rarely worth changing from 100, but a device with a hot
    /// amplifier might want less.</summary>
    public int VrDeviceVolumePercent { get; set; } = 100;

    /// <summary>
    /// Mute every OTHER playback device while in the headset, so nothing leaks into the room.
    ///
    /// Off by default, because it changes state the user can see and did not set. Switching the
    /// default device already sends ordinary applications to the headset; this only matters for
    /// software that targets a specific endpoint regardless of the default. Whatever is muted is
    /// restored when the session ends, and on shutdown, so speakers are never left silent with no
    /// explanation.
    /// </summary>
    public bool MuteOtherDevicesInVr { get; set; }
}

/// <summary>
/// When to freeze the applications opted into SuspendDuringSession.
///
/// Pressure-triggered rather than session-triggered: freezing an editor the moment SteamVR starts
/// pays the cost of an unusable application every session, including the ones where memory was
/// never short. The applications keep running until the machine actually needs the RAM back.
/// </summary>
public sealed class MemoryPressureConfig
{
    /// <summary>Free physical RAM below which the opted-in applications are frozen. Default is the
    /// level at which paging measurably hurt on this machine: at 3.2 GB free with 29.5 GB in the
    /// pagefile VRChat stuttered badly, while 22 GB free was completely clean.</summary>
    public double FreeMemoryThresholdGb { get; set; } = 8.0;

    /// <summary>How often to check free memory while a session is running. Cheap — one call to
    /// GlobalMemoryStatusEx — so this is about reacting promptly, not about cost.</summary>
    public int CheckIntervalSeconds { get; set; } = 10;

    /// <summary>
    /// Hard faults per second that must accompany the low reading before anything is frozen.
    ///
    /// Low available memory on its own is not evidence of a problem — Windows deliberately keeps
    /// almost nothing genuinely free, filling the rest with reclaimable cache. Paging is what
    /// actually hurts, and it is measurable: 297/sec here while VRChat stuttered, 64/sec once
    /// healthy. Requiring both turns "this number looks small" into "the machine is demonstrably
    /// paging". 0 disables the corroboration and goes back to memory alone.
    /// </summary>
    public double HardFaultsPerSecondThreshold { get; set; } = 200;

    /// <summary>
    /// How many consecutive checks must show pressure before acting.
    ///
    /// A single sample froze 52 processes on 2026-09-08 ten seconds into a session, while VRChat
    /// was still loading. Sustained pressure is a real problem; one transient spike during startup
    /// is just a game loading.
    /// </summary>
    public int ConsecutiveChecksRequired { get; set; } = 3;

    /// <summary>
    /// How long after a session starts to ignore pressure entirely.
    ///
    /// VRChat allocates heavily while it loads a world and its avatars — memory is at its most
    /// transient exactly then, and it resolves itself. Acting during that window freezes the user's
    /// applications to solve a problem that was about to disappear.
    /// </summary>
    public int GracePeriodSeconds { get; set; } = 90;
}

/// <summary>
/// Reminds you to charge tracked devices once a session ends.
///
/// Sampled DURING the session, because once SteamVR stops the devices are gone and their levels
/// cannot be read — the moment you want the answer is the moment you can no longer ask. The last
/// reading taken while the session was alive is what gets reported.
/// </summary>
public sealed class BatteryReminderConfig
{
    public bool Enabled { get; set; } = true;

    /// <summary>Battery percentage at or below which a device is worth charging. A device that is
    /// on charge is never reported however low it is.</summary>
    public int WarnBelowPercent { get; set; } = 30;

    /// <summary>How often to sample while a session runs. Each sample spawns a short-lived child
    /// process, so this is deliberately infrequent.</summary>
    public int SampleIntervalMinutes { get; set; } = 5;
}

/// <summary>Log file retention. The log directory reached 625 MB across 44 files before this
/// existed, because nothing ever deleted anything.</summary>
public sealed class LoggingConfig
{
    /// <summary>Delete log files older than this many days, checked at startup and at each
    /// midnight rollover. 0 or less disables pruning entirely.</summary>
    public int RetentionDays { get; set; } = 30;

    /// <summary>
    /// Where to write logs. Blank — the default — means %LOCALAPPDATA%\VrSessionMonitor\logs.
    ///
    /// Replaces Paths.LogDirectory, whose default was the relative "logs" and therefore resolved
    /// against the working directory. On this machine that had been persisted as an absolute path
    /// inside the source repo, where it grew to 625 MB. Set this only to deliberately put logs
    /// somewhere specific; leaving it blank is correct for almost everyone.
    /// </summary>
    public string Directory { get; set; } = "";
}

public sealed class MonitorConfig
{
    /// <summary>Every managed-app id this install has ever been offered, so an app the user
    /// deleted is not re-added by the next build (see ManagedAppDefaults.AddNewlyIntroducedApps).
    /// Not user-facing; delete an entry by hand to be offered that app again.</summary>
    public List<string> SeededAppIds { get; set; } = new();

    /// <summary>App ids whose default "Start when SteamVR starts" has already been applied once, so a
    /// user who unticks it isn't overridden on the next start. Not user-facing.</summary>
    public List<string> StartWithSteamVrDefaultsApplied { get; set; } = new();

    /// <summary>Headset profiles (see Config/HeadsetProfile.cs). Seeded once with Quest 2 (from
    /// Network.*) and Steam Frame.</summary>
    public List<HeadsetProfile> Headsets { get; set; } = new();
    /// <summary>Profile id to use regardless of detection; "" = auto-detect.</summary>
    public string PinnedHeadset { get; set; } = "";
    /// <summary>Written by the app: the most recently active headset, the tie-breaker when several
    /// profiles answer pings at once.</summary>
    public string LastActiveHeadset { get; set; } = "";
    /// <summary>Built-in headset profile ids already offered, so a deleted one isn't re-added.</summary>
    public List<string> SeededHeadsetIds { get; set; } = new();
    /// <summary>Headset profile ids already offered an auto-detected OpenXR runtime pre-fill (see
    /// OpenXrRuntimePrefill), so a value the user cleared isn't silently re-filled.</summary>
    public List<string> SeededOpenXrRuntimeIds { get; set; } = new();

    public LoggingConfig Logging { get; set; } = new();
    public BluetoothConfig Bluetooth { get; set; } = new();
    public HeartrateConfig Heartrate { get; set; } = new();
    public AudioConfig Audio { get; set; } = new();

    public FrameFloorConfig FrameFloor { get; set; } = new();
    public FramePlayspaceMoverConfig FramePlayspaceMover { get; set; } = new();
    public MemoryPressureConfig MemoryPressure { get; set; } = new();
    public BatteryReminderConfig BatteryReminder { get; set; } = new();
    public NetworkConfig Network { get; set; } = new();
    public PollingConfig Polling { get; set; } = new();
    public PathsConfig Paths { get; set; } = new();
    public UpdateCheckConfig Updates { get; set; } = new();
    public AdbConfig Adb { get; set; } = new();
#if INCLUDE_HOME_ASSISTANT
    public HomeAssistantConfig HomeAssistant { get; set; } = new();
#endif
    public EyeCameraAutoRestartConfig EyeCameraAutoRestart { get; set; } = new();
    public EyeTrackingOscFreshnessConfig EyeTrackingOscFreshness { get; set; } = new();
    public BaballoniaLifecycleConfig BaballoniaLifecycle { get; set; } = new();
    public FaceTrackingAutoFixConfig FaceTrackingAutoFix { get; set; } = new();
    public SRanipalServiceConfig SRanipalService { get; set; } = new();
    public SteamVrStuckSessionConfig SteamVrStuckSession { get; set; } = new();
    public VrcFaceTrackingLifecycleConfig VrcFaceTrackingLifecycle { get; set; } = new();
    public VrcOscLifecycleConfig VrcOscLifecycle { get; set; } = new();
    public VirtualHereSRanipalLifecycleConfig VirtualHereSRanipalLifecycle { get; set; } = new();
    public SlimeVrLifecycleConfig SlimeVrLifecycle { get; set; } = new();
    public OptimizationsConfig Optimizations { get; set; } = new();
    public SessionFlowConfig SessionFlow { get; set; } = new();
    public VrChatGroupAutomationConfig VrChatGroupAutomation { get; set; } = new();
    public List<TrackerConfig> Trackers { get; set; } = new();
    public List<EyeCameraConfig> EyeCameras { get; set; } = new();
    /// <summary>Per-app launch and window settings — see Config/ManagedApp.cs. Seeded once from the
    /// older scattered per-app toggles when empty (see LoadOrCreateDefault), so upgrading changes
    /// nothing observable.</summary>
    public List<ManagedApp> ManagedApps { get; set; } = new();

    /// <summary>The managed-app entry with this id, or null if it isn't configured. Callers treat
    /// null as "fall back to previous behaviour" rather than as an error, so a hand-edited config
    /// that drops an entry degrades instead of crashing.</summary>
    public ManagedApp? GetApp(string id) =>
        ManagedApps.FirstOrDefault(a => string.Equals(a.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Where to launch a managed app from — an exe path, or a Steam app id for SteamAppId apps.
    /// Mirrors the GetApp(id)?.Enabled ?? legacy pattern: the managed entry is authoritative, and
    /// the pre-ManagedApps Paths value is the fallback for configs written before this model, for
    /// entries hand-edited out, and for apps that were never seeded as managed (Steam itself and
    /// the Virtual Desktop Streamer).
    ///
    /// Blank counts as unset, not as an intentional empty target: the Apps tab writes "" rather
    /// than null when a field is cleared, so treating "" as authoritative would turn clearing the
    /// box into an unlaunchable app instead of a return to the previous path.
    ///
    /// The Paths.*Exe / *SteamAppId entries exist only to feed this fallback and ManagedAppDefaults
    /// seeding — nothing else reads them. They stay until configs written before ManagedApps have
    /// been rewritten by Save(); removing the properties outright would make the JSON deserializer
    /// silently ignore those keys and discard customized paths on upgrade.
    /// </summary>
    public string LaunchTargetFor(string id, string legacyPath) =>
        GetApp(id)?.Target is { Length: > 0 } target ? target : legacyPath;

    /// <summary>
    /// Whether to launch an app with __COMPAT_LAYER=RunAsInvoker to skip its UAC prompt.
    ///
    /// builtInDefault is what the call site did before this became a setting, and it applies both
    /// when the app has no managed entry and when its entry predates the property (null). Without
    /// that, upgrading would read a missing value as false and switch the prompts back on for
    /// sr_runtime — which is the whole thing this suppresses.
    /// </summary>
    public bool SuppressUacFor(string id, bool builtInDefault) =>
        GetApp(id)?.SuppressUacPrompt ?? builtInDefault;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
    };

    /// <summary>Loading goes through Microsoft.Extensions.Configuration (the standard .NET
    /// config idiom) rather than a raw JsonSerializer.Deserialize call. Saving still uses
    /// System.Text.Json directly below — IConfiguration is deliberately read-only with no
    /// supported way to write settings back out, a real framework limitation (not something
    /// ASP.NET itself solves either), and this app's tray toggles need to persist clicks. So
    /// this is intentionally hybrid: standard binding for reads, a hand-rolled writer for saves.
    ///
    /// Same gotcha as always with this kind of load-or-default pattern: a JSON key that's
    /// missing from an existing appsettings.json (e.g. after adding a new config field) binds to
    /// that property's own C# default, NOT whatever CreateDefault() would have seeded — Get&lt;T&gt;
    /// has the same "missing key keeps the property initializer's value" semantics the old
    /// System.Text.Json call had. Delete appsettings.json to force full regeneration if that
    /// ever matters.</summary>
    public static MonitorConfig LoadOrCreateDefault(string path)
    {
        if (File.Exists(path))
        {
            try
            {
                var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
                var configuration = new ConfigurationBuilder()
                    .SetBasePath(directory)
                    .AddJsonFile(Path.GetFileName(path), optional: false, reloadOnChange: false)
                    .Build();

                var loaded = configuration.Get<MonitorConfig>();
                if (loaded is not null)
                {
                    // One-time migration: an empty list means this config predates ManagedApps, so
                    // seed it from the older per-app toggles. Deliberately not written back here —
                    // the first Save() persists it, so a read-only run doesn't rewrite the file.
                    if (loaded.ManagedApps.Count == 0)
                        loaded.ManagedApps = ManagedAppDefaults.SeedInitial(loaded);
                    else
                        ManagedAppDefaults.AddNewlyIntroducedApps(loaded);
                    HeadsetProfiles.SeedDefaults(loaded);
                    AudioConfigMigration.Apply(loaded);
                    return loaded;
                }

                Log.Warn("Config", $"'{path}' parsed to nothing usable — starting with in-memory defaults instead. The file itself is left untouched; fix it by hand or re-save settings from the app to overwrite it.");
            }
            catch (Exception ex)
            {
                // A crash or a race mid-write (see Save's atomic-replace below) could otherwise
                // leave appsettings.json truncated/corrupt, which used to prevent the app from
                // starting at all — nothing further up the call chain to Program.Main caught this.
                // Deliberately does NOT overwrite the file here: it's left in place for manual
                // recovery/inspection, and only gets replaced if/when the app later saves settings.
                Log.Warn("Config", $"Failed to load '{path}' ({ex.GetType().Name}: {ex.Message}) — starting with in-memory defaults instead of crashing. The file itself is left untouched.");
            }

            return CreateDefault();
        }

        var defaultConfig = CreateDefault();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(defaultConfig, JsonOptions));
        return defaultConfig;
    }

    /// <summary>Writes via a temp file + atomic swap rather than a direct File.WriteAllText, so a
    /// crash or a concurrent Save race (see OptimizationsManager's _saveLock — this method itself
    /// isn't synchronized, callers are responsible for that) can't leave appsettings.json
    /// truncated/half-written on disk.</summary>
    public void Save(string path)
    {
        // Process-wide: saves come from UI handlers, OptimizationsManager and HeadsetMonitor's
        // thread (LastActiveHeadset). They all share one ".tmp" name, so unserialized saves collide
        // with "file in use" IOExceptions (reproduced by a parallel-save test).
        lock (SaveLock)
        {
            var directory = Path.GetDirectoryName(path)!;
            Directory.CreateDirectory(directory);

            var tempPath = path + ".tmp";
            File.WriteAllText(tempPath, JsonSerializer.Serialize(this, JsonOptions));

            // Antivirus / the search indexer briefly open a just-written file; File.Replace then
            // fails with "Unable to remove the file to be replaced". Retry a few times before giving up.
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    if (File.Exists(path))
                        File.Replace(tempPath, path, null);
                    else
                        File.Move(tempPath, path);
                    return;
                }
                catch (IOException) when (attempt < 8)
                {
                    Thread.Sleep(25 * attempt);
                }
            }
        }
    }

    private static readonly object SaveLock = new();

    // Deliberately empty — this is what a fresh clone gets. Trackers/cameras are entirely
    // hardware-specific, so shipping someone else's real network topology in source doesn't
    // help anyone. Either fill in appsettings.json by hand (see appsettings.example.json for
    // the shape) or use the tray menu's "Auto-detect trackers/cameras" action, which queries
    // SlimeVR's own API and reads Baballonia's camera fields directly (see SlimeVrDiscovery /
    // BaballoniaAutomation.TryReadCameraAddress).
    public static MonitorConfig CreateDefault()
    {
        var config = new MonitorConfig
        {
            Trackers = new List<TrackerConfig>(),
            EyeCameras = new List<EyeCameraConfig>(),
        };
        config.ManagedApps = ManagedAppDefaults.SeedInitial(config);
        HeadsetProfiles.SeedDefaults(config);
        return config;
    }
}
