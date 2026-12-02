using System.Text.Json.Serialization;
using Microsoft.Extensions.Configuration;
using VrSessionMonitor.Modules.ModuleSystem;

namespace VrSessionMonitor.Config;

/// <summary>How a headset's session is brought up. VirtualDesktop = the original Quest flow
/// (VD Streamer, stream gate, VRChat auto-launch). SteamLink = Steam Frame: SteamVR + tools only.</summary>
public enum HeadsetSessionKind { VirtualDesktop, SteamLink }

/// <summary>A command run on the headset over SSH at session start (SteamLink profiles).</summary>
public sealed class HeadsetCommand
{
    public string Name { get; set; } = "";
    public string Command { get; set; } = "";
    public bool Enabled { get; set; } = true;
}

public static class HeadsetPartNames
{
    public const string Adb = "Adb";
    public const string VirtualHere = "VirtualHere";
    public const string SRanipal = "SRanipal";
    public const string ViveFaceTracker = "ViveFaceTracker";
    public const string HotspotKeeper = "HotspotKeeper";
    public const string LinkStatus = "LinkStatus";
    /// <summary>The headset tracks eyes+face on-device and streams it to VRCFaceTracking over the
    /// network (Steam Frame's Babble runtime), so no PC-side eye/Vive hardware is present but
    /// VRCFaceTracking must still be kept alive to receive it.</summary>
    public const string RemoteFaceTracking = "RemoteFaceTracking";
    /// <summary>Steam Frame measured floor fix: VRSM commits the chaperone floor on an avatar OSC
    /// button (controller-on-floor probe, or stand-and-press), replacing the standalone daemon.
    /// Opt-in, seeded on only for the Frame profile. Takes effect on VRSM restart.</summary>
    public const string FrameFloor = "FrameFloor";
    /// <summary>Steam Frame interactive playspace mover: while this headset is active, a crash-isolated
    /// child lets you hold both triggers (grips, or the back buttons bound to "Playspace Move") and
    /// drag the playspace in 3 axes, committing to hold. Runs at overlay-global input priority so it
    /// works over the dashboard. Opt-in, seeded on only for the Frame profile.</summary>
    public const string FramePlayspaceMover = "FramePlayspaceMover";
    /// <summary>Opt-in: while this headset is active, periodically re-assert its VR recording device's
    /// endpoint mute to off. For endpoints (like the Frame's Steam Streaming Microphone) that come up
    /// muted and spuriously re-mute themselves. Seeded on only for the Frame; it means that one device
    /// won't stay user-muted while active — mute in-app, or turn the part off, instead.</summary>
    public const string KeepHeadsetMicUnmuted = "KeepHeadsetMicUnmuted";

    /// <summary>Parts whose behaviour lives entirely in one optional module, keyed to that module's
    /// id. Kept in core (not on the module) because a build WITHOUT the module still has to know the
    /// part is the module's, to hide its checkbox. Parts consumed elsewhere stay unowned even when
    /// seeded only on one headset (RemoteFaceTracking → VRCFaceTracking, KeepHeadsetMicUnmuted → audio).</summary>
    private static readonly Dictionary<string, string> Owners = new(StringComparer.OrdinalIgnoreCase)
    {
        [HotspotKeeper] = HeadsetProfiles.FrameId,
        [LinkStatus] = HeadsetProfiles.FrameId,
        [FrameFloor] = HeadsetProfiles.FrameId,
        [FramePlayspaceMover] = HeadsetProfiles.FrameId,
    };

    /// <summary>The id of the optional module that owns this part, or null when core (or a module
    /// other than the one that seeds it) reads it.</summary>
    public static string? OwningModule(string part) => Owners.TryGetValue(part, out var owner) ? owner : null;
}

/// <summary>One headset the user owns. The active one decides the session flow and which
/// headset-specific parts run; shared parts (SlimeVR, overlay, VRCOSC, optimizations...) ignore it.</summary>
public sealed class HeadsetProfile
{
    public string Id { get; set; } = "";
    public string DisplayName { get; set; } = "";
    /// <summary>Hosts/IPs pinged to detect this headset, tried in order.</summary>
    public List<string> DetectHosts { get; set; } = new();
    /// <summary>Stored as text so a hand-edited unknown value falls back to VirtualDesktop instead of
    /// the configuration binder silently dropping the whole profile (verified: it does).</summary>
    [ConfigurationKeyName("SessionKind")]
    [JsonPropertyName("SessionKind")]
    public string SessionKindName { get; set; } = nameof(HeadsetSessionKind.VirtualDesktop);

    // The binder also tries to fill get-only properties from a matching key and throws on a bad
    // enum string, dropping the profile — so point this one at a key that never exists.
    [JsonIgnore]
    [ConfigurationKeyName("__derived_SessionKind")]
    public HeadsetSessionKind SessionKind =>
        Enum.TryParse<HeadsetSessionKind>(SessionKindName, ignoreCase: true, out var k) ? k : HeadsetSessionKind.VirtualDesktop;
    /// <summary>ssh host alias (from ~/.ssh/config) for headset-side commands and link status.</summary>
    public string SshHost { get; set; } = "";
    /// <summary>Windows scheduled task that keeps the PC hotspot up (empty = not used).</summary>
    public string HotspotKeeperTask { get; set; } = "";
    /// <summary>Log file whose last line reports the keeper's outcome (empty = not used).</summary>
    public string HotspotKeeperLog { get; set; } = "";
    public Dictionary<string, bool> Parts { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<HeadsetCommand> HeadsetCommands { get; set; } = new();
    /// <summary>Full path to the OpenXR runtime manifest JSON to make the machine's active runtime
    /// when this headset's session starts (e.g. VDXR for a Quest-over-VD profile, SteamVR for a
    /// Frame profile). Empty = leave the active OpenXR runtime alone for this headset.</summary>
    public string OpenXrRuntime { get; set; } = "";
    /// <summary>Endpoint id of this headset's speakers, made the default playback device while in-headset.
    /// Empty = don't switch playback for this headset.</summary>
    public string VrPlaybackDeviceId { get; set; } = "";
    /// <summary>Endpoint id of this headset's microphone, made the default recording device while in-headset.
    /// Empty = don't switch recording for this headset.</summary>
    public string VrRecordingDeviceId { get; set; } = "";

    public bool Part(string name, bool defaultValue = false) =>
        Parts.TryGetValue(name, out var v) ? v : defaultValue;
}

public static class HeadsetProfiles
{
    public const string QuestId = "quest2";
    public const string FrameId = "frame";

    /// <summary>The profiles in effect. An empty list (config written before profiles existed, or
    /// a test that builds MonitorConfig directly) means "just the Quest, from Network.*" — so every
    /// pre-profile code path keeps its exact behaviour.</summary>
    public static IReadOnlyList<HeadsetProfile> Effective(MonitorConfig c) =>
        c.Headsets.Count > 0 ? c.Headsets : new[] { QuestFromLegacy(c) };

    public static HeadsetProfile? Find(MonitorConfig c, string? id) =>
        id is null ? null : Effective(c).FirstOrDefault(h => string.Equals(h.Id, id, StringComparison.OrdinalIgnoreCase));

    public static bool IsDetectable(HeadsetProfile p) => p.DetectHosts.Any(h => !string.IsNullOrWhiteSpace(h));

    /// <summary>Adds the built-in profiles not yet offered to this install (ledger: SeededHeadsetIds),
    /// so a profile the user deleted is not re-added. Same pattern as ManagedAppDefaults.
    ///
    /// A profile whose session kind this build cannot run (its module is compiled out) is skipped
    /// AND not recorded as offered, so a later build that includes the module still seeds it.
    /// <paramref name="kindSupported"/> defaults to the compiled-in module set.</summary>
    public static void SeedDefaults(MonitorConfig c, Func<HeadsetSessionKind, bool>? kindSupported = null)
    {
        kindSupported ??= k => ModuleCatalog.SupportsSessionKind(ModuleCatalog.All, k);
        foreach (var p in new[] { QuestFromLegacy(c), FrameDefault() })
        {
            if (!kindSupported(p.SessionKind)) continue;
            if (c.SeededHeadsetIds.Contains(p.Id, StringComparer.OrdinalIgnoreCase)) continue;
            c.SeededHeadsetIds.Add(p.Id);
            if (!c.Headsets.Any(h => string.Equals(h.Id, p.Id, StringComparison.OrdinalIgnoreCase)))
                c.Headsets.Add(p);
        }
    }

    /// <summary>The Settings tab's "Headset IP" fields, auto-detect and AdbController still use
    /// Network.HeadsetIp/Secondary for the Quest. Call after changing them so detection (which reads
    /// the quest2 profile) follows.</summary>
    public static void SyncQuestFromNetwork(MonitorConfig c)
    {
        var quest = c.Headsets.FirstOrDefault(h => string.Equals(h.Id, QuestId, StringComparison.OrdinalIgnoreCase));
        if (quest is null) return;
        quest.DetectHosts = new[] { c.Network.HeadsetIp, c.Network.HeadsetIpSecondary }
            .Where(h => !string.IsNullOrWhiteSpace(h)).ToList();
    }

    private static HeadsetProfile QuestFromLegacy(MonitorConfig c) => new()
    {
        Id = QuestId,
        DisplayName = string.IsNullOrWhiteSpace(c.Network.HeadsetName) ? "Quest 2" : c.Network.HeadsetName,
        DetectHosts = new[] { c.Network.HeadsetIp, c.Network.HeadsetIpSecondary }
            .Where(h => !string.IsNullOrWhiteSpace(h)).ToList(),
        SessionKindName = nameof(HeadsetSessionKind.VirtualDesktop),
        Parts = new(StringComparer.OrdinalIgnoreCase)
        {
            [HeadsetPartNames.Adb] = true, [HeadsetPartNames.VirtualHere] = true,
            [HeadsetPartNames.SRanipal] = true, [HeadsetPartNames.ViveFaceTracker] = true,
        },
    };

    /// <summary>Built-in Frame session-start command: ensures the on-device Babble runtime has both eye
    /// and mouth tracking enabled, now that a Vive Facial Tracker is wired to the Frame as its mouth
    /// camera. It writes the Babble driver's default.vrsettings (which SteamVR never rewrites, unlike
    /// the user steamvr.vrsettings), so it sticks and takes effect on the next SteamVR start. Idempotent,
    /// and a no-op that still exits 0 when the Babble runtime isn't installed, so it is harmless on any
    /// Frame. Runs over the profile's SshHost like any other HeadsetCommand; a user can edit or remove it.</summary>
    internal const string BabbleBothTrackingCommand =
        """python3 -c 'import json,os,sys; p=os.path.expanduser("~/.local/share/babble-frame-runtime/babble/resources/settings/default.vrsettings"); os.path.exists(p) or sys.exit(print("babble-runtime not installed; skip")); d=json.load(open(p)); b=d.setdefault("driver_babble",{}); b["mouthTracking"]=True; b["eyeTracking"]=True; json.dump(d,open(p,"w"),indent=2); print("eye+mouth enforced")'""";

    private static HeadsetProfile FrameDefault() => new()
    {
        Id = FrameId,
        DisplayName = "Steam Frame",
        DetectHosts = new() { "frame" },
        SessionKindName = nameof(HeadsetSessionKind.SteamLink),
        SshHost = "frame",
        Parts = new(StringComparer.OrdinalIgnoreCase)
        {
            [HeadsetPartNames.HotspotKeeper] = true, [HeadsetPartNames.LinkStatus] = true,
            [HeadsetPartNames.RemoteFaceTracking] = true, [HeadsetPartNames.FrameFloor] = true,
            // Playspace mover is seeded OFF: it continuously commits to the live chaperone while the
            // Frame session is up, so it stays opt-in rather than an unconditional default. Enable it
            // per profile to drag the playspace with the Frame back buttons.
            [HeadsetPartNames.FramePlayspaceMover] = false, [HeadsetPartNames.KeepHeadsetMicUnmuted] = true,
        },
        HeadsetCommands = new() { new HeadsetCommand { Name = "Babble eye+mouth (VFT)", Command = BabbleBothTrackingCommand } },
    };
}
