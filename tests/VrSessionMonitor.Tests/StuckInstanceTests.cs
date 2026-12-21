using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using VrSessionMonitor.Config;
using VrSessionMonitor.Modules;
using VrSessionMonitor.Tests.Fakes;
using Xunit;

namespace VrSessionMonitor.Tests;

/// <summary>Regression from 2026-12-21: a second OVR Toolkit died on "Another instance is already
/// running" and left Unity's "Fatal error" dialog open. The dead process still matched by name, so
/// every later session took it for a running OVR Toolkit and skipped the launch.</summary>
public class StuckInstanceTests
{
    private static StuckInstance.Window Dialog(string title) => new("#32770", title);

    [Fact]
    public void A_process_whose_only_window_is_a_fatal_error_dialog_is_stuck() =>
        Assert.True(StuckInstance.IsStuckOnFatalError(new[] { Dialog("Fatal error") }));

    [Fact]
    public void A_fatal_error_dialog_beside_a_real_window_is_not_stuck() =>
        Assert.False(StuckInstance.IsStuckOnFatalError(new[] { Dialog("Fatal error"), new StuckInstance.Window("UnityWndClass", "OVR Toolkit") }));

    [Fact]
    public void A_process_with_no_window_yet_is_not_stuck() =>
        Assert.False(StuckInstance.IsStuckOnFatalError(new List<StuckInstance.Window>()));

    [Fact]
    public void Some_other_dialog_is_not_stuck() =>
        Assert.False(StuckInstance.IsStuckOnFatalError(new[] { Dialog("Settings") }));

    [Fact]
    public void A_window_titled_fatal_error_that_is_not_a_dialog_is_not_stuck() =>
        Assert.False(StuckInstance.IsStuckOnFatalError(new[] { new StuckInstance.Window("Chrome_WidgetWin_1", "Fatal error") }));

    [Fact]
    public async Task SteamVR_start_replaces_an_instance_stuck_on_a_fatal_error_dialog()
    {
        var config = new MonitorConfig();
        config.ManagedApps.Clear();
        config.ManagedApps.Add(new ManagedApp
        {
            Id = "ovrtoolkit", DisplayName = "OVR Toolkit", Enabled = true, StartWithSteamVr = true,
            LaunchMethod = AppLaunchMethod.SteamAppId, Target = "1068820", ProcessName = "OVR Toolkit",
        });
        var launcher = new FakeProcessLauncher();
        launcher.Running.Add("OVR Toolkit");
        launcher.Stuck.Add("OVR Toolkit");
        var sent = new List<string>();
        var steam = new SteamUriLauncher(() => true, sent.Add, _ => true, _ => Task.CompletedTask);

        await SteamVrStartLauncher.LaunchDueAppsAsync(config, launcher, steam);

        Assert.Equal(new[] { "OVR Toolkit" }, launcher.ClosedStuck);
        Assert.Equal(new[] { "steam://rungameid/1068820" }, sent);
    }
}
