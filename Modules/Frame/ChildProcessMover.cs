using System.Diagnostics;
using System.Globalization;
using VrSessionMonitor.Config;
using VrSessionMonitor.Logging;

namespace VrSessionMonitor.Modules.Frame;

/// <summary>
/// Starts and stops the <c>--playspace-mover</c> child (the resident OpenVR drag loop). Holds the
/// <see cref="Process"/> handle and kills by THAT handle, never by image name — this process shares
/// its own executable name with the tray and the other helper children. stderr is drained to the log
/// so the child's diagnostics are visible without a console window.
/// </summary>
public sealed class ChildProcessMover : IMoverProcess
{
    private readonly MonitorConfig _config;
    private readonly object _lock = new();
    private Process? _proc;

    public ChildProcessMover(MonitorConfig config) => _config = config;

    public bool IsRunning
    {
        get { lock (_lock) { return _proc is { HasExited: false }; } }
    }

    public void Start()
    {
        lock (_lock)
        {
            if (_proc is { HasExited: false }) return;

            var exe = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exe)) { Log.Debug("FrameMover", "Couldn't locate VrSessionMonitor.exe."); return; }

            var speed = _config.FramePlayspaceMover.DragSpeed.ToString(CultureInfo.InvariantCulture);
            var interval = _config.FramePlayspaceMover.PollIntervalMs.ToString(CultureInfo.InvariantCulture);
            var smoothing = _config.FramePlayspaceMover.DragSmoothing.ToString(CultureInfo.InvariantCulture);
            // Dedupe (the config binder can leave duplicates) and fall back to Go/Stationary when empty.
            var names = (_config.FramePlayspaceMover.LockModeParams ?? new())
                .Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()).Distinct().ToList();
            if (names.Count == 0) names.Add("Go/Stationary");
            var lockParam = string.Join(",", names);
            var oscPort = _config.FramePlayspaceMover.OscPort.ToString(CultureInfo.InvariantCulture);
            var floorY = _config.FramePlayspaceMover.ResetFloorY.ToString(CultureInfo.InvariantCulture);
            var notify = _config.FramePlayspaceMover.Notifications ? "1" : "0";
            var ghostOn = _config.FramePlayspaceMover.GhostEnabled ? "1" : "0";
            var ghostParam = string.IsNullOrWhiteSpace(_config.FramePlayspaceMover.GhostParam)
                ? "Ghost" : _config.FramePlayspaceMover.GhostParam.Trim();
            var ghostRamp = _config.FramePlayspaceMover.GhostRampSeconds.ToString(CultureInfo.InvariantCulture);
            var proc = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = exe,
                    Arguments = $"--playspace-mover \"{_config.Paths.OpenVrApiDllPath}\" {speed} {interval} {smoothing} \"{lockParam}\" {oscPort} {floorY} {notify} {ghostOn} \"{ghostParam}\" {ghostRamp}",
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                },
                EnableRaisingEvents = true,
            };
            proc.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) Log.Info("FrameMover", e.Data!); };
            proc.Start();
            proc.BeginErrorReadLine();
            _proc = proc;
        }
    }

    public void Stop()
    {
        lock (_lock)
        {
            var p = _proc;
            _proc = null;
            if (p is null) return;
            try { if (!p.HasExited) p.Kill(entireProcessTree: true); }
            catch (Exception ex) { Log.Debug("FrameMover", $"Kill threw: {ex.Message}"); }
            finally { p.Dispose(); }
        }
    }
}
