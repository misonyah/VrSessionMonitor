using VrSessionMonitor.Config;

namespace VrSessionMonitor.Modules.ModuleSystem;

/// <summary>
/// The compiled-in modules. This is the ONLY source file that may test an <c>INCLUDE_&lt;MODULE&gt;</c>
/// symbol to register a module; everything else asks the catalog. The lookups take the module list
/// as a parameter so they can be tested with fakes.
/// </summary>
public static class ModuleCatalog
{
    public static IReadOnlyList<IVrsmModule> All { get; } = Build();

    private static IReadOnlyList<IVrsmModule> Build()
    {
        var modules = new List<IVrsmModule>();
#if INCLUDE_FRAME
        modules.Add(new Frame.FrameModule());
#endif
        return modules;
    }

    /// <summary>The handler for a child-process mode (<paramref name="arg"/> is <c>args[0]</c>), or
    /// null when no compiled-in module registers it.</summary>
    public static Func<string[], int>? FindChildMode(IEnumerable<IVrsmModule> modules, string arg)
    {
        foreach (var module in modules)
            if (module.ChildModes.TryGetValue(arg, out var handler)) return handler;
        return null;
    }

    /// <summary>Whether a session of this kind can run in this build. VirtualDesktop is core-owned
    /// until the Quest module exists, so it is always supported.</summary>
    public static bool SupportsSessionKind(IEnumerable<IVrsmModule> modules, HeadsetSessionKind kind) =>
        kind == HeadsetSessionKind.VirtualDesktop || modules.Any(m => m.SessionKinds.Contains(kind));

    /// <summary>Whether a headset part does anything in this build: core-owned parts always do; a
    /// module-owned part only when that module is compiled in (see HeadsetPartNames.OwningModule).</summary>
    public static bool IsPartAvailable(IEnumerable<IVrsmModule> modules, string part) =>
        HeadsetPartNames.OwningModule(part) is not { } owner
        || modules.Any(m => string.Equals(m.Id, owner, StringComparison.OrdinalIgnoreCase));
}
