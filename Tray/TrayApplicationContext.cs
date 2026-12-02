using System.Diagnostics;
using System.Linq;
using VrSessionMonitor.Config;
using VrSessionMonitor.Logging;
using VrSessionMonitor.Modules;
using VrSessionMonitor.Modules.ModuleSystem;
using VrSessionMonitor.Optimizations;
#if INCLUDE_HOME_ASSISTANT
using VrSessionMonitor.Modules.HomeAssistant;
#endif

namespace VrSessionMonitor.Tray;

public sealed class TrayApplicationContext : ApplicationContext
{
    private readonly NotifyIcon _notifyIcon;
    private readonly MonitorConfig _config;
    private readonly string _configPath;
    private readonly HeadsetMonitor _headset;
    /// <summary>What each compiled-in optional module contributed (see ModuleCatalog).</summary>
    private readonly List<ModuleContributions> _moduleContributions;
    private readonly SlimeVrTrackerMonitor _trackers;
    private readonly SteamVrMonitor _steamVr;
    private readonly VrChatMonitor _vrChat;
    private readonly FaceTrackingMonitor _faceTracking;
    private readonly EyeTrackingMonitor _eyeTracking;
    private readonly VrcFaceTrackingLifecycleManager _vrcFtLifecycle;
    private readonly VrcOscLifecycleManager _vrcOscLifecycle;
    private readonly VirtualHereSRanipalLifecycleManager _vhSranipalLifecycle;
    private readonly SlimeVrMotionMonitor _slimeMotion;
    private readonly SlimeVrLifecycleManager _slimeLifecycle;
    private readonly FirmwareNotificationListener _firmwareNotify;
    private readonly UpdateChecker _updateChecker;
    private readonly AdbController _adb;
    private readonly SessionOrchestrator _orchestrator;
    private readonly Modules.OpenXr.OpenXrRuntimeStore _openXrRuntimeStore;
    private readonly ManagedAppWindowService _managedApps;
    private readonly HeartrateMonitor _heartrate;
    private readonly SessionPriorityService _sessionPriority;
    private readonly Modules.Suspend.SessionSuspendService _sessionSuspend;
    private readonly Modules.Audio.SessionAudioService _sessionAudio;
    private readonly Modules.Audio.MicUnmuteKeeper? _micKeeper;
    private readonly Modules.Battery.BatteryReminderService _batteryReminder;
    // Avatar tracking falls back to OSCQuery over plain HTTP (VrChatOscQueryClient, always compiled),
    // so the Status tab's avatar row works in an OSC-off build too; live /avatar/change updates just
    // need the listener.
    private readonly AvatarTracker _avatar = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) + "Low", "VRChat", "VRChat", "OSC"));
    private DateTime _lastAvatarQueryUtc = DateTime.MinValue;

    /// <summary>The avatar currently worn in VRChat (id + name), for the Status tab and autocomplete.</summary>
    public AvatarTracker Avatar => _avatar;
#if INCLUDE_OSC
    private VrChatOscListener? _oscListener;
    // VRChat's AFK arrives over OSC only when it CHANGES. Until a live value (or a seeded one) is
    // known for the current SteamVR session, ask OSCQuery for it — see SeedAfkIfUnknownAsync.
    private volatile bool _afkKnown;
    private volatile bool _steamVrFullyRunning;
    private DateTime _lastAfkQueryUtc = DateTime.MinValue;
#endif
    private readonly Modules.Bluetooth.BluetoothPresenceMonitor _bluetooth;
    private readonly Modules.Bluetooth.BluetoothTriggeredLauncher _bluetoothLauncher;

    /// <summary>Whether a tracked device is visible right now. Safe to call when scanning never
    /// started (no adapter, radio off) — it simply reports absent.</summary>
    public bool IsBluetoothDevicePresent(string address) => _bluetooth.Registry.IsPresent(address);

    // ── Session freeze, surfaced to the Status tab's per-app toggles ──

    /// <summary>Apps that may be frozen this session, whether or not any are frozen yet - the
    /// toggle list has to exist before pressure ever fires, otherwise there is nothing to
    /// pre-emptively thaw.</summary>
    public IReadOnlyList<string> FreezableAppNames =>
        _config.ManagedApps.Where(a => a.SuspendDuringSession).Select(a => a.DisplayName).ToList();

    /// <summary>One row per running process of every opted-in app. Enumerates processes, so call
    /// it off the UI thread.</summary>
    public IReadOnlyList<Modules.Suspend.FreezeProcessRow> GetFreezeProcessRows() => _sessionSuspend.GetProcessRows();

    /// <summary>Thaw a whole app for the rest of the session ("Thaw all").</summary>
    public void ThawApp(string displayName) => _sessionSuspend.ThawApp(displayName);

    /// <summary>Hand a whole app back to the pressure logic and freeze it now ("Freeze all").</summary>
    public void RefreezeApp(string displayName) => _sessionSuspend.RefreezeApp(displayName);

    /// <summary>Thaw one process for the rest of the session.</summary>
    public void ThawProcess(int processId) => _sessionSuspend.ThawProcess(processId);

    /// <summary>Freeze one process now.</summary>
    public void FreezeProcess(int processId) => _sessionSuspend.FreezeProcess(processId);

    /// <summary>Called after the opted-in set changes so unticking takes effect immediately
    /// instead of at the end of the session.</summary>
    public void ReconcileFrozenApps() => _sessionSuspend.ReconcileWithConfig();

    /// <summary>
    /// One line combining the two independent things we know about the heart rate monitor: whether
    /// the strap is switched on (our own passive BLE scan) and whether readings are arriving
    /// (VRCOSC, over OSC). They are worth reporting separately because they disagree in a way that
    /// tells you what to fix — a strap that is on but silent means VRCOSC has not connected to it,
    /// while readings with no BLE sighting is normal, since many peripherals stop advertising once
    /// something connects.
    /// </summary>
    public string SummarizeHeartrate()
    {
        if (!_config.Heartrate.Enabled && !_config.Bluetooth.Enabled)
            return "not enabled";

        var parts = new List<string>();

        if (_config.Heartrate.Enabled)
            parts.Add(_heartrate.Summarize());

        // Only mention the strap when one is actually tracked, and only when it adds information.
        var strap = _config.Bluetooth.Devices.FirstOrDefault(d =>
            _bluetooth.Registry.LastSighting(d.Address)?.LooksLikeHeartRateMonitor == true);
        if (strap is not null && _bluetooth.Registry.IsPresent(strap.Address))
            parts.Add("strap switched on");

        return parts.Count == 0 ? "no data" : string.Join(", ", parts);
    }

    /// <summary>State dot for the heart rate row: green only when a fresh reading is arriving,
    /// amber when something is present but not delivering (strap on but nothing connected, or a
    /// reading gone stale), grey when the feature is simply off.</summary>
    public StatusLevel HeartrateStatusLevel()
    {
        if (!_config.Heartrate.Enabled) return StatusLevel.Unknown;

        var state = _heartrate.Current;
        if (state.LastUpdateUtc is null) return StatusLevel.Unknown; // nothing has ever arrived
        if (!_heartrate.IsFresh) return StatusLevel.Warning;
        if (!state.Connected) return StatusLevel.Warning;
        return state.Bpm > 0 ? StatusLevel.Good : StatusLevel.Warning;
    }

    /// <summary>Live warnings for the Status tab: the conditions that have actually cost frames
    /// here. Memory is read fresh each call; the avatar settings come from VRChat's own registry
    /// keys, which it writes on exit, so they reflect the last session it closed.</summary>
    public IReadOnlyList<SessionWarning> CurrentSessionWarnings()
    {
        var list = new List<SessionWarning>();

        try
        {
            var info = GC.GetGCMemoryInfo();
            var freeGb = (info.TotalAvailableMemoryBytes - info.MemoryLoadBytes) / (double)(1024 * 1024 * 1024);
            if (SessionHealthCheck.CheckMemory(freeGb, PagefileUsageGb(), _sessionSuspend.FrozenWorkingSetGb) is SessionWarning m) list.Add(m);
        }
        catch (Exception ex) { Log.Debug("Health", $"Memory check failed: {ex.Message}"); }

        var (rating, maxAvatars) = SessionHealthCheck.ReadVrChatAvatarSettings();
        if (SessionHealthCheck.CheckAvatarLimits(rating, maxAvatars) is SessionWarning a) list.Add(a);

        if (_sessionSuspend.FrozenCount > 0)
            list.Add(new SessionWarning(
                $"{_sessionSuspend.FrozenCount} process(es) frozen: {string.Join(", ", _sessionSuspend.FrozenAppNames)}",
                "These are paused for the session and will look unresponsive until it ends. They resume automatically when SteamVR stops, or when this app exits."));

        return list;
    }

    private static double PagefileUsageGb()
    {
        try
        {
            using var searcher = new System.Management.ManagementObjectSearcher("SELECT CurrentUsage FROM Win32_PageFileUsage");
            foreach (var o in searcher.Get())
                return Convert.ToDouble(o["CurrentUsage"]) / 1024.0;
        }
        catch { /* pagefile may be disabled, or WMI unavailable */ }
        return 0;
    }

    /// <summary>Playback endpoints for the audio settings pickers. Returns an empty list rather
    /// than throwing when the COM enumeration is unavailable, so the tab still opens.</summary>
    public IReadOnlyList<Modules.Audio.AudioDevice> GetAudioPlaybackDevices() =>
        new Modules.Audio.AudioDeviceController().GetPlaybackDevices();

    /// <summary>Recording (capture) endpoints for the audio settings pickers. Same fail-soft shape
    /// as <see cref="GetAudioPlaybackDevices"/>.</summary>
    public IReadOnlyList<Modules.Audio.AudioDevice> GetAudioRecordingDevices() =>
        new Modules.Audio.AudioDeviceController().GetRecordingDevices();

    /// <summary>Everything the scan has seen this run, for the settings picker.</summary>
    public IReadOnlyList<Modules.Bluetooth.BleDeviceSighting> DiscoveredBluetoothDevices() =>
        _bluetooth.Registry.EverSeen.ToList();
    private readonly OptimizationsManager _optimizations;
    private readonly SettingsForm _settingsForm;
#if INCLUDE_HOME_ASSISTANT
    private readonly HomeAssistantClient _homeAssistantClient;
    private readonly HomeAssistantAreaDiscovery _homeAssistantDiscovery;
    private List<LightInfo> _homeAssistantLightsInSelectedArea = new();
    private HomeAssistantLightsManager? _homeAssistantManager;
    private HmdActivityMonitor? _hmdActivity;
    private readonly VrChatGroupAutomationMonitor _groupAutomation;

    internal bool HomeAssistantIsConnected => _homeAssistantClient.IsConnected;
#endif

    public TrayApplicationContext()
    {
        // Config and logs live in %LOCALAPPDATA%\VrSessionMonitor, not next to the executable —
        // see AppPaths for the config-loss hazard that motivated the move.
        AppPaths.EnsureCreated();
        var migrated = AppPaths.MigrateLegacyConfigIfNeeded();
        _configPath = AppPaths.ConfigFilePath;
        _config = MonitorConfig.LoadOrCreateDefault(_configPath);

        // Logging.Directory is authoritative; Paths.LogDirectory is retired. The old setting
        // defaulted to the relative "logs" and so followed the working directory — on this machine
        // it had been persisted as an absolute path inside the source repo, where it reached 625 MB.
        var logDir = _config.Logging.Directory is { Length: > 0 } configured
            ? configured
            : AppPaths.LogDirectory;
        Log.Init(logDir, _config.Logging.RetentionDays);

        // Apply the same retention to wherever logs used to be written, once, so the existing
        // backlog is cleaned up rather than orphaned at whatever size it had reached. Only prunes
        // by our own filename pattern and never touches the file currently open.
        var legacyLogDir = _config.Paths.LogDirectory;
        if (legacyLogDir is { Length: > 0 }
            && !string.Equals(Path.GetFullPath(legacyLogDir), Path.GetFullPath(logDir), StringComparison.OrdinalIgnoreCase)
            && Directory.Exists(legacyLogDir))
        {
            var pruned = LogRetention.Prune(legacyLogDir, _config.Logging.RetentionDays,
                onProblem: problem => Log.Debug("Log", problem));
            Log.Info("Log", pruned > 0
                ? $"Logs now live in {logDir}. Applied the {_config.Logging.RetentionDays}-day retention to the previous directory ({legacyLogDir}) and removed {pruned} old file(s); anything newer was left for you to delete."
                : $"Logs now live in {logDir}. The previous directory ({legacyLogDir}) had nothing past the retention window.");
        }

        if (migrated)
            Log.Info("AppPaths", $"Moved the existing config from {AppPaths.LegacyConfigFilePath} to {_configPath}. The old copy was left in place.");

        // Logged after a live incident where the running tray process was 4 days older than the
        // latest committed fix — it had never been rebuilt/restarted, so none of several days'
        // worth of fixes were actually active. Compare this against `git log` to catch that early
        // instead of having to check Get-Process/file mtimes by hand.
        var buildTime = File.GetLastWriteTime(System.Reflection.Assembly.GetExecutingAssembly().Location);
        Log.Info("Tray", $"Build timestamp: {buildTime:yyyy-MM-dd HH:mm:ss} (exe last written then — compare against `git log` if behavior seems stale)");

        Log.Info("Tray", $"Config loaded from {_configPath}");
        Log.Info("Tray", $"Headset target: {_config.Network.HeadsetIp} ({_config.Network.HeadsetName})");
        Log.Info("Tray", $"Trackers configured: {_config.Trackers.Count}");

        // Fire-and-forget: may pop a single UAC prompt on first run (or again if declined) — see
        // SRanipalServicePermissions' doc for why this is a one-time grant, not a recurring ask.
        _ = SRanipalServicePermissions.EnsureStartStopPermissionAsync(_config);

        _headset = new HeadsetMonitor(_config);
        _trackers = new SlimeVrTrackerMonitor(_config);
        _steamVr = new SteamVrMonitor(_config);
        _vrChat = new VrChatMonitor(_config);
        _faceTracking = new FaceTrackingMonitor(_config);
        _eyeTracking = new EyeTrackingMonitor(_config);
        _vrcFtLifecycle = new VrcFaceTrackingLifecycleManager(
            _config,
            () => _eyeTracking.Current.Any(c => c.Online),
            () => _faceTracking.Current.ViveCameraDevicePresent,
            // The Steam Frame tracks eyes+face on-device and streams to VRCFaceTracking over the
            // network, so no PC-side eye/Vive hardware ever shows — keep VRCFaceTracking alive
            // whenever the active headset is an online remote-face-tracking profile.
            remoteFaceTrackerPresent: () =>
                _headset.IsOnline &&
                (HeadsetProfiles.Find(_config, _headset.ActiveHeadsetId)?.Part(HeadsetPartNames.RemoteFaceTracking) ?? false));
        _vrcOscLifecycle = new VrcOscLifecycleManager(_config, _vrChat);
        _vhSranipalLifecycle = new VirtualHereSRanipalLifecycleManager(
            _config, _headset, () => _faceTracking.Current.ViveCameraDevicePresent);
        _slimeMotion = new SlimeVrMotionMonitor(_config);
        _slimeLifecycle = new SlimeVrLifecycleManager(
            _config,
            () => _steamVr.Current.VrServerRunning,
            () => _headset.IsOnline,
            () => _slimeMotion.TrackersIdle);
        _firmwareNotify = new FirmwareNotificationListener(_config);
        _updateChecker = new UpdateChecker(_config);
        _adb = new AdbController(_config);
        // OpenXR runtime auto-selection per headset. One store reads/switches the active runtime; the
        // first switch that needs HKLM write access triggers a one-time elevated ACL grant (see
        // RegistryAccessGrant), after which writes are unprivileged. Pre-fill the obvious runtime for
        // the built-in Quest (VDXR) / Frame (SteamVR) profiles when this machine actually has it, once.
        _openXrRuntimeStore = new Modules.OpenXr.OpenXrRuntimeStore(
            new Optimizations.RegistryAccessor(),
            paths => Optimizations.RegistryAccessGrant.GrantWriteAccessAsync(paths));
        var seededOpenXrBefore = _config.SeededOpenXrRuntimeIds.Count;
        Modules.OpenXr.OpenXrRuntimePrefill.Apply(_config, _openXrRuntimeStore.ListAvailable());
        if (_config.SeededOpenXrRuntimeIds.Count != seededOpenXrBefore) _config.Save(_configPath);

        // The VR devices follow the active headset. Read the SESSION-scoped id (the orchestrator's,
        // set for the running session), NOT _headset.ActiveHeadsetId, which clears to "" when the
        // headset reports offline — that would hand the previous headset's devices on the first
        // switch after swapping headsets, the exact case this feature exists for. Evaluated lazily,
        // so the modules attached below can take it before the orchestrator exists.
        Func<HeadsetProfile?> activeProfile = () => HeadsetProfiles.Find(_config, _orchestrator.ActiveHeadsetId);

        // Optional compile-time modules (see ModuleCatalog). They attach before the orchestrator is
        // built because their session phases are part of it. The chatbox needs the OSC packages, so
        // an OSC-off build hands modules none.
        IChatbox? chatbox = null;
#if INCLUDE_OSC
        chatbox = new OscChatbox();
#endif
        var moduleContext = new ModuleContext(
            _config,
            SaveConfig: () => _config.Save(_configPath),
            Headset: _headset,
            SteamVrServerRunning: () => _steamVr.Current.VrServerRunning,
            // Guarded: SteamVrMonitor raises this inside its polling loop, where a throwing module
            // handler would skip the core handlers after it and end the loop for the session.
            OnSteamVrFullyRunningChanged: handler => _steamVr.FullyRunningChanged += ModuleHost.Guard("SteamVR", handler),
            ActiveSessionProfile: activeProfile,
            Chatbox: chatbox,
            Notify: msg => SteamVrNotifier.TryNotify(_config, msg));
        _moduleContributions = ModuleHost.AttachAll(ModuleCatalog.All, moduleContext);

        _orchestrator = new SessionOrchestrator(_config, _trackers, _updateChecker, _adb, openXr: _openXrRuntimeStore,
            phases: _moduleContributions.SelectMany(c => c.SessionPhases));
        _managedApps = new ManagedAppWindowService(_config, new ProcessLauncher());

        // Passive BLE presence: never connects, so it cannot take the heart rate strap away from
        // VRCOSC or a toy away from Intiface. See BluetoothPresenceMonitor.
        // Heart rate arrives over OSC, not Bluetooth: the value lives behind a GATT characteristic
        // and a BLE peripheral takes only one connection, which VRCOSC already holds.
        _heartrate = new HeartrateMonitor(_config);
        _sessionPriority = new SessionPriorityService(_config, new ProcessPriorityController());
        _sessionSuspend = new Modules.Suspend.SessionSuspendService(_config, new Modules.Suspend.ProcessSuspender());
        // A previous instance killed or crashed mid-session never ran its resume path, leaving its
        // frozen apps stranded. Resume any opted-in app found already frozen before doing anything else.
        _sessionSuspend.ResumeOrphanedFreezes();
        _sessionAudio = new Modules.Audio.SessionAudioService(_config, new Modules.Audio.AudioDeviceController(),
            activeProfile: activeProfile);

        // Opt-in mic-unmute keeper (Frame's self-re-muting mic). Tick self-guards on Enabled/part/
        // context, but only wire it when audio switching is on, mirroring the AFK wiring.
        if (_config.Audio.Enabled)
        {
            _micKeeper = new Modules.Audio.MicUnmuteKeeper(_config, new Modules.Audio.AudioDeviceController(), activeProfile);
            _sessionAudio.ContextApplied += _micKeeper.OnContextChanged;
        }

        // Battery levels can only be read WHILE a session runs; once SteamVR stops the devices are
        // gone. Sample through the session, report at the end.
        _batteryReminder = new Modules.Battery.BatteryReminderService(_config);
        _batteryReminder.ChargeReminder += devices =>
        {
            // Marshal to the UI thread: this fires from the sampling timer.
            void Show()
            {
                using var dialog = new BatteryReminderDialog(devices, _config.BatteryReminder.SampleIntervalMinutes);
                dialog.ShowDialog();
            }

            if (_settingsForm.InvokeRequired) _settingsForm.BeginInvoke(Show); else Show();
        };
#if INCLUDE_OSC
        // ONE OSCQuery service for every consumer. VRChat fans parameters out to each service it
        // discovers, so a second one would work — but it means a second mDNS advertisement, a
        // second HTTP server and a second socket for no benefit, and anyone reading the OSC debug
        // panel in VRChat would see this app listed twice.
        var oscParameters = _heartrate.ParameterNames.ToList();

        // VRChat's AFK flag now has two consumers: the Home Assistant light map, and audio
        // switching. Audio does not depend on Home Assistant at all, so this subscription cannot
        // sit behind that guard — with HA compiled out, audio would silently never switch.
        var wantAfk = _config.Audio.Enabled;
#if INCLUDE_HOME_ASSISTANT
        wantAfk |= _config.HomeAssistant.Enabled;
#endif
        if (wantAfk) oscParameters.Add(VrChatOscParameters.Afk);
        // Avatar tracking rides on the same listener: group automation re-sends its value after an
        // avatar change, and the Status tab / parameter autocomplete follow the worn avatar.
        var wantAvatar = _config.VrChatGroupAutomation.Enabled;
        // Optional modules' parameters (e.g. the Frame floor buttons) ride the same listener. They must
        // be in the set at construction (the listener freezes its parameter set there), so enabling a
        // module part that adds parameters takes effect on restart.
        var moduleParameters = ModuleHost.CollectOscParameters(ModuleCatalog.All, _config);
        oscParameters.AddRange(moduleParameters);
        var moduleOscHandlers = _moduleContributions.SelectMany(c => c.OscHandlers).ToList();
        if (oscParameters.Count > 0 || wantAvatar || moduleOscHandlers.Count > 0)
        {
            _oscListener = new VrChatOscListener(_config, oscParameters, _avatar);
            if (_config.Heartrate.Enabled) _oscListener.ParameterReceived += _heartrate.OnParameter;

            // Audio follows the headset coming off, with its own short hold — see
            // SessionAudioService for why it does not reuse the 30s lights hold.
            if (_config.Audio.Enabled)
                _oscListener.ParameterReceived += (address, value) =>
                {
                    if (address.EndsWith("/" + VrChatOscParameters.Afk, StringComparison.OrdinalIgnoreCase))
                        _sessionAudio.OnAfkChanged(value is true);
                };
            _oscListener.ParameterReceived += (address, _) =>
            {
                if (address.EndsWith("/" + VrChatOscParameters.Afk, StringComparison.OrdinalIgnoreCase))
                    _afkKnown = true;
            };

            // Modules' OSC handlers (e.g. the Frame's measured floor fix).
            foreach (var handler in moduleOscHandlers)
                _oscListener.ParameterReceived += handler;
        }
#endif

        _bluetooth = new Modules.Bluetooth.BluetoothPresenceMonitor(_config);
        _bluetoothLauncher = new Modules.Bluetooth.BluetoothTriggeredLauncher(_config, new ProcessLauncher());
        _bluetooth.TrackedDeviceAppeared += (device, sighting) =>
            _ = _bluetoothLauncher.OnTrackedDeviceAppearedAsync(device, sighting);
        var optimizationChecks = OptimizationRegistry.BuildAll(
            new RegistryAccessor(), new WindowsServiceController(),
            CpuInfo.GetName, PowercfgRunner.RunAsync, PowercfgRunner.RunElevatedAsync);
        _optimizations = new OptimizationsManager(_config, _configPath, optimizationChecks);
#if INCLUDE_HOME_ASSISTANT
        _homeAssistantClient = new HomeAssistantClient(_config);
        _homeAssistantDiscovery = new HomeAssistantAreaDiscovery(_homeAssistantClient);
        _homeAssistantManager = new HomeAssistantLightsManager(_config, _homeAssistantClient, _headset);
        _hmdActivity = new HmdActivityMonitor(_config);
        _groupAutomation = new VrChatGroupAutomationMonitor(_config);
#endif

        // Replaces the old tray ContextMenuStrip entirely (see git history around 2026-08-09) —
        // see SettingsForm's own doc comment for why. Created once and shown/hidden from here on,
        // never recreated.
        _settingsForm = new SettingsForm(this, _config, _configPath, _headset, _trackers, _steamVr,
            _vrChat, _faceTracking, _eyeTracking, _vrcFtLifecycle, _vrcOscLifecycle, _vhSranipalLifecycle, _slimeLifecycle, _firmwareNotify, _orchestrator, _optimizations, _managedApps, _moduleContributions, _openXrRuntimeStore);

        _notifyIcon = new NotifyIcon
        {
            // Pulls the icon straight off this exe's own embedded resource (set via
            // <ApplicationIcon>icon.ico</ApplicationIcon> in the csproj) rather than shipping a
            // second copy of the file — one source of truth for both the taskbar/Explorer icon
            // and the tray icon. Falls back to the generic system icon on the off chance
            // extraction fails for some reason (e.g. running from a path Windows can't resolve).
            Icon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? System.Drawing.SystemIcons.Application,
            Text = "VR Session Monitor",
            Visible = true,
        };

        // Logs the exception text that would otherwise only ever appear in a JIT-debugging popup
        // dialog (or nowhere at all, for a non-UI-thread exception) — added after several rounds of
        // asking the user to hand-transcribe a crash dialog during the 2026-08-02/03 tray-menu
        // investigation. Application.ThreadException only fires for the WinForms UI thread; the
        // AppDomain handler covers everything else, though the process still terminates after
        // either fires (this is purely so the crash gets into the log before that happens).
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Error("Tray", $"UnhandledException: {e.ExceptionObject}");
        System.Windows.Forms.Application.ThreadException += (_, e) => Log.Error("Tray", $"ThreadException: {e.Exception}");

        // Left-click opens the Status tab, right-click opens the Settings tab — replaces the old
        // right-click ContextMenuStrip entirely. A plain Form doesn't have that menu's handle-
        // creation fragility (see SettingsForm's doc), so there's no retry/rebuild machinery
        // needed here the way ShowTrayMenuWithRetry/RebuildMenuInstance used to require.
        _notifyIcon.MouseUp += (_, e) =>
        {
            Log.Trace("Tray", $"NotifyIcon.MouseUp button={e.Button}");
            if (e.Button == MouseButtons.Left) _settingsForm.ToggleOnTab(0);
            else if (e.Button == MouseButtons.Right) _settingsForm.ToggleOnTab(_settingsForm.SettingsTabIndex);
            else if (e.Button == MouseButtons.Middle && _settingsForm.HomeAssistantTabIndex >= 0) _settingsForm.ToggleOnTab(_settingsForm.HomeAssistantTabIndex);
        };

        _headset.StateChanged += OnHeadsetStateChanged;
        _headset.StateChanged += _orchestrator.OnHeadsetStateChanged;
        _orchestrator.StateChanged += (_, state) => _settingsForm.UpdateSessionStatus(state.ToString());
        // A profile whose headset module is compiled out runs no session; say so where the state shows.
        _orchestrator.HeadsetNotSupported += (_, message) => _settingsForm.UpdateSessionStatus(message);
        _orchestrator.UpdateFindingsAvailable += OnUpdateFindingsAvailable;
        _firmwareNotify.NotificationReceived += (_, _) => _settingsForm.RefreshFirmwareLabel();
        _steamVr.FullyRunningChanged += running => _ = _optimizations.HandleSteamVrRunningChangedAsync(running);
        // Apps ticked "Start when SteamVR starts" (e.g. OVR Advanced Settings) — what SteamVR's own
        // startup-overlay list used to do, now following this app's settings.
        _steamVr.FullyRunningChanged += running =>
        {
            if (running)
            {
                var launcher = new ProcessLauncher();
                _ = SteamVrStartLauncher.LaunchDueAppsAsync(_config, launcher, SteamUriLauncher.CreateDefault(ProcessLauncher.IsRunning));
            }
        };
        // Same session boundary drives per-app CPU priority: lower a background app while the
        // session runs, put it back afterwards.
        _steamVr.FullyRunningChanged += running => _sessionPriority.HandleSteamVrRunningChanged(running);
        // Freezing background apps frees their RAM for the session; thawed when it ends.
        _steamVr.FullyRunningChanged += running => _sessionSuspend.HandleSteamVrRunningChanged(running);
        // Audio follows the ears, not the session — but a session ending is a certain "headset off".
        _steamVr.FullyRunningChanged += running => { if (!running) { _sessionAudio.OnSessionEnded(); _micKeeper?.OnContextChanged(Modules.Audio.ListeningContext.Away); } };
        // A new session starts with VRChat's AFK flag unchanged (usually still false), so no OSC
        // message ever arrives to move audio back into the headset. Forget the old value and let
        // SeedAfkIfUnknownAsync read the current one.
#if INCLUDE_OSC
        _steamVr.FullyRunningChanged += running => { _steamVrFullyRunning = running; _afkKnown = false; };
#endif
        _steamVr.FullyRunningChanged += running => _batteryReminder.HandleSteamVrRunningChanged(running);

        _headset.Start();
        ModuleHost.StartAll(_moduleContributions.SelectMany(c => c.Services));
        _trackers.Start();
        _steamVr.Start();
        _vrChat.Start();
        _faceTracking.Start();
        _eyeTracking.Start();
        _vrcFtLifecycle.Start();
        _vrcOscLifecycle.Start();
        _vhSranipalLifecycle.Start();
        _slimeMotion.Start();
        _slimeLifecycle.Start();
        _firmwareNotify.Start();
        _managedApps.Start();
#if INCLUDE_OSC
        _oscListener?.Start();
#endif
        _bluetooth.Start();
        // Settings reads presence through the accessors below rather than holding the monitor,
        // so the UI never has to know whether scanning actually started.
#if INCLUDE_HOME_ASSISTANT
        _homeAssistantClient.Start();
        _homeAssistantManager!.Start();
        // _hmdActivity intentionally NOT started: confirmed live 2026-07-29 (Windows Application
        // Event Log, .NET Runtime event 1026) that its raw OpenVR IVRSystem function-table
        // marshaling crashed the entire process with an unhandled access violation (0xc0000005) in
        // coreclr.dll -- a native AV can't be caught by try/catch and takes down every other
        // monitor with it. AFK detection still works via the shared VrChatOscListener (VRChat's own
        // /avatar/parameters/AFK over OSC, no native interop) -- only the "took the headset off
        // without toggling AFK" half of detection is lost until this interop is fixed or replaced.
        //
        // No de-duplication needed here: AfkHoldGate.Signal returns false unless the state actually
        // changed, which is what the old listener's own _lastAfk check was doing.
        if (_oscListener is not null)
            _oscListener.ParameterReceived += (address, value) =>
            {
                if (address.EndsWith("/" + VrChatOscParameters.Afk, StringComparison.OrdinalIgnoreCase))
                    _homeAssistantManager!.OnOscAfkChanged(value is true);
            };
        _groupAutomation.Start();
        _avatar.Changed += (_, _) => _groupAutomation.OnAvatarChanged();
        if (_config.HomeAssistant.Enabled)
            _ = WaitForHomeAssistantConnectionThenRefreshAsync(notifyOnFailure: false);
#endif

        var statusTimer = new System.Windows.Forms.Timer { Interval = 5000 };
        statusTimer.Tick += (_, _) => { _ = RefreshAvatarIfUnknownAsync(); _ = SeedAfkIfUnknownAsync(); _settingsForm.RefreshStatus(); _ = _settingsForm.RefreshOptimizationsTabAsync(); _settingsForm.RefreshAppsTab(); _settingsForm.RefreshBluetoothPresence(); UpdateTrayTooltip(); };
        statusTimer.Start();

        Log.Info("Tray", "VR Session Monitor started and all background monitors running.");
        _notifyIcon.ShowBalloonTip(3000, "VR Session Monitor", "Started. Waiting for headset...", ToolTipIcon.Info);
    }

    private void OnHeadsetStateChanged(object? sender, HeadsetStateChangedEventArgs e)
    {
        // Remember the headset in use: the tie-breaker when several profiles answer pings at once.
        if (e.IsOnline && !string.IsNullOrEmpty(e.HeadsetId) && _config.LastActiveHeadset != e.HeadsetId)
        {
            _config.LastActiveHeadset = e.HeadsetId;
            try { _config.Save(_configPath); }
            catch (Exception ex) { Log.Warn("Tray", $"Saving LastActiveHeadset failed: {ex.Message}"); }
        }

        UpdateTrayTooltip();
        if (e.IsOnline)
            _notifyIcon.ShowBalloonTip(3000, "VR Session Monitor", "Headset detected — starting session flow.", ToolTipIcon.Info);

        _settingsForm.UpdateHeadsetStatus(e.IsOnline);
    }

    /// <summary>Single owner of the tray tooltip text. Both the headset-state handler and the
    /// periodic refresh route through here — two independent writers would overwrite each other,
    /// making the tooltip flip between whichever fired last.</summary>
    /// <summary>Until the first live "/avatar/change" arrives (e.g. VRChat was already running when
    /// this app started), ask VRChat's OSCQuery which avatar is loaded — at most every 30 s.</summary>
    private async Task RefreshAvatarIfUnknownAsync()
    {
        if (_avatar.CurrentAvatarId is not null || DateTime.UtcNow - _lastAvatarQueryUtc < TimeSpan.FromSeconds(30)) return;
        _lastAvatarQueryUtc = DateTime.UtcNow;
        if (await VrChatOscQueryClient.FetchCurrentAvatarIdAsync().ConfigureAwait(false) is { } id)
            _avatar.OnAvatarChange(id);
    }

    /// <summary>
    /// VRChat only sends AFK over OSC when it changes, so after this app starts mid-session, or a
    /// new SteamVR session starts while VRChat's flag is still false, audio would sit on the
    /// "headset off" device until the user happened to go AFK and back. While a session runs and no
    /// AFK value is known yet, read the current one from VRChat's OSCQuery — at most every 15 s,
    /// and only until VRChat answers or a live value arrives.
    /// </summary>
    private async Task SeedAfkIfUnknownAsync()
    {
#if INCLUDE_OSC
        if (_afkKnown || !_steamVrFullyRunning || _oscListener is null) return;
        if (DateTime.UtcNow - _lastAfkQueryUtc < TimeSpan.FromSeconds(15)) return;
        _lastAfkQueryUtc = DateTime.UtcNow;

        if (await VrChatOscQueryClient.FetchAfkAsync().ConfigureAwait(false) is not bool afk) return;
        if (_afkKnown || !_steamVrFullyRunning) return; // a live value or a session end won the race
        _afkKnown = true;
        Log.Info("Tray", $"Read VRChat's current AFK state from OSCQuery: {afk}.");

        if (_config.Audio.Enabled) _sessionAudio.OnAfkChanged(afk);
#if INCLUDE_HOME_ASSISTANT
        if (_config.HomeAssistant.Enabled) _homeAssistantManager?.OnOscAfkChanged(afk);
#endif
#else
        await Task.CompletedTask;
#endif
    }

    private void UpdateTrayTooltip()
    {
        var name = HeadsetProfiles.Find(_config, _headset.ActiveHeadsetId)?.DisplayName ?? "headset";
        var text = $"VR Session Monitor — {(_headset.IsOnline ? $"{name} online" : "headset offline")}";
        if (_avatar.CurrentAvatarName is { Length: > 0 } avatar) text += $" — {avatar}";

        // Snapshot: this runs on HeadsetMonitor's polling thread, while the UI thread can be
        // adding/removing entries. Enumerating the live List<ManagedApp> here can throw
        // InvalidOperationException on a background thread — process-fatal. Same reason
        // ManagedAppWindowService.CheckOnceAsync enumerates a copy.
        var snapshot = _config.ManagedApps.ToArray();
        var manual = _managedApps.CurrentOrigins
            .Where(kv => kv.Value == AppStartOrigin.Manual)
            .Select(kv => snapshot.FirstOrDefault(a => a.Id == kv.Key)?.DisplayName ?? kv.Key)
            .ToList();
        if (manual.Count > 0) text += $" — manual: {string.Join(", ", manual)}";

        // NotifyIcon.Text silently fails (or throws, depending on Windows version) above 63 chars.
        _notifyIcon.Text = text.Length <= 63 ? text : text[..60] + "...";
    }

    /// <summary>Notify-only, matching UpdateChecker's own contract — never installs anything, just
    /// gives a heads-up (e.g. VRCOSC's own startup update dialog otherwise blocks an unattended
    /// automated launch entirely) so there's a chance to update manually before that happens.</summary>
    private void OnUpdateFindingsAvailable(object? sender, List<UpdateFinding> findings)
    {
        var outdated = findings.Where(f => f.PossiblyOutdated).ToList();
        if (outdated.Count == 0) return;

        var summary = string.Join(", ", outdated.Select(f => $"{f.Component} ({f.LocalVersion} -> {f.LatestKnownVersion})"));
        Log.Info("Tray", $"Possible updates available: {summary}");
        _notifyIcon.ShowBalloonTip(6000, "VR Session Monitor — updates available",
            $"Possibly outdated: {summary}. Check before it blocks an automated launch.", ToolTipIcon.Warning);
    }

    /// <summary>Ping-sweeps the LAN for a Meta/Oculus MAC (see HeadsetDiscovery), queries
    /// SlimeVR's own SolarXR API for its current device list (see SlimeVrDiscovery's doc for the
    /// full protocol story), and reads Baballonia's camera address fields via UI Automation (see
    /// BaballoniaAutomation.TryReadCameraAddress), merging anything found into config. Trackers
    /// are matched by MAC so re-running this doesn't create duplicates — updates the IP if it
    /// changed, adds a new entry for MACs not already configured. The headset IP is only ever
    /// auto-filled when exactly one Meta/Oculus device is found; with more than one, this
    /// doesn't guess which is "the" headset, it just logs every candidate for you to pick
    /// manually. Eye camera IPs are simply overwritten per configured camera, since there's no
    /// MAC to match on for those. None of the three sources are required to be running/present —
    /// each degrades to "found nothing" on its own, already logged by the underlying call, so
    /// this only needs to report the combined tally.</summary>
    internal async Task AutoDetectAsync()
    {
        Log.Info("Tray", "Auto-detect (headset/SlimeVR/Baballonia) requested.");

        var headsetCandidates = await HeadsetDiscovery.DiscoverAsync().ConfigureAwait(false);
        var headsetUpdated = false;
        if (headsetCandidates.Count == 1)
        {
            var found = headsetCandidates[0];
            if (_config.Network.HeadsetIp != found.Ip)
            {
                _config.Network.HeadsetIp = found.Ip;
                HeadsetProfiles.SyncQuestFromNetwork(_config);
                headsetUpdated = true;
                Log.Info("Tray", $"Auto-detected headset at {found.Ip} (MAC {found.Mac}).");
            }
        }
        else if (headsetCandidates.Count > 1)
        {
            Log.Warn("Tray", $"Found {headsetCandidates.Count} Meta/Oculus devices on the network — not guessing which is the headset, pick one manually: " +
                              string.Join(", ", headsetCandidates.Select(c => $"{c.Ip} ({c.Mac})")));
        }

        var discovered = await new SlimeVrDiscovery().DiscoverTrackersAsync().ConfigureAwait(false);

        var trackersAdded = 0;
        var trackersUpdated = 0;
        foreach (var d in discovered)
        {
            if (string.IsNullOrEmpty(d.Mac)) continue;

            var existing = _config.Trackers.FirstOrDefault(t => string.Equals(t.Mac, d.Mac, StringComparison.OrdinalIgnoreCase));
            if (existing is not null)
            {
                if (!string.IsNullOrEmpty(d.Ip) && existing.Ip != d.Ip)
                {
                    existing.Ip = d.Ip;
                    trackersUpdated++;
                }
            }
            else
            {
                _config.Trackers.Add(new TrackerConfig { Name = d.Name, Ip = d.Ip, Mac = d.Mac, HasExtension = false });
                trackersAdded++;
            }
        }

        var camsUpdated = 0;
        foreach (var cam in _config.EyeCameras)
        {
            if (string.IsNullOrEmpty(cam.BaballoniaSectionLabel)) continue;

            var address = _eyeTracking.TryReadCameraAddress(cam.BaballoniaSectionLabel);
            if (!string.IsNullOrEmpty(address) && address != cam.Ip)
            {
                cam.Ip = address;
                camsUpdated++;
            }
        }

        _config.Save(_configPath);

        var headsetNote = headsetUpdated ? "headset IP set, "
            : headsetCandidates.Count > 1 ? $"{headsetCandidates.Count} possible headsets (see log), "
            : "";
        var summary = $"Auto-detect: {headsetNote}{trackersAdded} tracker(s) added, {trackersUpdated} updated, {camsUpdated} camera(s) updated.";
        Log.Info("Tray", summary);
        _notifyIcon.ShowBalloonTip(4000, "VR Session Monitor", summary, ToolTipIcon.Info);
    }

#if INCLUDE_HOME_ASSISTANT
    /// <summary>Completes the "get token -> connect -> pick area" flow without touching
    /// appsettings.json by hand or restarting the app: saves Base URL/Access Token from a small
    /// dialog, restarts the (already-constructed) HomeAssistantClient's connection loop in place
    /// so it picks up the new values immediately, then auto-runs the area/light discovery once
    /// connected — the same "Refresh areas/lights" click, just chained automatically.</summary>
    internal async Task SetUpHomeAssistantConnectionAsync()
    {
        using var dialog = new HomeAssistantSetupDialog(_config.HomeAssistant.BaseUrl, _config.HomeAssistant.AccessToken);
        if (dialog.ShowDialog() != DialogResult.OK) return;

        if (string.IsNullOrWhiteSpace(dialog.BaseUrl) || string.IsNullOrWhiteSpace(dialog.AccessToken))
        {
            Log.Warn("Tray", "Home Assistant setup cancelled — Base URL and Access Token both need a value.");
            _notifyIcon.ShowBalloonTip(4000, "VR Session Monitor", "Base URL and Access Token both need a value.", ToolTipIcon.Warning);
            return;
        }

        _config.HomeAssistant.BaseUrl = dialog.BaseUrl;
        _config.HomeAssistant.AccessToken = dialog.AccessToken;
        _config.HomeAssistant.Enabled = true;
        _config.Save(_configPath);
        Log.Info("Tray", $"Home Assistant connection configured (BaseUrl: {dialog.BaseUrl}).");

        _homeAssistantClient.Stop();
        _homeAssistantClient.Start();
        _notifyIcon.ShowBalloonTip(3000, "VR Session Monitor", "Connecting to Home Assistant...", ToolTipIcon.Info);

        await WaitForHomeAssistantConnectionThenRefreshAsync(notifyOnFailure: true).ConfigureAwait(false);
    }

    /// <summary>Shared by the setup dialog and by startup — added 2026-07-29 after the Area/light
    /// pickers were found still showing empty on a plain restart despite SelectedAreaId being
    /// saved correctly: RefreshHomeAssistantAreasAsync (which actually populates them) was
    /// previously only ever called right after the setup dialog connects, or by manually clicking
    /// "Refresh areas/lights" — never automatically when reconnecting to an already-configured
    /// instance at startup.</summary>
    private async Task WaitForHomeAssistantConnectionThenRefreshAsync(bool notifyOnFailure)
    {
        for (var i = 0; i < 10; i++)
        {
            await Task.Delay(500);
            if (_homeAssistantClient.IsConnected) break;
        }

        if (_homeAssistantClient.IsConnected)
        {
            await RefreshHomeAssistantAreasAsync();
        }
        else
        {
            Log.Warn("Tray", "Home Assistant didn't connect within 5s — check Base URL/Access Token and the log for the actual connection error.");
            if (notifyOnFailure)
                _notifyIcon.ShowBalloonTip(4000, "VR Session Monitor", "Couldn't connect to Home Assistant — check Base URL/Access Token and the log.", ToolTipIcon.Warning);
        }
    }

    internal async Task RefreshHomeAssistantAreasAsync()
    {
        Log.Info("Tray", "Home Assistant area/light refresh requested.");
        List<AreaInfo> areas;
        try
        {
            areas = await _homeAssistantDiscovery.DiscoverAreasAsync();
        }
        catch (Exception ex)
        {
            Log.Warn("Tray", $"Home Assistant area discovery failed: {ex.Message}");
            return;
        }

        _settingsForm.SetHomeAssistantAreas(areas);

        if (!string.IsNullOrEmpty(_config.HomeAssistant.SelectedAreaId))
        {
            Log.Info("Tray", $"Refreshing lights for selected area '{_config.HomeAssistant.SelectedAreaId}'.");
            await RefreshHomeAssistantLightsAsync(_config.HomeAssistant.SelectedAreaId);
        }
        else
        {
            Log.Info("Tray", "No Home Assistant area selected — skipping light refresh.");
        }
    }

    internal async Task RefreshHomeAssistantLightsAsync(string areaId)
    {
        try
        {
            _homeAssistantLightsInSelectedArea = await _homeAssistantDiscovery.DiscoverLightsInAreaAsync(areaId);
        }
        catch (Exception ex)
        {
            Log.Warn("Tray", $"Home Assistant light discovery for area '{areaId}' failed: {ex.Message}");
            return;
        }

        _settingsForm.SetHomeAssistantLights(_homeAssistantLightsInSelectedArea);
        Log.Info("Tray", $"Refreshed light pickers for {_homeAssistantLightsInSelectedArea.Count} light(s).");
    }
#endif

    /// <summary>Manual recovery path added 2026-07-28 after a live incident where face tracking
    /// silently stopped delivering real data while every automated health signal (module process
    /// count, ModuleConnectedToSRanipal) kept reading healthy — the automated stalled-connection
    /// watchdog (FaceTrackingMonitor.HandleStalledConnectionAsync) never fired because it depends
    /// entirely on that same TCP-established check, and restarting VRCFaceTracking.exe alone did
    /// nothing (matching the well-documented 2026-07-16 finding that VRCFaceTracking only attempts
    /// its SRanipal connection once, at its own startup). The legacy ft.cmd script's kill-both-and-
    /// cold-restart was the only thing that actually fixed it that night. This reproduces the
    /// relevant half of that recipe on demand: sr_runtime.exe is explicitly relaunched and confirmed
    /// running BEFORE VRCFaceTracking.exe, rather than killing both and hoping FaceTrackingMonitor's
    /// and VrcFaceTrackingLifecycleManager's two independent ~5s polling loops happen to relaunch
    /// them in a safe order.</summary>
    internal async Task RestartFaceTrackingPipelineAsync()
    {
        Log.Info("Tray", "Face-tracking pipeline restart requested (sr_runtime.exe + VRCFaceTracking.exe).");

        foreach (var name in new[] { "VRCFaceTracking", "sr_runtime" })
        {
            foreach (var proc in Process.GetProcessesByName(name))
            {
                try
                {
                    proc.Kill(entireProcessTree: true);
                    proc.WaitForExit(5000);
                }
                catch (Exception ex)
                {
                    Log.Warn("Tray", $"Killing {name}.exe for pipeline restart threw: {ex.Message}");
                }
                finally
                {
                    proc.Dispose();
                }
            }
        }

        var launcher = new ProcessLauncher();

        // suppressUacPrompt: sr_runtime.exe's manifest requests highestAvailable elevation, which
        // pops a UAC consent prompt on every launch with nothing there to click "Yes" — same fix
        // FaceTrackingMonitor.RelaunchAsync already uses.
        var srResult = await launcher.EnsureRunningAsync(
            "sr_runtime", _config.LaunchTargetFor("sranipal", _config.Paths.SRanipalExe), null,
            _config.Polling.ProcessLaunchTimeoutMs, _config.Polling.ProcessPollIntervalMs,
            suppressUacPrompt: _config.SuppressUacFor("sranipal", builtInDefault: true)).ConfigureAwait(false);
        if (!srResult.Success)
            Log.Warn("Tray", $"sr_runtime.exe restart did not confirm success: {srResult.Error}");

        var vrcftResult = await launcher.EnsureRunningAsync(
            "VRCFaceTracking", _config.LaunchTargetFor("vrcfacetracking", _config.Paths.VrcFaceTrackingExe), null,
            _config.Polling.ProcessLaunchTimeoutMs, _config.Polling.ProcessPollIntervalMs,
            suppressUacPrompt: _config.SuppressUacFor("vrcfacetracking", builtInDefault: false)).ConfigureAwait(false);
        if (!vrcftResult.Success)
            Log.Warn("Tray", $"VRCFaceTracking.exe restart did not confirm success: {vrcftResult.Error}");

        Log.Info("Tray", "Face-tracking pipeline restart complete.");
    }

    internal void OpenLogsFolder()
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = Log.LogDirectory,
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            Log.Warn("Tray", $"Failed to open logs folder: {ex.Message}");
        }
    }

    internal void ExitApp()
    {
        Log.Info("Tray", "Exit requested.");
        _notifyIcon.Visible = false;
        _settingsForm.Dispose();
        _headset.Dispose();
        _trackers.Dispose();
        _steamVr.Dispose();
        // After SteamVR monitoring stops, so no SteamVR event can reach a module service (e.g. start a
        // playspace-mover child) once it has been disposed.
        ModuleHost.DisposeAll(_moduleContributions.SelectMany(c => c.Services));
        _vrChat.Dispose();
        _faceTracking.Dispose();
        _eyeTracking.Dispose();
        _vrcFtLifecycle.Dispose();
        _vrcOscLifecycle.Dispose();
        _vhSranipalLifecycle.Dispose();
        _slimeLifecycle.Dispose();
        _slimeMotion.Dispose();
        _firmwareNotify.Dispose();
        // Before anything else: put back any priority we lowered. Quitting mid-session would
        // otherwise leave a background app throttled with nothing left running to undo it.
        // Best-effort only — a force-kill never reaches this.
        // Thaw first: a process left frozen looks hung and there is nothing else running that
        // could resume it.
        try { _sessionSuspend?.ResumeAll(); } catch { /* never block shutdown */ }
        try { _micKeeper?.Dispose(); } catch { /* never block shutdown */ }
        try { _sessionAudio?.Dispose(); } catch { /* never block shutdown */ }
        try { _batteryReminder?.Dispose(); } catch { /* never block shutdown */ }
        try { _sessionPriority?.RestoreOriginalPriorities(); } catch { /* never block shutdown */ }

        _managedApps?.Dispose();
#if INCLUDE_OSC
        _oscListener?.Dispose();
#endif
        _bluetooth?.Dispose();
        // (accessors for the Bluetooth settings tab are defined near the other UI helpers)
#if INCLUDE_HOME_ASSISTANT
        _homeAssistantManager?.Dispose();
        _hmdActivity?.Dispose();
        _groupAutomation.Dispose();
        _homeAssistantClient.Dispose();
#endif
        Log.Shutdown();
        Application.Exit();
    }
}
