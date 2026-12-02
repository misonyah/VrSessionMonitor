using System.Globalization;

namespace VrSessionMonitor.Modules.Frame;

/// <summary>
/// The <c>--playspace-mover</c> child's positional arguments, as <see cref="ChildProcessMover"/>
/// writes them. <c>args[0]</c> is the mode flag itself. Missing or unparsable values fall back to the
/// defaults below, which must stay in step with what the child has always assumed.
/// </summary>
public sealed record PlayspaceMoverArgs(
    string DllPath, double Speed, int IntervalMs, double Smoothing, string LockParam, int OscPort,
    double FloorY, bool Notify, bool GhostEnabled, string GhostParam, double GhostRampSeconds)
{
    public static PlayspaceMoverArgs Parse(string[] args)
    {
        var inv = CultureInfo.InvariantCulture;
        return new PlayspaceMoverArgs(
            DllPath: args.Length > 1 ? args[1] : "",
            Speed: args.Length > 2 && double.TryParse(args[2], inv, out var s) ? s : 3.0,
            IntervalMs: args.Length > 3 && int.TryParse(args[3], inv, out var iv) ? iv : 40,
            Smoothing: args.Length > 4 && double.TryParse(args[4], inv, out var sm) ? sm : 0.35,
            LockParam: args.Length > 5 ? args[5] : "",
            OscPort: args.Length > 6 && int.TryParse(args[6], inv, out var op) ? op : 9000,
            FloorY: args.Length > 7 && double.TryParse(args[7], inv, out var fy) ? fy : -1.65,
            Notify: args.Length <= 8 || args[8] != "0",          // default on; "0" disables
            GhostEnabled: args.Length > 9 && args[9] == "1",      // default off; "1" enables
            GhostParam: args.Length > 10 ? args[10] : "Ghost",
            GhostRampSeconds: args.Length > 11 && double.TryParse(args[11], inv, out var gr) ? gr : 0.25);
    }
}
