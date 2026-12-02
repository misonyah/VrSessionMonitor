using VrSessionMonitor.Config;
using VrSessionMonitor.Logging;
using VrSessionMonitor.Modules.ModuleSystem;

namespace VrSessionMonitor.Modules.Frame;

/// <summary>
/// The Steam Frame's headset-link steps for the Steam Link session flow, contributed to the
/// orchestrator's pipeline: first the headset-side SSH commands (so settings they push, e.g. the
/// Babble eye-only enforcement, are on the headset before its SteamVR loads drivers), then the
/// hotspot keeper. Both run before the orchestrator starts SteamVR.
/// </summary>
public static class FrameSessionPhases
{
    public static IReadOnlyList<ISessionPhase> Create(ISshRunner ssh, IHotspotKeeper keeper) =>
        new ISessionPhase[] { new HeadsetCommandsPhase(ssh), new HotspotKeeperPhase(keeper) };

    private sealed class HeadsetCommandsPhase(ISshRunner ssh) : ISessionPhase
    {
        public string Name => "Headset commands";
        public SessionPhaseSlot Slot => SessionPhaseSlot.HeadsetLink;
        public bool AppliesTo(HeadsetProfile profile) => !string.IsNullOrWhiteSpace(profile.SshHost);

        public async Task RunAsync(HeadsetProfile profile)
        {
            foreach (var cmd in profile.HeadsetCommands.Where(c => c.Enabled && !string.IsNullOrWhiteSpace(c.Command)))
            {
                var r = await ssh.RunAsync(profile.SshHost, cmd.Command, TimeSpan.FromSeconds(30)).ConfigureAwait(false);
                if (r.ExitCode == 0) Log.Info("Orchestrator", $"Headset command '{cmd.Name}' OK.");
                else Log.Warn("Orchestrator", $"Headset command '{cmd.Name}' failed (exit {r.ExitCode}{(r.TimedOut ? ", timed out" : "")}): {r.StdErr.Trim()}");
            }
        }
    }

    private sealed class HotspotKeeperPhase(IHotspotKeeper keeper) : ISessionPhase
    {
        public string Name => "Hotspot keeper";
        public SessionPhaseSlot Slot => SessionPhaseSlot.HeadsetLink;
        public bool AppliesTo(HeadsetProfile profile) =>
            profile.Part(HeadsetPartNames.HotspotKeeper) && !string.IsNullOrWhiteSpace(profile.HotspotKeeperTask);

        public async Task RunAsync(HeadsetProfile profile)
        {
            await keeper.TriggerAndWaitAsync(profile.HotspotKeeperTask, TimeSpan.FromSeconds(60)).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(profile.HotspotKeeperLog))
                Log.Info("Orchestrator", $"Hotspot keeper: {keeper.ReadStatus(profile.HotspotKeeperLog)}");
        }
    }
}
