using VrSessionMonitor.Optimizations;

namespace VrSessionMonitor.Modules.OpenXr;

/// <summary>One installed OpenXR runtime as the registry reports it.</summary>
public sealed record OpenXrRuntimeInfo(string ManifestPath, string Label, bool IsActive);

/// <summary>
/// Reads and switches the machine's active OpenXR runtime.
///
/// Discovery is the registry's own list: the value NAMES under
/// HKLM\SOFTWARE\Khronos\OpenXR\1\AvailableRuntimes are the installed runtime manifest paths, and
/// ActiveRuntime names the current one. 64-bit key only — VRChat and the VR tooling here are 64-bit,
/// and 32-bit OpenXR apps (the WOW6432Node key) are out of scope.
/// </summary>
public sealed class OpenXrRuntimeStore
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
