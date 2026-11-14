using VrSessionMonitor.Config;

namespace VrSessionMonitor.Modules.OpenXr;

/// <summary>
/// Seeds a headset profile's OpenXrRuntime with the obvious installed runtime for its session kind
/// (VirtualDesktop -> VDXR, SteamLink -> SteamVR), the first time the machine actually has that
/// runtime. Pure — no registry access; the caller passes what <see cref="OpenXrRuntimeStore.ListAvailable"/>
/// found. A profile is pre-filled at most once (tracked in MonitorConfig.SeededOpenXrRuntimeIds), so a
/// value the user later clears is not silently re-filled; an already-set value is never overwritten.
/// When no runtime matches, nothing is marked, so a later install still gets its one pre-fill.
/// </summary>
public static class OpenXrRuntimePrefill
{
    public static void Apply(MonitorConfig config, IReadOnlyList<OpenXrRuntimeInfo> available)
    {
        foreach (var profile in HeadsetProfiles.Effective(config))
        {
            if (!string.IsNullOrEmpty(profile.OpenXrRuntime)) continue;
            if (config.SeededOpenXrRuntimeIds.Contains(profile.Id, StringComparer.OrdinalIgnoreCase)) continue;

            var match = MatchFor(profile.SessionKind, available);
            if (match is null) continue;

            profile.OpenXrRuntime = match;
            config.SeededOpenXrRuntimeIds.Add(profile.Id);
        }
    }

    private static string? MatchFor(HeadsetSessionKind kind, IReadOnlyList<OpenXrRuntimeInfo> available) => kind switch
    {
        HeadsetSessionKind.VirtualDesktop => FirstContaining(available, "virtualdesktop"),
        HeadsetSessionKind.SteamLink => FirstContaining(available, "steamxr", "steamvr"),
        _ => null,
    };

    private static string? FirstContaining(IReadOnlyList<OpenXrRuntimeInfo> available, params string[] needles) =>
        available.FirstOrDefault(r =>
            needles.Any(n => r.ManifestPath.Contains(n, StringComparison.OrdinalIgnoreCase)))?.ManifestPath;
}
