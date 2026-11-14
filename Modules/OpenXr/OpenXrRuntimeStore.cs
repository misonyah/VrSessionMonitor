using Microsoft.Win32;
using VrSessionMonitor.Logging;
using VrSessionMonitor.Optimizations;

namespace VrSessionMonitor.Modules.OpenXr;

/// <summary>One installed OpenXR runtime as the registry reports it.</summary>
public sealed record OpenXrRuntimeInfo(string ManifestPath, string Label, bool IsActive);

/// <summary>Testability seam over <see cref="OpenXrRuntimeStore"/> so the session orchestrator can
/// take a fake.</summary>
public interface IOpenXrRuntimeStore
{
    IReadOnlyList<OpenXrRuntimeInfo> ListAvailable();
    string? GetActiveRuntimePath();
    Task<bool> SetActiveRuntimeAsync(string manifestPath);
}

/// <summary>
/// Reads and switches the machine's active OpenXR runtime.
///
/// Discovery is the registry's own list: the value NAMES under
/// HKLM\SOFTWARE\Khronos\OpenXR\1\AvailableRuntimes are the installed runtime manifest paths, and
/// ActiveRuntime names the current one. 64-bit key only — VRChat and the VR tooling here are 64-bit,
/// and 32-bit OpenXR apps (the WOW6432Node key) are out of scope.
/// </summary>
public sealed class OpenXrRuntimeStore : IOpenXrRuntimeStore
{
    public const string KeyPath = @"SOFTWARE\Khronos\OpenXR\1";
    private const string ActiveValueName = "ActiveRuntime";
    private const string AvailableKeyPath = KeyPath + @"\AvailableRuntimes";

    private readonly IRegistryAccessor _registry;
    private readonly Func<string[], Task<bool>> _grantWriteAccess;

    /// <param name="grantWriteAccess">One-time elevated HKLM write grant; the composition root passes
    /// RegistryAccessGrant.GrantWriteAccessAsync. Taken as a delegate so the grant path is testable
    /// without spawning an elevated process.</param>
    public OpenXrRuntimeStore(IRegistryAccessor registry, Func<string[], Task<bool>> grantWriteAccess)
    {
        _registry = registry;
        _grantWriteAccess = grantWriteAccess;
    }

    /// <summary>The active OpenXR runtime manifest path, or null if none is set / the key is absent.</summary>
    public string? GetActiveRuntimePath() =>
        _registry.GetValue(OptRegistryHive.LocalMachine, KeyPath, ActiveValueName) as string;

    /// <summary>Every installed runtime, each flagged if it is the active one. Empty when OpenXR
    /// isn't installed (the AvailableRuntimes key doesn't exist).</summary>
    public IReadOnlyList<OpenXrRuntimeInfo> ListAvailable()
    {
        var active = GetActiveRuntimePath();
        return _registry.GetValueNames(OptRegistryHive.LocalMachine, AvailableKeyPath)
            .Select(path => new OpenXrRuntimeInfo(
                path, Label(path), string.Equals(path, active, StringComparison.OrdinalIgnoreCase)))
            .ToList();
    }

    /// <summary>
    /// Makes <paramref name="manifestPath"/> the active OpenXR runtime. Returns true when it is (or
    /// becomes) active, false when the switch was skipped. Convenience, not a hard dependency: every
    /// failure path logs and returns false rather than throwing, so it can never block a session start.
    /// Writing the HKLM value needs a one-time elevated ACL grant; the first denied write triggers it
    /// (one UAC prompt), after which the grant persists and later writes go straight through.
    /// </summary>
    public async Task<bool> SetActiveRuntimeAsync(string manifestPath)
    {
        if (string.IsNullOrWhiteSpace(manifestPath)) return false;

        if (!ListAvailable().Any(r => string.Equals(r.ManifestPath, manifestPath, StringComparison.OrdinalIgnoreCase)))
        {
            Log.Warn("OpenXR", $"Requested runtime '{manifestPath}' is not among the installed OpenXR runtimes — not switching.");
            return false;
        }

        if (string.Equals(GetActiveRuntimePath(), manifestPath, StringComparison.OrdinalIgnoreCase))
            return true;

        try
        {
            Write(manifestPath);
            Log.Info("OpenXR", $"Active OpenXR runtime set to '{manifestPath}'.");
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            if (!await _grantWriteAccess(new[] { KeyPath }).ConfigureAwait(false))
            {
                Log.Warn("OpenXR", "HKLM write access for the OpenXR runtime key was not granted — leaving the active runtime unchanged.");
                return false;
            }
            try
            {
                Write(manifestPath);
                Log.Info("OpenXR", $"Active OpenXR runtime set to '{manifestPath}' after one-time access grant.");
                return true;
            }
            catch (Exception ex)
            {
                Log.Warn("OpenXR", $"Writing the active OpenXR runtime failed even after the access grant: {ex.Message}");
                return false;
            }
        }
        catch (Exception ex)
        {
            Log.Warn("OpenXR", $"Writing the active OpenXR runtime failed: {ex.Message}");
            return false;
        }
    }

    private void Write(string manifestPath) =>
        _registry.SetValue(OptRegistryHive.LocalMachine, KeyPath, ActiveValueName, manifestPath, RegistryValueKind.String);

    /// <summary>A friendly label from the manifest's folder+file name (e.g. "SteamVR\steamxr_win64.json"),
    /// without parsing the JSON.</summary>
    private static string Label(string manifestPath)
    {
        try
        {
            var dir = Path.GetFileName(Path.GetDirectoryName(manifestPath) ?? "");
            var file = Path.GetFileName(manifestPath);
            return string.IsNullOrEmpty(dir) ? file : $@"{dir}\{file}";
        }
        catch
        {
            return manifestPath;
        }
    }
}
