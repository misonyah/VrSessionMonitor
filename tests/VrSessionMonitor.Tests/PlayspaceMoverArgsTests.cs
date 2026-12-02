using VrSessionMonitor.Modules.Frame;
using Xunit;

namespace VrSessionMonitor.Tests;

/// <summary>
/// The <c>--playspace-mover</c> child's arguments are positional and written by ChildProcessMover; a
/// shifted position or a changed default silently changes the mover's speed, OSC port or floor. These
/// pin today's layout (args[0] is the mode itself).
/// </summary>
public class PlayspaceMoverArgsTests
{
    [Fact]
    public void Parse_uses_todays_defaults_for_missing_args()
    {
        var a = PlayspaceMoverArgs.Parse(new[] { "--playspace-mover" });
        Assert.Equal(new PlayspaceMoverArgs("", 3.0, 40, 0.35, "", 9000, -1.65, true, false, "Ghost", 0.25), a);
    }

    [Fact]
    public void Parse_reads_every_position_with_invariant_culture()
    {
        var a = PlayspaceMoverArgs.Parse(new[]
        {
            "--playspace-mover", "C:/x/openvr_api.dll", "2.5", "8", "0.2", "Go/Stationary,A", "9001", "-1.5", "0", "1", "Fade", "0.5",
        });
        Assert.Equal(new PlayspaceMoverArgs("C:/x/openvr_api.dll", 2.5, 8, 0.2, "Go/Stationary,A", 9001, -1.5, false, true, "Fade", 0.5), a);
    }
}
