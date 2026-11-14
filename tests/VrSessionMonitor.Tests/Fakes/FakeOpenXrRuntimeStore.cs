using VrSessionMonitor.Modules.OpenXr;

namespace VrSessionMonitor.Tests.Fakes;

/// <summary>Records the runtime paths the orchestrator asked to activate, so flow tests can assert
/// what (if anything) was applied without touching the registry.</summary>
public sealed class FakeOpenXrRuntimeStore : IOpenXrRuntimeStore
{
    public readonly List<string> Applied = new();

    public IReadOnlyList<OpenXrRuntimeInfo> ListAvailable() => new List<OpenXrRuntimeInfo>();
    public string? GetActiveRuntimePath() => null;

    public Task<bool> SetActiveRuntimeAsync(string manifestPath)
    {
        Applied.Add(manifestPath);
        return Task.FromResult(true);
    }
}
