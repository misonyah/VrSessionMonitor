using System.Diagnostics;
using Microsoft.Win32;
using VrSessionMonitor.Logging;

namespace VrSessionMonitor.Modules;

/// <summary>Whether the Steam client is running and logged in. Steam writes the logged-in account to
/// HKCU\Software\Valve\Steam\ActiveProcess\ActiveUser once login completes, and 0 before that.</summary>
public static class SteamClient
{
    public static bool IsLoggedIn()
    {
        try
        {
            if (Process.GetProcessesByName("steam").Length == 0) return false;
            return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam\ActiveProcess", "ActiveUser", 0) is int user && user != 0;
        }
        catch { return false; }
    }
}

/// <summary>Which Steam apps a <see cref="SteamUriLauncher"/> is starting right now. Shared across launchers
/// so two code paths starting the same app (the SteamVR-start apps and the session's overlay step) send
/// one request between them: a Steam app takes ~30 s to appear, too long for an "already running?"
/// check to catch the other path's launch.</summary>
public sealed class SteamLaunchGate
{
    private readonly HashSet<string> _inFlight = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The instance every production launcher uses.</summary>
    public static SteamLaunchGate Shared { get; } = new();

    public bool TryEnter(string appId) { lock (_inFlight) return _inFlight.Add(appId); }
    public void Exit(string appId) { lock (_inFlight) _inFlight.Remove(appId); }
}

/// <summary>
/// Sends steam://rungameid requests reliably. Steam silently drops a request that arrives while it is
/// still starting up or logging in (2026-10-17: SteamVR auto-started Steam, and the requests for two
/// overlays sent a second later never launched anything). So: wait until Steam is logged in, send,
/// check the app actually appeared, and send once more if it didn't.
/// </summary>
public sealed class SteamUriLauncher
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);

    private readonly Func<bool> _steamLoggedIn;
    private readonly Action<string> _launchUri;
    private readonly Func<string, bool> _isRunning;
    private readonly Func<TimeSpan, Task> _delay;
    private readonly TimeSpan _readyTimeout;
    private readonly TimeSpan _verifyAfter;
    private readonly TimeSpan _verifyTimeout;
    private readonly SteamLaunchGate _gate;

    /// <param name="gate">Launches in flight, shared with other launchers. Production code passes
    /// <see cref="SteamLaunchGate.Shared"/>; the default is a private gate, so tests stay independent.</param>
    /// <param name="verifyAfter">When to first look for the app after a request.</param>
    /// <param name="verifyTimeout">How long after a request to keep looking (every second) before asking
    /// Steam again. Generous on purpose: Steam starts OVR Toolkit through its settings app, and the
    /// overlay appeared 39 s after the request (2026-12-21); asking again while the first start is still
    /// under way starts a second copy, which dies on "Another instance is already running".</param>
    public SteamUriLauncher(Func<bool> steamLoggedIn, Action<string> launchUri, Func<string, bool> isRunning,
        Func<TimeSpan, Task>? delay = null, TimeSpan? readyTimeout = null, TimeSpan? verifyAfter = null,
        SteamLaunchGate? gate = null, TimeSpan? verifyTimeout = null)
    {
        _gate = gate ?? new SteamLaunchGate();
        _steamLoggedIn = steamLoggedIn;
        _launchUri = launchUri;
        _isRunning = isRunning;
        _delay = delay ?? Task.Delay;
        _readyTimeout = readyTimeout ?? TimeSpan.FromSeconds(90);
        _verifyAfter = verifyAfter ?? TimeSpan.FromSeconds(30);
        _verifyTimeout = verifyTimeout ?? TimeSpan.FromSeconds(90);
    }

    /// <summary>The production instance: real Steam login check and shell launch.</summary>
    public static SteamUriLauncher CreateDefault(Func<string, bool> isRunning) =>
        new(SteamClient.IsLoggedIn, uri => Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }), isRunning,
            gate: SteamLaunchGate.Shared);

    /// <summary>True once Steam is logged in; false if it isn't within the timeout.</summary>
    public async Task<bool> WaitUntilReadyAsync(string label)
    {
        var waited = TimeSpan.Zero;
        var logged = false;
        while (!_steamLoggedIn())
        {
            if (waited >= _readyTimeout)
            {
                Log.Warn("SteamLaunch", $"Steam still isn't logged in after {_readyTimeout.TotalSeconds:0}s — not starting {label}.");
                return false;
            }
            if (!logged) { Log.Info("SteamLaunch", $"Waiting for Steam to finish logging in before starting {label}."); logged = true; }
            await _delay(PollInterval).ConfigureAwait(false);
            waited += PollInterval;
        }
        return true;
    }

    /// <summary>Waits for Steam, sends steam://rungameid/&lt;appId&gt;, and — when a process name is
    /// known — verifies it appeared, retrying once. True when the app is (believed) started. Sends
    /// nothing while another launcher sharing the gate is already starting the same app.</summary>
    public async Task<bool> LaunchAsync(string appId, string? processName, string label)
    {
        if (!_gate.TryEnter(appId))
        {
            Log.Info("SteamLaunch", $"{label} is already being started — not asking Steam again.");
            return true;
        }
        try { return await LaunchOnceAsync(appId, processName, label).ConfigureAwait(false); }
        finally { _gate.Exit(appId); }
    }

    private async Task<bool> LaunchOnceAsync(string appId, string? processName, string label)
    {
        if (!await WaitUntilReadyAsync(label).ConfigureAwait(false)) return false;

        for (var attempt = 1; attempt <= 2; attempt++)
        {
            try { _launchUri($"steam://rungameid/{appId}"); }
            catch (Exception ex)
            {
                Log.Error("SteamLaunch", $"Failed to send steam://rungameid/{appId} for {label}", ex);
                return false;
            }

            if (string.IsNullOrWhiteSpace(processName)) return true;   // nothing to verify against

            if (await AppearsAsync(processName).ConfigureAwait(false)) return true;

            if (attempt == 1)
                Log.Warn("SteamLaunch", $"{label} didn't start within {_verifyTimeout.TotalSeconds:0}s of the Steam request — asking Steam once more.");
        }

        Log.Warn("SteamLaunch", $"{label} still isn't running after two Steam launch requests — giving up.");
        return false;
    }

    /// <summary>Waits <c>verifyAfter</c>, then checks every second until the app runs or
    /// <c>verifyTimeout</c> has passed since the request.</summary>
    private async Task<bool> AppearsAsync(string processName)
    {
        await _delay(_verifyAfter).ConfigureAwait(false);
        var waited = _verifyAfter;
        while (!_isRunning(processName))
        {
            if (waited >= _verifyTimeout) return false;
            await _delay(PollInterval).ConfigureAwait(false);
            waited += PollInterval;
        }
        return true;
    }
}
