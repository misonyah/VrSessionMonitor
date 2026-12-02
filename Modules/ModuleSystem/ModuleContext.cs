using VrSessionMonitor.Config;

namespace VrSessionMonitor.Modules.ModuleSystem;

/// <summary>
/// The core services a module may use while attaching. Deliberately small and delegate-based, so a
/// module can be unit-tested without a running SteamVR, tray or OSC listener.
/// </summary>
/// <param name="Config">The live config.</param>
/// <param name="SaveConfig">Persists the config to its file.</param>
/// <param name="Headset">Headset online/offline and the detected profile id.</param>
/// <param name="SteamVrServerRunning">Whether vrserver is up right now.</param>
/// <param name="OnSteamVrFullyRunningChanged">Subscribes a handler to SteamVR becoming fully
/// running (true) or stopping (false).</param>
/// <param name="ActiveSessionProfile">The profile of the running session (the orchestrator's,
/// which survives the headset briefly reporting offline).</param>
/// <param name="Chatbox">VRChat chatbox sender; null in a build without OSC.</param>
/// <param name="Notify">Shows a SteamVR notification; returns whether it was delivered.</param>
public sealed record ModuleContext(
    MonitorConfig Config,
    Action SaveConfig,
    IHeadsetMonitor Headset,
    Func<bool> SteamVrServerRunning,
    Action<Action<bool>> OnSteamVrFullyRunningChanged,
    Func<HeadsetProfile?> ActiveSessionProfile,
    IChatbox? Chatbox,
    Func<string, bool> Notify);
