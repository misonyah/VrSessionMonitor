using VrSessionMonitor.Config;
using VrSessionMonitor.Logging;

namespace VrSessionMonitor.Modules.Suspend;

/// <summary>
/// Freezes configured applications for the length of a VR session and thaws them afterwards.
///
/// PRESSURE-TRIGGERED, not session-triggered. A session only arms the watch; nothing is frozen
/// until free RAM actually falls below the configured threshold, so a session with memory to spare
/// never disturbs anything. Freezing on every session start would make an editor unusable to solve
/// a problem that was not occurring.
///
/// The point is memory, not CPU. A suspended process stops touching its pages, so Windows evicts
/// them and hands the physical RAM to the session — and it never faults them back, because it is
/// not running. TrimWorkingSet makes that immediate rather than gradual. Measured on this machine
/// on 2026-09-02: a development environment (67 VS Code processes, Unity, 256 node) had pushed RAM
/// to 95% used with 29.5 GB in the pagefile, and VRChat stuttered from paging. Closing those apps
/// recovered 7.6 GB; freezing them recovers the same memory while leaving every editor and its
/// unsaved state exactly where it was.
///
/// Everything about the resume path is defensive, because a process left frozen looks hung with no
/// visible cause and no way for the user to guess why:
///
/// - only processes we actually suspended are ever resumed, keyed on PID
/// - resume runs on app shutdown too, so quitting mid-session cannot strand one
/// - SuspendSafety refuses the VR chain, system processes and this app itself
///
/// This helps only when RAM is the constraint. It does nothing for a session limited by avatar
/// load on VRChat's main thread, which is a different bottleneck with a different fix.
/// </summary>
public sealed class SessionSuspendService : IDisposable
{
    private readonly MonitorConfig _config;
    private readonly IProcessSuspender _suspender;
    private readonly int _currentProcessId;

    /// <summary>PIDs we suspended, with the app they belong to, so resume touches nothing else.</summary>
    private readonly Dictionary<int, string> _suspended = new();

    /// <summary>Apps the user has thawed by hand this session, which pressure must not re-freeze.
    /// Session-scoped on purpose: cleared when a session starts and when one ends, so a decision
    /// made to get at an editor mid-session never silently persists into the next session.</summary>
    private readonly HashSet<string> _userThawed = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Single processes the user thawed from the Status tab's process table, with the app
    /// each belongs to. Same session scope as _userThawed; keyed on PID so the app's other
    /// processes can still be frozen by pressure.</summary>
    private readonly Dictionary<int, string> _userThawedPids = new();

    /// <summary>Working set of each frozen PID just before it was frozen and trimmed. The process
    /// table shows this for frozen rows: the live figure drops to almost nothing once trimmed, and
    /// what the user needs to know is how much thawing it will cost.</summary>
    private readonly Dictionary<int, long> _heldBytes = new();

    /// <summary>Physical RAM held by the processes we froze, measured just before freezing each.
    /// This is the amount our own freezing pushed out of RAM, which is what makes the pagefile
    /// look alarming afterwards - see FrozenWorkingSetGb.</summary>
    private long _frozenBytes;
    private readonly object _lock = new();

    private System.Threading.Timer? _watchTimer;
    private readonly Func<double> _freeMemoryGb;
    private readonly Func<double> _hardFaultsPerSecond;
    private DateTime? _sessionStartedAt;
    private int _consecutivePressureChecks;

    /// <summary>Set when SteamVR stops, cleared when a session starts. A freeze pass still running
    /// when SteamVR stops must not leave anything frozen: the session-end resume has already run by
    /// then (2026-10-17: 44 processes stayed frozen after SteamVR closed mid-pass).</summary>
    private bool _sessionEnded;

    /// <summary>1 while a pressure-triggered freeze pass runs. A pass can outlast the check
    /// interval, and an overlapping second pass suspended one process twice.</summary>
    private int _freezePassRunning;

    /// <param name="freeMemoryGb">Available physical RAM in GB, or negative when unreadable.</param>
    /// <param name="hardFaultsPerSecond">Pages read from disk per second, or negative when
    /// unavailable. Both are injectable so the pressure logic is testable without consuming real
    /// memory or waiting for real paging.</param>
    public SessionSuspendService(MonitorConfig config, IProcessSuspender suspender,
        int? currentProcessId = null, Func<double>? freeMemoryGb = null,
        Func<double>? hardFaultsPerSecond = null)
    {
        _config = config;
        _suspender = suspender;
        _currentProcessId = currentProcessId ?? SuspendSafety.CurrentProcessId;
        _freeMemoryGb = freeMemoryGb ?? SystemMemory.FreePhysicalGb;
        _hardFaultsPerSecond = hardFaultsPerSecond ?? SystemMemory.HardFaultsPerSecond;
    }

    /// <summary>
    /// At startup, resume any opted-in freeze app found already frozen. A previous instance that was
    /// killed or crashed mid-session (or force-killed for a rebuild) never ran its resume path, so
    /// its frozen processes are stranded — nothing else resumes them and they look hung with no
    /// visible cause. No session is active at startup, so an opted-in app that is suspended can only
    /// be one of these orphans. State is read from the live OS, not a saved file, so a reused PID is
    /// never a hazard: a process is touched only when it is both one of the named freeze apps and
    /// actually suspended now.
    /// </summary>
    public void ResumeOrphanedFreezes()
    {
        foreach (var app in _config.ManagedApps.Where(a => a.SuspendDuringSession && !string.IsNullOrWhiteSpace(a.ProcessName)))
        {
            foreach (var pid in _suspender.GetProcessIds(app.ProcessName))
            {
                if (!SuspendSafety.MaySuspend(app.ProcessName, pid, _currentProcessId)) continue;
                if (!_suspender.IsSuspended(pid)) continue;
                if (_suspender.Resume(pid))
                    Log.Info("Suspend", $"Resumed {app.DisplayName} (PID {pid}), left frozen by a previous run.");
                else
                    Log.Debug("Suspend", $"Could not resume {app.DisplayName} (PID {pid}) found frozen at startup.");
            }
        }
    }

    /// <summary>Test seam: pretend the session started long enough ago that the grace period has
    /// passed, so a test does not have to wait 90 seconds.</summary>
    internal void SkipGracePeriodForTests()
    {
        lock (_lock) _sessionStartedAt = DateTime.UtcNow.AddYears(-1);
    }

    /// <summary>Plain method rather than an event subscription, matching OptimizationsManager and
    /// SessionPriorityService, so it is directly callable from tests.</summary>
    public void HandleSteamVrRunningChanged(bool isRunning)
    {
        if (isRunning) StartWatching();
        else
        {
            lock (_lock) _sessionEnded = true;   // before ResumeAll, so an in-flight pass undoes itself
            StopWatching();
            ResumeAll();
        }
    }

    /// <summary>
    /// Arms the memory watch for the session. Deliberately does NOT freeze anything: the whole
    /// point of being pressure-triggered is that the applications keep working until the machine
    /// actually needs the RAM, so a session with plenty of memory never disturbs them at all.
    /// </summary>
    private void StartWatching()
    {
        if (_config.ManagedApps.All(a => !a.SuspendDuringSession)) return;

        var interval = Math.Max(1, _config.MemoryPressure.CheckIntervalSeconds) * 1000;
        lock (_lock)
        {
            _watchTimer?.Dispose();
            _watchTimer = new System.Threading.Timer(_ => SafeCheckMemoryPressure(), null, interval, interval);
            _sessionStartedAt = DateTime.UtcNow;
            _consecutivePressureChecks = 0;
            _userThawed.Clear();
            _userThawedPids.Clear();
            _sessionEnded = false;
        }

        // A rate computed against a sample from hours ago is meaningless.
        SystemMemory.ResetHardFaultSampling();

        Log.Info("Suspend", $"Watching memory this session. Opted-in apps are frozen only after {_config.MemoryPressure.ConsecutiveChecksRequired} consecutive checks showing under {_config.MemoryPressure.FreeMemoryThresholdGb:0.#} GB available AND over {_config.MemoryPressure.HardFaultsPerSecondThreshold:0} hard faults/sec, ignoring the first {_config.MemoryPressure.GracePeriodSeconds}s while VRChat loads.");
    }

    private void StopWatching()
    {
        lock (_lock)
        {
            _watchTimer?.Dispose();
            _watchTimer = null;
        }
    }

    private void SafeCheckMemoryPressure()
    {
        try { CheckMemoryPressure(); }
        catch (Exception ex) { Log.Debug("Suspend", $"Memory pressure check threw: {ex.Message}"); }
    }

    /// <summary>
    /// Freezes the opted-in applications if free memory has fallen below the threshold.
    ///
    /// Only ever fires once per session. There is no thaw-when-memory-recovers counterpart, and
    /// that is deliberate: memory recovers BECAUSE these processes were frozen, so resuming on
    /// recovery would immediately undo the fix and oscillate. They stay frozen until the session
    /// ends, which is the point at which the user wants them back anyway.
    /// </summary>
    public void CheckMemoryPressure()
    {
        lock (_lock)
        {
            if (_suspended.Count > 0) return; // already acted this session

            // VRChat allocates heavily while loading a world and its avatars. Memory is at its
            // most transient exactly then and recovers on its own, so acting inside this window
            // freezes the user's applications to solve a problem that was about to disappear.
            if (_sessionStartedAt is DateTime started
                && (DateTime.UtcNow - started).TotalSeconds < _config.MemoryPressure.GracePeriodSeconds)
                return;
        }

        var freeGb = _freeMemoryGb();
        if (freeGb < 0) return; // could not read it; do nothing rather than guess

        var faults = _hardFaultsPerSecond();
        var memoryLow = freeGb < _config.MemoryPressure.FreeMemoryThresholdGb;

        // Faults corroborate rather than decide. A negative reading means "unavailable" (including
        // the first sample of a session), and a threshold of 0 disables the requirement entirely —
        // in both cases fall back to the memory reading alone rather than never acting.
        var faultsRequired = _config.MemoryPressure.HardFaultsPerSecondThreshold > 0;
        var faultsHigh = !faultsRequired || faults < 0
            || faults >= _config.MemoryPressure.HardFaultsPerSecondThreshold;

        if (!memoryLow || !faultsHigh)
        {
            lock (_lock) _consecutivePressureChecks = 0; // pressure has to be SUSTAINED
            return;
        }

        int consecutive;
        lock (_lock) consecutive = ++_consecutivePressureChecks;

        if (consecutive < _config.MemoryPressure.ConsecutiveChecksRequired)
        {
            Log.Debug("Suspend", $"Memory pressure {consecutive}/{_config.MemoryPressure.ConsecutiveChecksRequired}: {freeGb:0.#} GB available, {(faults < 0 ? "fault rate unknown" : $"{faults:0} hard faults/sec")}.");
            return;
        }

        if (Interlocked.Exchange(ref _freezePassRunning, 1) == 1) return;   // a pass is already running
        try
        {
            Log.Info("Suspend", $"Sustained memory pressure: {freeGb:0.#} GB available with {(faults < 0 ? "an unknown fault rate" : $"{faults:0} hard faults/sec")}, over {consecutive} consecutive checks — freezing opted-in apps until there is enough free.");
            SuspendUntilEnoughFree();
        }
        finally { Interlocked.Exchange(ref _freezePassRunning, 0); }
    }

    /// <summary>
    /// Freezes opted-in apps one at a time, biggest holder of RAM first, and stops as soon as free
    /// memory is back above the threshold.
    ///
    /// Freezing the whole opted-in list at once takes far more than the situation calls for - one
    /// low reading froze 52 processes on 2026-09-08 - when the point is only to get back over the
    /// line. Biggest first means the fewest applications get disturbed to recover a given amount,
    /// and since TrimWorkingSet releases each one's pages immediately, re-reading free memory after
    /// each app is a real measurement rather than a guess at what was recovered.
    ///
    /// Order is computed once up front rather than re-measured per app: the working sets of
    /// processes we have not touched do not change meaningfully over the second or two this takes,
    /// and re-sorting would mean re-reading every candidate for each app frozen.
    /// </summary>
    public void SuspendUntilEnoughFree()
    {
        var candidates = _config.ManagedApps.Where(a => a.SuspendDuringSession)
            .Where(a => !string.IsNullOrWhiteSpace(a.ProcessName))
            .Where(a => { lock (_lock) return !_userThawed.Contains(a.DisplayName); })
            .Select(a => (App: a, Bytes: _suspender.GetProcessIds(a.ProcessName)
                .Where(pid => { lock (_lock) return !_suspended.ContainsKey(pid) && !_userThawedPids.ContainsKey(pid); })
                .Sum(_suspender.GetWorkingSetBytes)))
            .Where(x => x.Bytes > 0)
            .OrderByDescending(x => x.Bytes)
            .ToList();

        if (candidates.Count == 0)
        {
            // Nothing measurable to free - fall back to the unconditional sweep rather than
            // silently doing nothing, since a process whose working set could not be read is still
            // worth freezing under real pressure.
            SuspendConfiguredApps();
            return;
        }

        var threshold = _config.MemoryPressure.FreeMemoryThresholdGb;
        var frozenApps = 0;

        foreach (var (app, bytes) in candidates)
        {
            lock (_lock) if (_sessionEnded) return;   // SteamVR stopped mid-pass: freeze nothing more
            SuspendConfiguredApps(onlyDisplayName: app.DisplayName);
            frozenApps++;

            var free = _freeMemoryGb();
            if (free < 0) break; // unreadable now; stop rather than freeze everything blind
            if (free >= threshold)
            {
                Log.Info("Suspend", $"{free:0.#} GB free after freezing {frozenApps} app(s) - above the {threshold:0.#} GB threshold, leaving the rest running.");
                return;
            }
        }

        Log.Info("Suspend", $"Froze all {frozenApps} opted-in app(s); free memory is still under the {threshold:0.#} GB threshold.");
    }

    /// <param name="onlyDisplayName">Restricts the sweep to one app, for the status view's
    /// per-app toggle. Null means every opted-in app, the pressure-triggered path.</param>
    public void SuspendConfiguredApps(string? onlyDisplayName = null)
    {
        var apps = _config.ManagedApps.Where(a => a.SuspendDuringSession)
            .Where(a => onlyDisplayName is null
                || string.Equals(a.DisplayName, onlyDisplayName, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (apps.Count == 0) return;

        var frozen = 0;

        foreach (var app in apps)
        {
            if (string.IsNullOrWhiteSpace(app.ProcessName)) continue;

            lock (_lock)
            {
                // Thawed by hand this session - leave it alone, or the toggle in the status view
                // would be undone by the next pressure check.
                if (_userThawed.Contains(app.DisplayName)) continue;
            }

            foreach (var pid in _suspender.GetProcessIds(app.ProcessName))
            {
                var outcome = SuspendPid(app, pid);
                if (outcome == PidOutcome.Frozen) frozen++;
                else if (outcome == PidOutcome.SessionEnded) goto done;
            }
        }

        done:
        if (frozen > 0)
            Log.Info("Suspend", $"Froze {frozen} process(es) for the session and released their memory. All will be resumed when SteamVR stops.");
    }

    private enum PidOutcome { Skipped, Frozen, SessionEnded }

    /// <summary>Freezes one process of an opted-in app: safety check, claim, suspend, trim.
    /// Skips a PID the user thawed by hand this session.</summary>
    private PidOutcome SuspendPid(ManagedApp app, int pid)
    {
        if (SuspendSafety.RefusalReason(app.ProcessName, pid, _currentProcessId) is string refusal)
        {
            Log.Warn("Suspend", $"Refusing to freeze {app.DisplayName} (PID {pid}): {refusal}.");
            return PidOutcome.Skipped;
        }

        // Claim the PID before suspending it: checking "already frozen?" and suspending as
        // two separate steps let an overlapping pass suspend the same process twice.
        lock (_lock)
        {
            if (_sessionEnded) return PidOutcome.SessionEnded;               // SteamVR stopped: freeze nothing more
            if (_suspended.ContainsKey(pid)) return PidOutcome.Skipped;      // already frozen this session
            if (_userThawedPids.ContainsKey(pid)) return PidOutcome.Skipped; // kept running by hand
            _suspended[pid] = app.DisplayName;
        }

        // Read before suspending: once trimmed, the working set no longer reflects what
        // this process was holding, and that figure is what FrozenWorkingSetGb discounts.
        var heldBytes = _suspender.GetWorkingSetBytes(pid);

        if (!_suspender.Suspend(pid))
        {
            lock (_lock) _suspended.Remove(pid);
            Log.Debug("Suspend", $"Could not freeze {app.DisplayName} (PID {pid}) — probably elevated above this app.");
            return PidOutcome.Skipped;
        }

        bool endedMeanwhile;
        lock (_lock)
        {
            endedMeanwhile = _sessionEnded;
            if (endedMeanwhile) _suspended.Remove(pid);
            else
            {
                _frozenBytes += heldBytes;
                _heldBytes[pid] = heldBytes;
            }
        }
        if (endedMeanwhile)
        {
            // The session-end resume ran while this suspend was in flight - undo it here,
            // since nothing else will.
            _suspender.Resume(pid);
            Log.Info("Suspend", $"SteamVR stopped mid-freeze — resumed {app.DisplayName} (PID {pid}) straight away.");
            return PidOutcome.SessionEnded;
        }

        // Only after a successful suspend: trimming a running process just makes it fault
        // its pages straight back in, which costs disk I/O and achieves nothing.
        _suspender.TrimWorkingSet(pid);
        return PidOutcome.Frozen;
    }

    /// <summary>The opted-in app a running PID belongs to, or null when it matches no freeze rule.</summary>
    private ManagedApp? OptedInAppOf(int pid) =>
        _config.ManagedApps.Where(a => a.SuspendDuringSession && !string.IsNullOrWhiteSpace(a.ProcessName))
            .FirstOrDefault(a => _suspender.GetProcessIds(a.ProcessName).Contains(pid));

    /// <summary>
    /// Thaws one process from the Status tab's process table and keeps it running for the rest of
    /// the session, while pressure can still freeze the app's other processes. Works before
    /// anything is frozen too, as a pre-emptive "leave this one alone".
    /// </summary>
    public void ThawProcess(int pid)
    {
        string? app;
        bool wasFrozen;
        lock (_lock)
        {
            wasFrozen = _suspended.Remove(pid, out app);
            if (wasFrozen)
            {
                _heldBytes.Remove(pid);
                if (_suspended.Count == 0) _frozenBytes = 0;
            }
        }
        app ??= OptedInAppOf(pid)?.DisplayName;
        if (app is null) return;   // matches no freeze rule; nothing to remember
        lock (_lock) _userThawedPids[pid] = app;

        if (!wasFrozen)
        {
            Log.Info("Suspend", $"{app} (PID {pid}) will not be frozen this session.");
            return;
        }
        if (!_suspender.IsRunning(pid)) return;
        if (_suspender.Resume(pid))
            Log.Info("Suspend", $"Thawed {app} (PID {pid}) on request; it will not be frozen again this session.");
        else
            Log.Error("Suspend", $"FAILED to thaw {app} (PID {pid}). Still frozen and will look hung - resume with Process Explorer, or end and restart.");
    }

    /// <summary>Freezes one process now from the process table and drops any hand thaw on it.
    /// Refused for a PID that matches no opted-in app, so the table can never freeze something the
    /// config does not allow.</summary>
    public void FreezeProcess(int pid)
    {
        var app = OptedInAppOf(pid);
        if (app is null)
        {
            Log.Warn("Suspend", $"Not freezing PID {pid}: it matches no app set to freeze.");
            return;
        }
        lock (_lock) _userThawedPids.Remove(pid);
        if (SuspendPid(app, pid) == PidOutcome.Frozen)
            Log.Info("Suspend", $"Froze {app.DisplayName} (PID {pid}) on request and released its memory.");
    }

    /// <summary>
    /// One row per running process of every opted-in app that owns a visible window, for the Status
    /// tab's process table: apps ordered by total memory, biggest first, and processes within an app
    /// the same way. Window-less helper processes of an app are left out so the table shows only the
    /// windows the user recognises. Frozen rows report the memory held when frozen (see _heldBytes).
    /// </summary>
    public IReadOnlyList<FreezeProcessRow> GetProcessRows()
    {
        var windowed = _suspender.GetWindowOwningProcessIds();
        var rows = new List<FreezeProcessRow>();
        var listed = new HashSet<int>();
        var apps = _config.ManagedApps.Where(a => a.SuspendDuringSession && !string.IsNullOrWhiteSpace(a.ProcessName)).ToList();
        foreach (var app in apps)
        {
            foreach (var pid in _suspender.GetProcessIds(app.ProcessName))
            {
                if (windowed is not null && !windowed.Contains(pid)) continue; // a window-less helper
                // Two entries can name the same executable (a user's own "Unity" beside the built-in
                // "Unity Editor"). List each process once: under the app that froze it, else the first.
                if (!OwnsRow(app, pid, apps) || !listed.Add(pid)) continue;
                FreezeState state;
                long? held;
                lock (_lock)
                {
                    state = _suspended.ContainsKey(pid) ? FreezeState.Frozen
                        : _userThawedPids.ContainsKey(pid) || _userThawed.Contains(app.DisplayName) ? FreezeState.KeptRunning
                        : FreezeState.Running;
                    held = _heldBytes.TryGetValue(pid, out var b) ? b : null;
                }
                var memory = state == FreezeState.Frozen && held is long h ? h : _suspender.GetWorkingSetBytes(pid);
                rows.Add(new FreezeProcessRow(app.DisplayName, pid, app.ProcessName,
                    _suspender.GetMainWindowTitle(pid), memory, state));
            }
        }

        return rows.GroupBy(r => r.AppName, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Sum(r => r.MemoryBytes))
            .SelectMany(g => g.OrderByDescending(r => r.MemoryBytes).ThenBy(r => r.ProcessId))
            .ToList();
    }

    private bool OwnsRow(ManagedApp app, int pid, IReadOnlyList<ManagedApp> apps)
    {
        lock (_lock)
        {
            if (_suspended.TryGetValue(pid, out var frozenBy)
                && apps.Any(a => string.Equals(a.DisplayName, frozenBy, StringComparison.OrdinalIgnoreCase)))
                return string.Equals(app.DisplayName, frozenBy, StringComparison.OrdinalIgnoreCase);
        }
        return true; // not frozen by a listed app: the first app to reach it wins (see `listed`)
    }

    public void ResumeAll()
    {
        List<KeyValuePair<int, string>> toResume;
        lock (_lock)
        {
            _userThawed.Clear(); // the session is over; next one starts from the config again
            _userThawedPids.Clear();
            _heldBytes.Clear();
            _frozenBytes = 0;
            if (_suspended.Count == 0) return;
            toResume = _suspended.ToList();
            _suspended.Clear();
        }

        var resumed = 0;
        var failed = new List<string>();

        foreach (var (pid, name) in toResume)
        {
            if (!_suspender.IsRunning(pid)) continue; // exited while frozen; nothing to do

            if (_suspender.Resume(pid)) resumed++;
            else failed.Add($"{name} (PID {pid})");
        }

        if (resumed > 0) Log.Info("Suspend", $"Resumed {resumed} process(es) now the session has ended.");

        // Loud, because the symptom of getting this wrong is an application that appears hung and
        // gives the user no way to work out why.
        if (failed.Count > 0)
            Log.Error("Suspend", $"FAILED to resume: {string.Join(", ", failed)}. These are still frozen and will look hung — resume them with Process Explorer, or end and restart them.");
    }

    /// <summary>
    /// Thaws one app by hand and keeps it thawed for the rest of the session.
    ///
    /// The status view's per-app toggle: a frozen editor is exactly the thing you want back for a
    /// minute mid-session, and without the remembered override the next pressure check would
    /// simply freeze it again. "Rest of the session" is the whole scope - StartWatching and
    /// ResumeAll both clear it, so the next session goes back to obeying the config.
    /// </summary>
    public void ThawApp(string displayName)
    {
        List<int> pids;
        lock (_lock)
        {
            _userThawed.Add(displayName);
            pids = _suspended.Where(kv => string.Equals(kv.Value, displayName, StringComparison.OrdinalIgnoreCase))
                .Select(kv => kv.Key).ToList();
            foreach (var pid in pids) { _suspended.Remove(pid); _heldBytes.Remove(pid); }
            // Approximate on purpose: once thawed, this app faults its own pages back in, so the
            // remaining tally should no longer speak for it. Zeroing when the last one is thawed
            // keeps it from drifting upward across a session of toggling.
            if (_suspended.Count == 0) _frozenBytes = 0;
        }

        if (pids.Count == 0)
        {
            Log.Info("Suspend", $"'{displayName}' will not be frozen again this session.");
            return;
        }

        var resumed = 0;
        var failed = new List<string>();
        foreach (var pid in pids)
        {
            if (!_suspender.IsRunning(pid)) continue;
            if (_suspender.Resume(pid)) resumed++;
            else failed.Add($"{displayName} (PID {pid})");
        }

        if (resumed > 0)
            Log.Info("Suspend", $"Thawed {resumed} process(es) of '{displayName}' on request; it will not be frozen again this session.");
        if (failed.Count > 0)
            Log.Error("Suspend", $"FAILED to thaw: {string.Join(", ", failed)}. Still frozen and will look hung - resume with Process Explorer, or end and restart.");
    }

    /// <summary>Re-freezes an app the user thawed, dropping the override so pressure governs it
    /// again. Freezes immediately if it is opted in, matching the toggle's "on means frozen now"
    /// reading rather than "frozen the next time memory gets tight".</summary>
    public void RefreezeApp(string displayName)
    {
        lock (_lock)
        {
            _userThawed.Remove(displayName);
            foreach (var pid in _userThawedPids
                         .Where(kv => string.Equals(kv.Value, displayName, StringComparison.OrdinalIgnoreCase))
                         .Select(kv => kv.Key).ToList())
                _userThawedPids.Remove(pid);
        }
        SuspendConfiguredApps(onlyDisplayName: displayName);
    }

    /// <summary>
    /// Brings what is frozen back in line with the config, for when the opted-in set changes
    /// mid-session.
    ///
    /// Unticking "freeze this app" used to have no effect until the session ended, because the
    /// opted-in list was only ever read at the moment of freezing - the app stayed frozen with no
    /// way to get it back. Anything still frozen that is no longer opted in gets thawed here.
    /// </summary>
    public void ReconcileWithConfig()
    {
        var optedIn = _config.ManagedApps.Where(a => a.SuspendDuringSession)
            .Select(a => a.DisplayName).ToHashSet(StringComparer.OrdinalIgnoreCase);

        List<string> noLongerWanted;
        lock (_lock)
        {
            noLongerWanted = _suspended.Values.Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(name => !optedIn.Contains(name)).ToList();
        }

        foreach (var name in noLongerWanted)
        {
            Log.Info("Suspend", $"'{name}' is no longer set to freeze - thawing it now.");
            ThawApp(name);
            // Not left in _userThawed: the override is for a deliberate mid-session thaw. Re-ticking
            // the box should let pressure freeze it again without needing the toggle as well.
            lock (_lock) _userThawed.Remove(name);
        }
    }

    /// <summary>True if any process of this app is frozen right now.</summary>
    public bool IsFrozen(string displayName)
    {
        lock (_lock)
            return _suspended.Values.Any(n => string.Equals(n, displayName, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>True if the user thawed this app by hand this session, so pressure will leave it
    /// alone until the session ends.</summary>
    public bool IsThawedByUser(string displayName)
    {
        lock (_lock) return _userThawed.Contains(displayName);
    }

    /// <summary>Which apps are frozen right now, for the status view.</summary>
    public IReadOnlyList<string> FrozenAppNames
    {
        get { lock (_lock) return _suspended.Values.Distinct().OrderBy(n => n).ToList(); }
    }

    public int FrozenCount { get { lock (_lock) return _suspended.Count; } }

    /// <summary>
    /// RAM held by the frozen processes at the moment they were frozen, in GB.
    ///
    /// Freezing pushes exactly this much out of physical memory and into the pagefile, which makes
    /// the "pushed to the pagefile" health warning climb precisely because the fix worked. Those
    /// pages cost nothing now - a frozen process never faults them back in - so the warning
    /// discounts this figure rather than reporting paging that cannot hurt the session.
    /// </summary>
    public double FrozenWorkingSetGb
    {
        get { lock (_lock) return _frozenBytes / (double)(1024L * 1024 * 1024); }
    }

    /// <summary>Stops the watch. Resuming frozen processes is the caller's job on shutdown, since
    /// it must happen whether or not this was ever disposed cleanly.</summary>
    public void Dispose() => StopWatching();
}

/// <summary>Freeze state of one process, as the Status tab's process table shows it.</summary>
public enum FreezeState
{
    Running,
    Frozen,
    /// <summary>Thawed by hand (the process or its whole app) and kept running for the rest of
    /// the session.</summary>
    KeptRunning,
}

/// <summary>One row of the process table. MemoryBytes is the live working set, or for a frozen
/// process what it held when it was frozen.</summary>
public sealed record FreezeProcessRow(string AppName, int ProcessId, string ProcessName,
    string WindowTitle, long MemoryBytes, FreezeState State);
