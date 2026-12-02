using VrSessionMonitor.Tray;

namespace VrSessionMonitor.Modules.ModuleSystem;

/// <summary>A long-running piece of a module, started and disposed with the tray.</summary>
public interface IModuleService : IDisposable
{
    void Start();
}

/// <summary>One Status-tab value: the text shown and the dot colour.</summary>
public readonly record struct ModuleStatus(string Text, StatusLevel Level);

/// <summary>A Status-tab row a module owns. <see cref="Read"/> is called on every status refresh.</summary>
public sealed record ModuleStatusRow(string Name, Func<ModuleStatus> Read);

/// <summary>What the settings window offers a module building its tab: saving the config, and the
/// window's standard labelled text row (label, initial value, commit callback).</summary>
public sealed record ModuleSettingsHost(Action SaveConfig, Func<string, string, Action<string>, Control> TextRow);

/// <summary>A settings tab a module owns. <see cref="Build"/> returns the tab's whole content.</summary>
public sealed record ModuleSettingsTab(string Title, Func<ModuleSettingsHost, Control> Build);

/// <summary>Everything a module adds to the running app. Empty lists mean "nothing of that kind".</summary>
public sealed class ModuleContributions
{
    public List<IModuleService> Services { get; } = new();
    public List<ModuleStatusRow> StatusRows { get; } = new();
    public List<ModuleSettingsTab> SettingsTabs { get; } = new();
    public List<ISessionPhase> SessionPhases { get; } = new();

    /// <summary>Subscribed to the shared OSC listener's ParameterReceived (address, value).</summary>
    public List<Action<string, object?>> OscHandlers { get; } = new();
}
