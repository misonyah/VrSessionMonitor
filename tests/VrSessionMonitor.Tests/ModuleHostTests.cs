using System;
using VrSessionMonitor.Modules.ModuleSystem;
using Xunit;

namespace VrSessionMonitor.Tests;

/// <summary>
/// One module's service failing to start or stop must not take the tray (or the other modules'
/// services) down with it.
/// </summary>
public class ModuleHostTests
{
    private sealed class FakeService : IModuleService
    {
        public bool Throws { get; init; }
        public bool Started { get; private set; }
        public bool Disposed { get; private set; }

        public void Start()
        {
            if (Throws) throw new InvalidOperationException("start boom");
            Started = true;
        }

        public void Dispose()
        {
            if (Throws) throw new InvalidOperationException("dispose boom");
            Disposed = true;
        }
    }

    private sealed class FakeModule : IVrsmModule
    {
        public string Id { get; init; } = "fake";
        public bool ThrowsOnAttach { get; init; }
        public bool ThrowsOnOscParameters { get; init; }
        public string DisplayName => Id;
        public System.Collections.Generic.IReadOnlyCollection<Config.HeadsetSessionKind> SessionKinds => Array.Empty<Config.HeadsetSessionKind>();
        public System.Collections.Generic.IReadOnlyDictionary<string, Func<string[], int>> ChildModes { get; } = new System.Collections.Generic.Dictionary<string, Func<string[], int>>();
        public System.Collections.Generic.IReadOnlyList<string> OscParameters(Config.MonitorConfig config) =>
            ThrowsOnOscParameters ? throw new InvalidOperationException("osc boom") : new[] { Id + "/Param" };
        public ModuleContributions Attach(ModuleContext context) =>
            ThrowsOnAttach ? throw new InvalidOperationException("attach boom") : new ModuleContributions();
    }

    private static ModuleContext Context() => new(
        new Config.MonitorConfig(), () => { }, new Fakes.FakeHeadsetMonitor(), () => false, _ => { }, () => null, null, _ => true);

    [Fact]
    public void AttachAll_skips_a_module_whose_attach_throws_and_keeps_the_rest()
    {
        var contributions = ModuleHost.AttachAll(new IVrsmModule[]
        {
            new FakeModule { Id = "bad", ThrowsOnAttach = true },
            new FakeModule { Id = "good" },
        }, Context());

        Assert.Single(contributions);
    }

    [Fact]
    public void CollectOscParameters_skips_a_module_that_throws()
    {
        var names = ModuleHost.CollectOscParameters(new IVrsmModule[]
        {
            new FakeModule { Id = "bad", ThrowsOnOscParameters = true },
            new FakeModule { Id = "good" },
        }, new Config.MonitorConfig());

        Assert.Equal(new[] { "good/Param" }, names);
    }

    [Fact]
    public void Guard_swallows_a_throwing_module_event_handler()
    {
        var after = false;
        Action<bool> raise = ModuleHost.Guard<bool>("fake", _ => throw new InvalidOperationException("handler boom"));
        raise += _ => after = true;   // a later subscriber on the same event still runs

        raise(true);

        Assert.True(after);
    }

    [Fact]
    public void StartAll_starts_every_service_even_when_one_throws()
    {
        var throwing = new FakeService { Throws = true };
        var ok = new FakeService();
        ModuleHost.StartAll(new IModuleService[] { throwing, ok });
        Assert.True(ok.Started);
    }

    [Fact]
    public void DisposeAll_disposes_every_service_even_when_one_throws()
    {
        var throwing = new FakeService { Throws = true };
        var ok = new FakeService();
        ModuleHost.DisposeAll(new IModuleService[] { throwing, ok });
        Assert.True(ok.Disposed);
    }
}
