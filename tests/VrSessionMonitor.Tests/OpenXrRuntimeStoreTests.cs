using Microsoft.Win32;
using VrSessionMonitor.Modules.OpenXr;
using VrSessionMonitor.Optimizations;
using VrSessionMonitor.Tests.Fakes;
using Xunit;

namespace VrSessionMonitor.Tests;

public class OpenXrRuntimeStoreTests
{
    private const OptRegistryHive LM = OptRegistryHive.LocalMachine;
    private const string Key = @"SOFTWARE\Khronos\OpenXR\1";
    private const string Avail = @"SOFTWARE\Khronos\OpenXR\1\AvailableRuntimes";

    [Fact]
    public void ListAvailable_returns_registered_manifests_marking_the_active_one()
    {
        var reg = new FakeRegistryAccessor();
        reg.Seed(LM, Key, "ActiveRuntime", @"C:\RT\vdxr.json");
        reg.SeedValueNames(LM, Avail, new[] { @"C:\RT\vdxr.json", @"C:\RT\steamxr_win64.json" });
        var store = new OpenXrRuntimeStore(reg, _ => Task.FromResult(true));

        var list = store.ListAvailable();

        Assert.Equal(2, list.Count);
        Assert.True(list.Single(r => r.ManifestPath == @"C:\RT\vdxr.json").IsActive);
        Assert.False(list.Single(r => r.ManifestPath == @"C:\RT\steamxr_win64.json").IsActive);
    }

    [Fact]
    public void ListAvailable_is_empty_when_openxr_key_absent()
    {
        var store = new OpenXrRuntimeStore(new FakeRegistryAccessor(), _ => Task.FromResult(true));
        Assert.Empty(store.ListAvailable());
        Assert.Null(store.GetActiveRuntimePath());
    }

    [Fact]
    public async Task SetActive_skips_a_runtime_not_in_available_list()
    {
        var reg = new FakeRegistryAccessor();
        reg.SeedValueNames(LM, Avail, new[] { @"C:\RT\vdxr.json" });
        var store = new OpenXrRuntimeStore(reg, _ => Task.FromResult(true));
        Assert.False(await store.SetActiveRuntimeAsync(@"C:\RT\gone.json"));
        Assert.Empty(reg.SetCalls);
    }

    [Fact]
    public async Task SetActive_is_a_noop_when_already_active_ignoring_case()
    {
        var reg = new FakeRegistryAccessor();
        reg.Seed(LM, Key, "ActiveRuntime", @"C:\RT\VDXR.json");
        reg.SeedValueNames(LM, Avail, new[] { @"C:\RT\vdxr.json" });
        var store = new OpenXrRuntimeStore(reg, _ => Task.FromResult(true));
        Assert.True(await store.SetActiveRuntimeAsync(@"C:\RT\vdxr.json"));
        Assert.Empty(reg.SetCalls);
    }

    [Fact]
    public async Task SetActive_grants_once_then_writes_when_access_denied()
    {
        var reg = new GrantGatedRegistry(available: new[] { @"C:\RT\steamxr.json" });
        var granted = false;
        var store = new OpenXrRuntimeStore(reg, _ => { reg.Granted = true; granted = true; return Task.FromResult(true); });
        Assert.True(await store.SetActiveRuntimeAsync(@"C:\RT\steamxr.json"));
        Assert.True(granted);
        Assert.Equal(@"C:\RT\steamxr.json", reg.LastWrittenActiveRuntime);
    }

    [Fact]
    public async Task SetActive_returns_false_without_throwing_when_grant_declined()
    {
        var reg = new GrantGatedRegistry(available: new[] { @"C:\RT\steamxr.json" }); // stays denied
        var store = new OpenXrRuntimeStore(reg, _ => Task.FromResult(false));
        Assert.False(await store.SetActiveRuntimeAsync(@"C:\RT\steamxr.json"));
        Assert.Null(reg.LastWrittenActiveRuntime);
    }

    [Fact]
    public async Task SetActive_returns_false_on_empty_path()
    {
        var store = new OpenXrRuntimeStore(new FakeRegistryAccessor(), _ => Task.FromResult(true));
        Assert.False(await store.SetActiveRuntimeAsync(""));
    }

    /// <summary>IRegistryAccessor double whose SetValue throws UnauthorizedAccessException until
    /// <see cref="Granted"/> is set — models an HKLM key the user hasn't been granted write access to
    /// yet, so the store's grant-then-retry path can be exercised without elevation.</summary>
    private sealed class GrantGatedRegistry : IRegistryAccessor
    {
        private readonly string[] _available;
        public bool Granted;
        public string? LastWrittenActiveRuntime;

        public GrantGatedRegistry(string[] available) => _available = available;

        public object? GetValue(OptRegistryHive hive, string subKeyPath, string valueName) =>
            valueName == "ActiveRuntime" ? LastWrittenActiveRuntime : null;

        public string[] GetValueNames(OptRegistryHive hive, string subKeyPath) =>
            subKeyPath.EndsWith("AvailableRuntimes") ? _available : System.Array.Empty<string>();

        public void SetValue(OptRegistryHive hive, string subKeyPath, string valueName, object value, RegistryValueKind kind)
        {
            if (!Granted) throw new System.UnauthorizedAccessException("denied");
            if (valueName == "ActiveRuntime") LastWrittenActiveRuntime = (string)value;
        }

        public void DeleteValue(OptRegistryHive hive, string subKeyPath, string valueName) { }
    }
}
