using VrSessionMonitor.Modules;

namespace VrSessionMonitor.Config;

/// <summary>
/// Seeds the managed-app list from the per-app settings that existed before this model
/// (Auto-start VRChat, the overlay picker, the various lifecycle Enabled flags, VRChat background
/// mode). Runs once, when ManagedApps is empty — see MonitorConfig.LoadOrCreateDefault.
///
/// The point is to preserve which apps auto-start, not to leave every observable behaviour
/// unchanged — some apps (e.g. SlimeVR, which gains BringToFront here) pick up new default window
/// rules that didn't exist before this model. What must not regress is that whatever auto-started
/// before still auto-starts, and VRChat's background mode carries over as "start minimized"
/// instead of being silently dropped.
/// </summary>
public static class ManagedAppDefaults
{
    public const string OvrAdvancedSettingsSteamAppId = "1009850";
    public const string OvrSpaceDraggerSteamAppId = "4539570";

    /// <summary>
    /// Adds apps introduced by a newer build to a config that already has a managed-app list,
    /// which plain seeding skips because it only runs when the list is empty.
    ///
    /// Records every id it has ever offered in SeededAppIds, so an app the user deliberately
    /// deleted stays deleted instead of reappearing on the next launch. Without that ledger this
    /// would be indistinguishable from "restore anything missing", and a removed entry would come
    /// back every single start.
    /// </summary>
    public static void AddNewlyIntroducedApps(MonitorConfig config, Func<string, bool>? steamAppInstalled = null)
    {
        var known = new HashSet<string>(config.SeededAppIds, StringComparer.OrdinalIgnoreCase);
        var present = new HashSet<string>(config.ManagedApps.Select(a => a.Id), StringComparer.OrdinalIgnoreCase);

        // A config written before the ledger existed has every app it currently holds treated as
        // already-offered, so this pass only ever introduces genuinely new ones.
        foreach (var id in present) known.Add(id);

        var nextOrder = config.ManagedApps.Count == 0 ? 0 : config.ManagedApps.Max(a => a.Order) + 1;

        foreach (var candidate in SeedFrom(config, steamAppInstalled))
        {
            if (known.Contains(candidate.Id)) continue;

            candidate.Order = nextOrder++;
            config.ManagedApps.Add(candidate);
            known.Add(candidate.Id);
        }

        config.SeededAppIds = known.ToList();
        ApplyDefaultSteamVrAppKeys(config.ManagedApps);
        ApplyStartWithSteamVrDefaults(config);
    }

    /// <summary>First-run seeding: the default app list, with the one-time defaults recorded as
    /// applied, so a later untick sticks. SeedFrom itself stays side-effect-free (AddNewlyIntroducedApps
    /// also calls it, only to discover new candidates).</summary>
    public static List<ManagedApp> SeedInitial(MonitorConfig config, Func<string, bool>? steamAppInstalled = null)
    {
        var apps = SeedFrom(config, steamAppInstalled);
        foreach (var id in StartWithSteamVrByDefault)
            if (!config.StartWithSteamVrDefaultsApplied.Contains(id, StringComparer.OrdinalIgnoreCase))
                config.StartWithSteamVrDefaultsApplied.Add(id);
        return apps;
    }

    /// <summary>Apps that need SteamVR up and used to be started by SteamVR's own startup list. They
    /// start with SteamVR by default, so they come up however SteamVR was started.</summary>
    private static readonly string[] StartWithSteamVrByDefault = { "slimevr", "ovrtoolkit", "xsoverlay", "ovradvancedsettings", "ovrspacedragger" };

    /// <summary>Turns the default on once per app for configs written before the option existed;
    /// recorded in StartWithSteamVrDefaultsApplied so a later untick sticks.</summary>
    private static void ApplyStartWithSteamVrDefaults(MonitorConfig config)
    {
        foreach (var id in StartWithSteamVrByDefault)
        {
            if (config.StartWithSteamVrDefaultsApplied.Contains(id, StringComparer.OrdinalIgnoreCase)) continue;
            if (config.GetApp(id) is { } app) app.StartWithSteamVr = true;
            config.StartWithSteamVrDefaultsApplied.Add(id);
        }
    }

    /// <summary>SteamVR app keys known to start the same app as a managed entry. Keys are the
    /// vrappconfig file names under &lt;Steam&gt;\config\vrappconfig. Baballonia has two: the Steam
    /// store copy registers as steam.overlay.4091970, the standalone install as its manifest key.
    /// The VIVE eye-calibration dashboard is listed under SRanipal because it pulls sr_runtime (and
    /// its UAC prompt) into every SteamVR start.</summary>
    private static readonly Dictionary<string, string[]> DefaultSteamVrAppKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ovrtoolkit"] = new[] { "steam.overlay.1068820" },
        ["xsoverlay"] = new[] { "steam.overlay.1173510" },
        ["vrcosc"] = new[] { "volcanicarts.vrcosc" },
        ["vrcfacetracking"] = new[] { "benaclejames.vrcft" },
        ["baballonia"] = new[] { "projectbabble.baballonia", "steam.overlay.4091970" },
        ["slimevr"] = new[] { "steam.overlay.3245490", "slimevr.steamvr.feeder" },
        ["sranipal"] = new[] { "vive.pro.eye.calibration.dashboard" },
        ["ovradvancedsettings"] = new[] { "steam.overlay.1009850" },
        ["ovrspacedragger"] = new[] { "steam.overlay.4539570" },
    };

    /// <summary>Fills SteamVrAppKeys for known apps that have none yet (new seeds, and configs written
    /// before the field existed). Never overwrites a list the user edited.</summary>
    private static void ApplyDefaultSteamVrAppKeys(IEnumerable<ManagedApp> apps)
    {
        foreach (var app in apps)
            if (app.SteamVrAppKeys.Count == 0 && DefaultSteamVrAppKeys.TryGetValue(app.Id, out var keys))
                app.SteamVrAppKeys = keys.ToList();
    }

    /// <param name="steamAppInstalled">Whether a Steam app id is installed here (default: read the
    /// Steam libraries). Optional apps are added for everyone but only enabled where installed, so a
    /// fresh install on someone else's PC stays inert.</param>
    public static List<ManagedApp> SeedFrom(MonitorConfig config, Func<string, bool>? steamAppInstalled = null)
    {
        steamAppInstalled ??= SteamLibrary.IsInstalledHere;
        var order = 0;
        var apps = new List<ManagedApp>
        {
            new()
            {
                Id = "vrchat",
                DisplayName = "VRChat",
                Enabled = config.SessionFlow.AutoLaunchVrChat,
                Order = order++,
                LaunchMethod = AppLaunchMethod.SteamAppId,
                Target = config.Paths.VrChatSteamAppId,
                ProcessName = "VRChat",
                // Background mode was the only pre-existing window setting; carry it across so the
                // behaviour doesn't silently change on upgrade. TargetMonitor is deliberately NOT
                // seeded from VrChatBackgroundMonitor: the old background-mode code never relocated
                // the window (VrChatBackgroundMonitor was unused for that purpose), and MoveToMonitor
                // preserves the window's current size rather than resizing it — seeding a monitor
                // here would just move VRChat's deliberately-small background window to a monitor it
                // never used to move to, which is a real behaviour change, not upgrade-safe carryover.
                WindowState = config.SessionFlow.VrChatBackgroundMode ? AppWindowState.Minimized : AppWindowState.Unchanged,
                TargetMonitor = null,
            },
            new()
            {
                Id = "slimevr",
                DisplayName = "SlimeVR",
                Enabled = config.SlimeVrLifecycle.Enabled,
                Order = order++,
                Target = config.Paths.SlimeVrExe,
                ProcessName = "slimevr",
                // Needs manual checking/calibration, so it should be visible rather than buried.
                BringToFront = true,
            },
            new()
            {
                Id = "vrcosc",
                DisplayName = "VRCOSC",
                Enabled = config.VrcOscLifecycle.Enabled,
                Order = order++,
                Target = config.Paths.VrcOscExe,
                ProcessName = "VRCOSC",
            },
            new()
            {
                Id = "vrcfacetracking",
                DisplayName = "VRCFaceTracking",
                Enabled = config.VrcFaceTrackingLifecycle.Enabled,
                Order = order++,
                Target = config.Paths.VrcFaceTrackingExe,
                ProcessName = "VRCFaceTracking",
            },
            new()
            {
                Id = "baballonia",
                DisplayName = "Baballonia",
                Enabled = config.BaballoniaLifecycle.Enabled,
                Order = order++,
                Target = config.Paths.BaballoniaExe,
                ProcessName = "Baballonia.Desktop",
            },
            new()
            {
                Id = "sranipal",
                DisplayName = "SRanipal (sr_runtime)",
                Enabled = config.VirtualHereSRanipalLifecycle.Enabled,
                Order = order++,
                Target = config.Paths.SRanipalExe,
                ProcessName = "sr_runtime",
                // Carries across the hardcoded suppressUacPrompt:true that its three launch sites
                // used before this became a setting. sr_runtime's manifest asks for
                // "highestAvailable", so it prompts on an admin-capable account but runs fine
                // unelevated — fatal for an unattended relaunch, since nothing is there to click.
                SuppressUacPrompt = true,
            },
            new()
            {
                Id = "virtualhere",
                DisplayName = "VirtualHere Client",
                Enabled = config.VirtualHereSRanipalLifecycle.Enabled,
                Order = order++,
                Target = config.Paths.VirtualHereClientExe,
                ProcessName = "vhui64",
            },
            new()
            {
                Id = "ovrtoolkit",
                DisplayName = "OVR Toolkit",
                Enabled = config.SessionFlow.VrOverlay == VrOverlayChoice.OvrToolkit,
                Order = order++,
                LaunchMethod = AppLaunchMethod.SteamAppId,
                Target = config.Paths.OvrToolkitSteamAppId,
                ProcessName = "OVR Toolkit",
            },
            // Haptics pair. Disabled by default and given no window rules: they are only wanted
            // during sessions where the hardware is actually in use, which is exactly what the
            // Bluetooth trigger is for (BluetoothDeviceConfig.StartAppIds). Paths are the
            // per-user install locations both installers use.
            new()
            {
                Id = "intiface",
                DisplayName = "Intiface Central",
                Enabled = false,
                Order = order++,
                Target = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "IntifaceCentral", "intiface_central.exe"),
                ProcessName = "intiface_central",
            },
            new()
            {
                Id = "oscgoesbrrr",
                DisplayName = "OSCGoesBrrr",
                Enabled = false,
                Order = order++,
                Target = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Programs", "OscGoesBrrr", "OscGoesBrrr.exe"),
                ProcessName = "OscGoesBrrr",
            },
            // Freeze candidates. Disabled, no window rules, no launching — they exist only so
            // SuspendDuringSession is one click away for the applications that actually caused
            // memory exhaustion here on 2026-09-02 (67 VS Code processes, Unity and Chrome between
            // them held over 15 GB while VRChat stuttered from paging), plus Blender, the other
            // editor that tends to sit open alongside them. Nothing happens to any of them unless
            // the user ticks it.
            new()
            {
                Id = "vscode",
                DisplayName = "Visual Studio Code",
                Enabled = false,
                Order = order++,
                ProcessName = "Code",
            },
            new()
            {
                Id = "unity",
                DisplayName = "Unity Editor",
                Enabled = false,
                Order = order++,
                ProcessName = "Unity",
            },
            new()
            {
                Id = "chrome",
                DisplayName = "Chrome",
                Enabled = false,
                Order = order++,
                ProcessName = "chrome",
            },
            new()
            {
                Id = "blender",
                DisplayName = "Blender",
                Enabled = false,
                Order = order++,
                ProcessName = "blender",
            },
            new()
            {
                Id = "xsoverlay",
                DisplayName = "XSOverlay",
                Enabled = config.SessionFlow.VrOverlay == VrOverlayChoice.XSOverlay,
                Order = order++,
                LaunchMethod = AppLaunchMethod.SteamAppId,
                Target = config.Paths.XSOverlaySteamAppId,
                ProcessName = "XSOverlay",
            },
            new()
            {
                // A SteamVR dashboard overlay (playspace, offsets, audio switching). Needs SteamVR up
                // first, so it starts with SteamVR rather than with the headset.
                Id = "ovradvancedsettings",
                DisplayName = "OVR Advanced Settings",
                Enabled = steamAppInstalled(OvrAdvancedSettingsSteamAppId),
                Order = order++,
                LaunchMethod = AppLaunchMethod.SteamAppId,
                Target = OvrAdvancedSettingsSteamAppId,
                ProcessName = "AdvancedSettings",
                StartWithSteamVr = true,
            },
            new()
            {
                // A SteamVR playspace-drag overlay — the PC-side replacement for FrameMover on the
                // Frame (move/rotate the play area, reset the floor from its dashboard panel). A
                // SteamVR dashboard overlay, so it needs SteamVR up first and starts with it.
                Id = "ovrspacedragger",
                DisplayName = "OVR Space Dragger",
                Enabled = steamAppInstalled(OvrSpaceDraggerSteamAppId),
                Order = order++,
                LaunchMethod = AppLaunchMethod.SteamAppId,
                Target = OvrSpaceDraggerSteamAppId,
                ProcessName = "OVR Space Dragger",
                StartWithSteamVr = true,
            },
        };

        ApplyDefaultSteamVrAppKeys(apps);
        foreach (var app in apps)
        {
            if (!StartWithSteamVrByDefault.Contains(app.Id, StringComparer.OrdinalIgnoreCase)) continue;
            app.StartWithSteamVr = true;
        }
        return apps;
    }
}
