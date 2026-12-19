using Valve.VR;
using VrSessionMonitor.Modules.Frame;
using Xunit;

namespace VrSessionMonitor.Tests;

/// <summary>
/// When the Steam Frame connects, its driver mints a chaperone universe with no standing zero pose:
/// SteamVR reports an Error calibration state, the floor sits at eye level and room setup nags. The
/// mover re-commits a clean floor when it sees that, and this policy decides WHEN: only on an Error
/// state, only with a tracked headset, never mid-drag, and with a growing back-off so a commit that
/// SteamVR keeps rejecting is not retried every tick.
/// </summary>
public class FloorAutoHealPolicyTests
{
    private const ChaperoneCalibrationState Ok = ChaperoneCalibrationState.OK;
    private const ChaperoneCalibrationState Uninit = ChaperoneCalibrationState.Error_BaseStationUninitialized;

    [Fact]
    public void Heals_on_an_error_state_with_a_tracked_headset()
    {
        var p = new FloorAutoHealPolicy();
        Assert.True(p.Step(Uninit, hmdValid: true, dragging: false, nowSeconds: 10));
    }

    [Theory]
    [InlineData(ChaperoneCalibrationState.OK)]
    [InlineData(ChaperoneCalibrationState.Warning)]
    [InlineData(ChaperoneCalibrationState.Warning_SeatedBoundsInvalid)]
    public void Leaves_ok_and_warning_states_alone(ChaperoneCalibrationState state)
    {
        var p = new FloorAutoHealPolicy();
        Assert.False(p.Step(state, hmdValid: true, dragging: false, nowSeconds: 10));
    }

    [Fact]
    public void Waits_for_the_headset_to_track()
    {
        // A commit made before the HMD has a valid pose did not take in practice; wait for tracking.
        var p = new FloorAutoHealPolicy();
        Assert.False(p.Step(Uninit, hmdValid: false, dragging: false, nowSeconds: 10));
        Assert.True(p.Step(Uninit, hmdValid: true, dragging: false, nowSeconds: 11));
    }

    [Fact]
    public void Never_heals_while_the_user_is_dragging()
    {
        var p = new FloorAutoHealPolicy();
        Assert.False(p.Step(Uninit, hmdValid: true, dragging: true, nowSeconds: 10));
        Assert.True(p.Step(Uninit, hmdValid: true, dragging: false, nowSeconds: 11));
    }

    [Fact]
    public void Backs_off_while_the_error_persists()
    {
        var p = new FloorAutoHealPolicy(initialBackoffSeconds: 5, maxBackoffSeconds: 30);
        Assert.True(p.Step(Uninit, true, false, 0));
        Assert.False(p.Step(Uninit, true, false, 4.9));
        Assert.True(p.Step(Uninit, true, false, 5));      // retry after 5 s
        Assert.False(p.Step(Uninit, true, false, 14.9));
        Assert.True(p.Step(Uninit, true, false, 15));     // then after 10 s
        Assert.True(p.Step(Uninit, true, false, 35));     // then 20 s
        Assert.False(p.Step(Uninit, true, false, 64.9));
        Assert.True(p.Step(Uninit, true, false, 65));     // capped at 30 s
        Assert.True(p.Step(Uninit, true, false, 95));
    }

    [Fact]
    public void An_ok_state_resets_the_backoff_so_the_next_reconnect_heals_at_once()
    {
        var p = new FloorAutoHealPolicy(initialBackoffSeconds: 5, maxBackoffSeconds: 30);
        Assert.True(p.Step(Uninit, true, false, 0));
        Assert.True(p.Step(Uninit, true, false, 5));
        Assert.False(p.Step(Ok, true, false, 6));
        Assert.True(p.Step(Uninit, true, false, 7));      // Frame reconnected: heal immediately
    }
}
