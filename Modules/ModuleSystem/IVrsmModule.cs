using VrSessionMonitor.Config;

namespace VrSessionMonitor.Modules.ModuleSystem;

/// <summary>
/// One optional, compile-time module: a hardware- or app-specific subsystem (the Steam Frame, the
/// Quest, SlimeVR...) that a build can include or leave out with its <c>Include&lt;Module&gt;</c>
/// MSBuild switch. Core talks to a module only through this interface and the contributions
/// <see cref="Attach"/> returns, so a module's own folder needs no <c>#if</c> at all; only
/// <see cref="ModuleCatalog"/> knows which modules are compiled in.
///
/// The members other than <see cref="Attach"/> are read before the tray exists: child-process modes
/// are dispatched from <c>Program.Main</c>, and OSC parameter names must be known before the shared
/// OSC listener is constructed (it fixes its parameter set at construction).
/// </summary>
public interface IVrsmModule
{
    /// <summary>Stable id, also the owner id used by <c>HeadsetPartNames.OwningModule</c>.</summary>
    string Id { get; }

    string DisplayName { get; }

    /// <summary>Headset session kinds whose session flow this module provides. A profile whose kind
    /// no compiled-in module provides runs nothing headset-specific (it never falls back to another
    /// kind's flow).</summary>
    IReadOnlyCollection<HeadsetSessionKind> SessionKinds { get; }

    /// <summary>Child-process modes keyed by <c>args[0]</c> (e.g. <c>--floor-measure</c>). The handler
    /// receives the full argument array and returns the process exit code.</summary>
    IReadOnlyDictionary<string, Func<string[], int>> ChildModes { get; }

    /// <summary>VRChat OSC parameter names this module wants delivered, given the current config.</summary>
    IReadOnlyList<string> OscParameters(MonitorConfig config);

    /// <summary>Builds the module's runtime pieces against the tray's core services. Called once.</summary>
    ModuleContributions Attach(ModuleContext context);
}
