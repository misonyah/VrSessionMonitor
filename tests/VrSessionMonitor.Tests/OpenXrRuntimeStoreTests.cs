using System.Threading.Tasks;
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
}
