using VrSessionMonitor.Modules.Frame;
using Xunit;

namespace VrSessionMonitor.Tests;

/// <summary>
/// VRChat's camera "Flying" mode is steered with the same controller inputs the playspace mover
/// binds at overlay priority, so the mover must stand down while it is on. The state comes from
/// VRChat's OSCQuery (<c>/usercamera/Mode</c> and <c>/usercamera/Flying</c>); anything unknown fails
/// open so a missing VRChat never disables the mover.
/// </summary>
public class UserCameraGateTests
{
    [Fact]
    public void An_open_camera_in_flying_mode_blocks_the_mover() =>
        Assert.True(UserCameraGate.BlocksMover(mode: 2, flying: true));

    [Fact]
    public void An_open_camera_without_flying_leaves_the_mover_alone() =>
        Assert.False(UserCameraGate.BlocksMover(mode: 1, flying: false));

    [Fact]
    public void Flying_left_on_with_the_camera_closed_leaves_the_mover_alone() =>
        Assert.False(UserCameraGate.BlocksMover(mode: 0, flying: true));

    [Theory]
    [InlineData(null, true)]
    [InlineData(2, null)]
    [InlineData(null, null)]
    public void Unknown_camera_state_leaves_the_mover_alone(int? mode, bool? flying) =>
        Assert.False(UserCameraGate.BlocksMover(mode, flying));

    [Fact]
    public void Reads_an_int_node() =>
        Assert.Equal(2, OscQueryNode.ParseInt("""{"FULL_PATH":"/usercamera/Mode","TYPE":"i","ACCESS":3,"VALUE":[2]}"""));

    [Theory]
    [InlineData("""{"FULL_PATH":"/usercamera/Flying","TYPE":"T","VALUE":[true]}""", true)]
    [InlineData("""{"FULL_PATH":"/usercamera/Flying","TYPE":"T","VALUE":[false]}""", false)]
    [InlineData("""{"VALUE":[1]}""", true)]
    public void Reads_a_bool_node(string json, bool expected) =>
        Assert.Equal(expected, OscQueryNode.ParseBool(json));

    [Theory]
    [InlineData("""{"FULL_PATH":"/usercamera/Mode","TYPE":"i"}""")]
    [InlineData("""{"VALUE":[]}""")]
    [InlineData("not json")]
    public void A_node_without_a_value_reads_as_unknown(string json)
    {
        Assert.Null(OscQueryNode.ParseInt(json));
        Assert.Null(OscQueryNode.ParseBool(json));
    }
}
