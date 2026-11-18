namespace VrSessionMonitor.Config;

/// <summary>
/// One-time, idempotent migration from the old single-global-VR-device audio config to the
/// per-headset model. Runs after <see cref="HeadsetProfiles.SeedDefaults"/> in
/// <see cref="MonitorConfig.LoadOrCreateDefault"/>, so the concrete <c>quest2</c> profile object
/// exists in <see cref="MonitorConfig.Headsets"/> to write onto. Guarded by "target empty" so it
/// never clobbers a per-headset value the user already set, and never silently drops the legacy
/// value when there is no VirtualDesktop profile to receive it.
/// </summary>
public static class AudioConfigMigration
{
    public static void Apply(MonitorConfig c)
    {
        var audio = c.Audio;

        // Away device: rename AwayDeviceId -> AwayPlaybackDeviceId (only when the new field is empty).
        if (!string.IsNullOrEmpty(audio.AwayDeviceId))
        {
            if (string.IsNullOrEmpty(audio.AwayPlaybackDeviceId))
                audio.AwayPlaybackDeviceId = audio.AwayDeviceId;
            audio.AwayDeviceId = "";
        }

        if (string.IsNullOrEmpty(audio.VrDeviceId)) return;

        // Target the REAL object in c.Headsets (never HeadsetProfiles.Effective's synthetic
        // QuestFromLegacy, which would be discarded): quest2 if present, else the first
        // VirtualDesktop-kind profile. No such profile -> leave the legacy value in place.
        var target = c.Headsets.FirstOrDefault(h => string.Equals(h.Id, HeadsetProfiles.QuestId, System.StringComparison.OrdinalIgnoreCase))
            ?? c.Headsets.FirstOrDefault(h => h.SessionKind == HeadsetSessionKind.VirtualDesktop);
        if (target is null) return;

        if (string.IsNullOrEmpty(target.VrPlaybackDeviceId))
            target.VrPlaybackDeviceId = audio.VrDeviceId;
        audio.VrDeviceId = "";
    }
}
