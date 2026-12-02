using System.Globalization;

namespace VrSessionMonitor.Modules.Floor;

/// <summary>The <c>--floor-measure</c> child's positional arguments, as
/// <see cref="ChildProcessFloorMeasureRunner"/> writes them (<c>args[0]</c> is the mode flag).</summary>
public sealed record FloorMeasureArgs(FloorMeasureMode Mode, double EyeHeight, string DllPath)
{
    public static FloorMeasureArgs Parse(string[] args) => new(
        Mode: args.Length > 1 && args[1].Equals("standing", StringComparison.OrdinalIgnoreCase)
            ? FloorMeasureMode.Standing
            : FloorMeasureMode.Probe,
        EyeHeight: args.Length > 2 && double.TryParse(args[2], CultureInfo.InvariantCulture, out var e) ? e : 0,
        DllPath: args.Length > 3 ? args[3] : "");
}
