using VrSessionMonitor.Tray;

namespace VrSessionMonitor;

static class Program
{
    // "Global\" makes this visible across sessions (RDP, fast user switching), not just the
    // current one — the standard convention for a single-instance lock. Needed now that a
    // "Start with Windows" toggle exists: without this, a manual launch racing the startup
    // launch (or a second logon) would run two instances fighting over the same downstream
    // processes, the exact double-launch problem ProcessLauncher was built to prevent within a
    // single instance.
    private const string SingleInstanceMutexName = @"Global\VrSessionMonitor-SingleInstance";

    /// <summary>
    ///  The main entry point for the application.
    /// </summary>
    [STAThread]
    static void Main(string[] args)
    {
        // Child-process mode: read tracked-device batteries, print JSON, exit. Runs BEFORE the
        // single-instance check on purpose — it is a short-lived helper, not a second copy of the
        // app, and taking the mutex would make every sample fail while the tray is running.
        //
        // Out-of-process because this interop crashed the whole application with an access
        // violation on 2026-07-29; a native AV cannot be caught, so the only protection is for it
        // to land in a process nothing depends on.
        if (args.Length > 0 && args[0] == "--dump-battery")
        {
            var dllPath = args.Length > 1 ? args[1] : "";
            Environment.Exit(Modules.Battery.BatteryProbe.RunAsChildProcess(dllPath));
            return;
        }

        // MCP-server mode: run the proc-thaw stdio server instead of the tray, so coding agents can
        // resume a process this app's session-suspend froze (e.g. a Unity editor with all threads
        // suspended). Like --dump-battery, this runs BEFORE the single-instance mutex on purpose: it
        // is an independent process that never starts the tray and must coexist with a live tray
        // instance (including the one that did the freezing). stdout is the JSON-RPC stream.
        if (args.Length > 0 && args[0] == "--mcp")
        {
#if INCLUDE_PROC_THAW_MCP
            Modules.Mcp.McpServerHost.RunAsync(args).GetAwaiter().GetResult();
            return;
#else
            Console.Error.WriteLine(
                "This build was compiled with -p:IncludeProcThawMcp=false; the proc-thaw MCP server is not available.");
            Environment.Exit(2);
            return;
#endif
        }

        // Floor-measure child mode: read device poses in raw tracking space, commit the Steam Frame
        // chaperone floor at a measured height, print one JSON result, exit. Out-of-process for the
        // same reason as --dump-battery — the OpenVR commit interop must not take the tray down — and
        // like it, runs BEFORE the single-instance mutex (short-lived helper, not a second tray).
        if (args.Length > 0 && args[0] == "--floor-measure")
        {
            var mode = args.Length > 1 && args[1].Equals("standing", StringComparison.OrdinalIgnoreCase)
                ? Modules.Floor.FloorMeasureMode.Standing
                : Modules.Floor.FloorMeasureMode.Probe;
            var eye = args.Length > 2 && double.TryParse(args[2], System.Globalization.CultureInfo.InvariantCulture, out var e) ? e : 0;
            var dll = args.Length > 3 ? args[3] : "";
            Environment.Exit(Modules.Floor.FrameFloorMeasure.RunAsChildProcess(mode, eye, dll));
            return;
        }

        // Playspace-mover child mode: a resident OpenVR loop that drags the Steam Frame playspace on
        // both-trigger hold. Out-of-process for the same reason as --floor-measure (the OpenVR loop
        // must not take the tray down), and like it, runs BEFORE the single-instance mutex — it is a
        // helper the tray supervises, not a second tray. Args: <openVrApiDllPath> <speed> <intervalMs> <smoothing>.
        if (args.Length > 0 && args[0] == "--playspace-mover")
        {
            var dll = args.Length > 1 ? args[1] : "";
            var speed = args.Length > 2 && double.TryParse(args[2], System.Globalization.CultureInfo.InvariantCulture, out var s) ? s : 3.0;
            var interval = args.Length > 3 && int.TryParse(args[3], System.Globalization.CultureInfo.InvariantCulture, out var iv) ? iv : 40;
            var smoothing = args.Length > 4 && double.TryParse(args[4], System.Globalization.CultureInfo.InvariantCulture, out var sm) ? sm : 0.35;
            var lockParam = args.Length > 5 ? args[5] : "";
            var oscPort = args.Length > 6 && int.TryParse(args[6], System.Globalization.CultureInfo.InvariantCulture, out var op) ? op : 9000;
            var floorY = args.Length > 7 && double.TryParse(args[7], System.Globalization.CultureInfo.InvariantCulture, out var fy) ? fy : -1.65;
            var notify = args.Length <= 8 || args[8] != "0";   // default on; "0" disables
            var ghostOn = args.Length > 9 && args[9] == "1";   // default off; "1" enables
            var ghostParam = args.Length > 10 ? args[10] : "Ghost";
            var ghostRamp = args.Length > 11 && double.TryParse(args[11], System.Globalization.CultureInfo.InvariantCulture, out var gr) ? gr : 0.25;
            Environment.Exit(Modules.Frame.FramePlayspaceMover.RunAsChildProcess(dll, speed, interval, smoothing, lockParam, oscPort, floorY, notify, ghostOn, ghostParam, ghostRamp));
            return;
        }

        using var singleInstanceMutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out var createdNew);
        if (!createdNew)
        {
            MessageBox.Show("VR Session Monitor is already running (check the system tray).",
                "VR Session Monitor", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        // To customize application configuration such as set high DPI settings or default font,
        // see https://aka.ms/applicationconfiguration.
        ApplicationConfiguration.Initialize();
        Application.Run(new TrayApplicationContext());
    }
}
