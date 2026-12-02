using VrSessionMonitor.Logging;

namespace VrSessionMonitor.Modules.ModuleSystem;

/// <summary>Starts and disposes module services so that one failing service cannot take the tray,
/// or the other modules' services, down with it.</summary>
public static class ModuleHost
{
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
