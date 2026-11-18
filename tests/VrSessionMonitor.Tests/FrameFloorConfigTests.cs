using VrSessionMonitor.Config;
using Xunit;

namespace VrSessionMonitor.Tests;

public class FrameFloorConfigTests
{
    [Fact]
    public void FrameFloorConfig_defaults()
    {
        var c = new FrameFloorConfig();
        Assert.Equal("VRSM/FloorProbe", c.ProbeParam);
        Assert.Equal("VRSM/FloorStanding", c.StandingParam);
        Assert.Equal(0, c.LearnedEyeHeightMeters);
        Assert.True(c.ChatboxFeedback);
    }

    [Fact]
    public void MonitorConfig_has_FrameFloor_section()
        => Assert.NotNull(new MonitorConfig().FrameFloor);
}
