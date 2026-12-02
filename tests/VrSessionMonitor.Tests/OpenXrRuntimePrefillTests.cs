using VrSessionMonitor.Config;
using VrSessionMonitor.Modules.OpenXr;
using Xunit;

namespace VrSessionMonitor.Tests;

public class OpenXrRuntimePrefillTests
{
    private static MonitorConfig ConfigWithBuiltins()
    {
        var c = new MonitorConfig();
        HeadsetProfiles.SeedDefaults(c, _ => true); // quest2 = VirtualDesktop, frame = SteamLink, both OpenXrRuntime=""
        return c;
    }

    private static HeadsetProfile Profile(MonitorConfig c, string id) => c.Headsets.Single(h => h.Id == id);

    private static IReadOnlyList<OpenXrRuntimeInfo> Avail(params string[] paths) =>
        paths.Select(p => new OpenXrRuntimeInfo(p, p, false)).ToList();

    [Fact]
    public void Prefill_sets_vdxr_for_vd_profile_and_steamvr_for_frame()
    {
        var c = ConfigWithBuiltins();
        OpenXrRuntimePrefill.Apply(c, Avail(@"C:\RT\virtualdesktop-openxr.json", @"C:\RT\steamxr_win64.json"));
        Assert.Equal(@"C:\RT\virtualdesktop-openxr.json", Profile(c, "quest2").OpenXrRuntime);
        Assert.Equal(@"C:\RT\steamxr_win64.json", Profile(c, "frame").OpenXrRuntime);
        Assert.Contains("quest2", c.SeededOpenXrRuntimeIds);
        Assert.Contains("frame", c.SeededOpenXrRuntimeIds);
    }

    [Fact]
    public void Prefill_does_not_refill_a_profile_the_user_cleared()
    {
        var c = ConfigWithBuiltins();
        c.SeededOpenXrRuntimeIds.Add("quest2"); // already offered, user then cleared it -> stays ""
        OpenXrRuntimePrefill.Apply(c, Avail(@"C:\RT\virtualdesktop-openxr.json"));
        Assert.Equal("", Profile(c, "quest2").OpenXrRuntime);
    }

    [Fact]
    public void Prefill_leaves_profile_and_ledger_untouched_when_no_runtime_matches()
    {
        var c = ConfigWithBuiltins();
        OpenXrRuntimePrefill.Apply(c, Avail(@"C:\RT\oculus_openxr_64.json")); // neither VD nor SteamVR
        Assert.Equal("", Profile(c, "quest2").OpenXrRuntime);
        Assert.DoesNotContain("quest2", c.SeededOpenXrRuntimeIds);
    }

    [Fact]
    public void Prefill_does_not_overwrite_a_user_set_value()
    {
        var c = ConfigWithBuiltins();
        Profile(c, "quest2").OpenXrRuntime = @"C:\RT\custom.json";
        OpenXrRuntimePrefill.Apply(c, Avail(@"C:\RT\virtualdesktop-openxr.json"));
        Assert.Equal(@"C:\RT\custom.json", Profile(c, "quest2").OpenXrRuntime);
    }
}
