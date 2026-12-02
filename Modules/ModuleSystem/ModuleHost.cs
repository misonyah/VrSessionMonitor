using VrSessionMonitor.Config;
using VrSessionMonitor.Logging;

namespace VrSessionMonitor.Modules.ModuleSystem;

/// <summary>Every place core calls into a module goes through here, so that one faulty module cannot
/// take the tray, a shared event, or the other modules down with it: attaching, collecting OSC
/// parameters, handling shared events, and starting/disposing services.</summary>
public static class ModuleHost
{
    /// <summary>Attaches every module; a module whose Attach throws is logged and left out.</summary>
    public static List<ModuleContributions> AttachAll(IEnumerable<IVrsmModule> modules, ModuleContext context)
    {
        var all = new List<ModuleContributions>();
        foreach (var module in modules)
        {
            try { all.Add(module.Attach(context)); }
            catch (Exception ex) { Log.Error("Modules", $"Attaching module '{module.Id}' failed; it is disabled for this run", ex); }
        }
        return all;
    }

    /// <summary>Every module's OSC parameter names; a module that throws contributes none.</summary>
    public static List<string> CollectOscParameters(IEnumerable<IVrsmModule> modules, MonitorConfig config)
    {
        var names = new List<string>();
        foreach (var module in modules)
        {
            try { names.AddRange(module.OscParameters(config)); }
            catch (Exception ex) { Log.Error("Modules", $"Module '{module.Id}' OSC parameters failed", ex); }
        }
        return names;
    }

    /// <summary>Wraps a module's handler for a shared core event so a throw is logged instead of
    /// escaping into the raiser — which would skip every later subscriber and, for SteamVrMonitor's
    /// polling loop, end that loop for the session.</summary>
    public static Action<T> Guard<T>(string owner, Action<T> handler) => value =>
    {
        try { handler(value); }
        catch (Exception ex) { Log.Error("Modules", $"A '{owner}' module event handler failed", ex); }
    };

    public static void StartAll(IEnumerable<IModuleService> services)
    {
        foreach (var service in services)
        {
            try { service.Start(); }
            catch (Exception ex) { Log.Error("Modules", $"Starting {service.GetType().Name} failed", ex); }
        }
    }

    public static void DisposeAll(IEnumerable<IModuleService> services)
    {
        foreach (var service in services)
        {
            try { service.Dispose(); }
            catch (Exception ex) { Log.Error("Modules", $"Disposing {service.GetType().Name} failed", ex); }
        }
    }
}
