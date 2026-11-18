using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using VrSessionMonitor.Config;

namespace VrSessionMonitor.Modules.Floor;

/// <summary>
/// Runs the <c>--floor-measure</c> child process and parses its one JSON line. The spawn/parse shape
/// is <see cref="Modules.Battery.BatteryReminderService"/>'s: redirect stdout, a bounded wait,
/// kill-on-timeout, and any failure (no exe, no output, bad JSON, crash, non-zero) collapses to a
/// "failed" result so the caller never has to handle an exception.
/// </summary>
public sealed class ChildProcessFloorMeasureRunner : IFloorMeasureRunner
{
    private readonly MonitorConfig _config;

    public ChildProcessFloorMeasureRunner(MonitorConfig config) => _config = config;

    public FloorMeasureResult Measure(FloorMeasureMode mode, double storedEyeHeight)
    {
        try
        {
            var exe = System.Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exe))
                return new FloorMeasureResult("failed", 0, null, "Couldn't locate VrSessionMonitor.exe.");

            var modeArg = mode == FloorMeasureMode.Standing ? "standing" : "probe";
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = exe,
                Arguments = $"--floor-measure {modeArg} {storedEyeHeight.ToString(CultureInfo.InvariantCulture)} \"{_config.Paths.OpenVrApiDllPath}\"",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            });
            if (proc is null)
                return new FloorMeasureResult("failed", 0, null, "Couldn't start the measurement helper.");

            // Start BOTH reads before waiting: ReadToEnd() before WaitForExit deadlocks on a child
            // that hangs after init, and an undrained stderr pipe can block the child from ever
            // closing stdout (the classic redirect deadlock). Read async, drain stderr, bound the
            // wait, and kill on timeout.
            var stdoutTask = proc.StandardOutput.ReadToEndAsync();
            var stderrTask = proc.StandardError.ReadToEndAsync();
            if (!proc.WaitForExit(15_000))
            {
                try { proc.Kill(entireProcessTree: true); } catch { /* already gone */ }
                return new FloorMeasureResult("failed", 0, null, "The measurement timed out.");
            }

            // The process has exited, so both pipes are closed and these complete without blocking.
            var json = stdoutTask.GetAwaiter().GetResult();
            _ = stderrTask.GetAwaiter().GetResult();

            if (string.IsNullOrWhiteSpace(json))
                return new FloorMeasureResult("failed", 0, null, "No result from the measurement helper.");

            return JsonSerializer.Deserialize<FloorMeasureResult>(json)
                ?? new FloorMeasureResult("failed", 0, null, "Unreadable measurement result.");
        }
        catch (System.Exception ex)
        {
            return new FloorMeasureResult("failed", 0, null, ex.Message);
        }
    }
}
