using VrSessionMonitor.Config;
using VrSessionMonitor.Modules.Floor;
using VrSessionMonitor.Modules.ModuleSystem;
using VrSessionMonitor.Tray;

namespace VrSessionMonitor.Modules.Frame;

/// <summary>
/// The Steam Frame module: everything that only makes sense on a Steam Frame on Steam Link. It
/// provides the SteamLink session kind (the headset commands and hotspot keeper phases), the link
/// monitor and its Status-tab row, the opt-in playspace mover and floor fix, and the two
/// crash-isolated OpenVR child modes. Compiled out entirely with <c>-p:IncludeFrame=false</c>.
/// </summary>
public sealed class FrameModule : IVrsmModule
{
    public string Id => HeadsetProfiles.FrameId;
    public string DisplayName => "Steam Frame";
    public IReadOnlyCollection<HeadsetSessionKind> SessionKinds { get; } = new[] { HeadsetSessionKind.SteamLink };

    public IReadOnlyDictionary<string, Func<string[], int>> ChildModes { get; } = new Dictionary<string, Func<string[], int>>
    {
        ["--playspace-mover"] = args =>
        {
            var a = PlayspaceMoverArgs.Parse(args);
            return FramePlayspaceMover.RunAsChildProcess(a.DllPath, a.Speed, a.IntervalMs, a.Smoothing, a.LockParam,
                a.OscPort, a.FloorY, a.Notify, a.GhostEnabled, a.GhostParam, a.GhostRampSeconds);
        },
        ["--floor-measure"] = args =>
        {
            var a = FloorMeasureArgs.Parse(args);
            return FrameFloorMeasure.RunAsChildProcess(a.Mode, a.EyeHeight, a.DllPath);
        },
    };

    /// <summary>The two floor buttons, only when some profile enables the floor fix. The listener fixes
    /// its parameter set at construction, so enabling the part takes effect on restart.</summary>
    public IReadOnlyList<string> OscParameters(MonitorConfig config) =>
        WantsPart(config, HeadsetPartNames.FrameFloor)
            ? new[] { config.FrameFloor.ProbeParam, config.FrameFloor.StandingParam }
            : Array.Empty<string>();

    public ModuleContributions Attach(ModuleContext context)
    {
        var contributions = new ModuleContributions();

        var link = new FrameLinkMonitor(context.Config, context.Headset, new SshRunner(), new HotspotKeeperClient(),
            context.Notify, steamVrRunning: context.SteamVrServerRunning);
        contributions.Services.Add(link);
        contributions.StatusRows.Add(new ModuleStatusRow("Frame link", () => new ModuleStatus(
            link.StatusText.Length > 0 ? link.StatusText : "—",
            link.StatusText.Length == 0 ? StatusLevel.Unknown : link.Healthy ? StatusLevel.Good : StatusLevel.Warning)));

        // Interactive playspace mover (opt-in part): a crash-isolated child the supervisor starts while
        // SteamVR is up and the active profile wants it, stopping it when the session ends.
        if (WantsPart(context.Config, HeadsetPartNames.FramePlayspaceMover))
        {
            // Falls back to the headset that is answering pings: on a mid-session tray start the
            // session profile is not known yet when SteamVR is first seen running.
            var mover = new FramePlayspaceMoverSupervisor(
                () => context.ActiveSessionProfile() ?? HeadsetProfiles.Find(context.Config, context.Headset.ActiveHeadsetId),
                new ChildProcessMover(context.Config));
            context.OnSteamVrFullyRunningChanged(mover.OnSteamVrRunningChanged);
            context.Headset.StateChanged += (_, _) => mover.Reevaluate();
            contributions.Services.Add(new DisposeOnlyService(mover));
        }

        // Measured floor fix (opt-in part): two avatar OSC buttons trigger a crash-isolated
        // --floor-measure child; feedback goes to the chatbox when OSC is compiled in.
        if (WantsPart(context.Config, HeadsetPartNames.FrameFloor))
        {
            var floor = new FrameFloorService(context.Config, context.ActiveSessionProfile,
                new ChildProcessFloorMeasureRunner(context.Config), context.Chatbox ?? NullChatbox.Instance, context.SaveConfig);
            contributions.OscHandlers.Add(floor.OnParameter);
        }

        contributions.SessionPhases.AddRange(FrameSessionPhases.Create(new SshRunner(), new HotspotKeeperClient()));
        contributions.SettingsTabs.Add(new ModuleSettingsTab("Steam Frame", host => FrameSettingsTab.Build(context.Config, host)));
        return contributions;
    }

    private static bool WantsPart(MonitorConfig config, string part) =>
        HeadsetProfiles.Effective(config).Any(h => h.Part(part));

    /// <summary>A service that has nothing to start (it reacts to SteamVR events) but must be disposed.</summary>
    private sealed class DisposeOnlyService(IDisposable inner) : IModuleService
    {
        public void Start() { }
        public void Dispose() => inner.Dispose();
    }
}
