using System.IO;
using VrSessionMonitor.Config;
using Xunit;

namespace VrSessionMonitor.Tests;

/// <summary>
/// Module config classes stay in core precisely so a save keeps their sections: a build without a
/// module must never drop that module's settings on the next config write.
/// </summary>
public class MonitorConfigModuleSectionsTests
{
    [Fact]
    public void Save_round_trips_the_frame_config_sections()
    {
        var path = Path.Combine(Path.GetTempPath(), $"vrsm-module-sections-{System.Guid.NewGuid():N}.json");
        try
        {
            var config = MonitorConfig.CreateDefault();
            config.FrameFloor.LearnedEyeHeightMeters = 1.62;
            config.FramePlayspaceMover.GhostEnabled = true;
            config.Save(path);

            var loaded = MonitorConfig.LoadOrCreateDefault(path);

            Assert.Equal(1.62, loaded.FrameFloor.LearnedEyeHeightMeters, 3);
            Assert.True(loaded.FramePlayspaceMover.GhostEnabled);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }
}
