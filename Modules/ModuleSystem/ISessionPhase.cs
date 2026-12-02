using VrSessionMonitor.Config;

namespace VrSessionMonitor.Modules.ModuleSystem;

/// <summary>Where in the session-start sequence a module's phase runs. More slots arrive as more
/// modules contribute to the flow.</summary>
public enum SessionPhaseSlot
{
    /// <summary>Headset-side link set-up, before SteamVR is started (e.g. the Steam Frame's SSH
    /// headset commands and hotspot keeper).</summary>
    HeadsetLink,
}

/// <summary>
/// One step a module contributes to the orchestrator's session-start pipeline. The orchestrator owns
/// the order and the state machine; a phase only says where it runs, which profiles it applies to,
/// and does its work. A phase that throws is logged and the flow carries on.
/// </summary>
public interface ISessionPhase
{
    string Name { get; }
    SessionPhaseSlot Slot { get; }
    bool AppliesTo(HeadsetProfile profile);
    Task RunAsync(HeadsetProfile profile);
}
