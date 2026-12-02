using VrSessionMonitor.Modules.Floor;
using Xunit;

namespace VrSessionMonitor.Tests;

/// <summary>The <c>--floor-measure</c> child's positional arguments, as ChildProcessFloorMeasureRunner
/// writes them (args[0] is the mode flag itself).</summary>
public class FloorMeasureArgsTests
{
    [Fact]
    public void Parse_defaults_to_probe_mode()
    {
        Assert.Equal(new FloorMeasureArgs(FloorMeasureMode.Probe, 0, ""), FloorMeasureArgs.Parse(new[] { "--floor-measure" }));
    }

    [Fact]
    public void Parse_reads_standing_mode_and_eye_height()
    {
        Assert.Equal(new FloorMeasureArgs(FloorMeasureMode.Standing, 1.62, "dll"),
            FloorMeasureArgs.Parse(new[] { "--floor-measure", "standing", "1.62", "dll" }));
    }
}
