using System;
using System.Collections.Generic;
using VrSessionMonitor.Config;
using VrSessionMonitor.Modules.ModuleSystem;
using Xunit;

namespace VrSessionMonitor.Tests;

/// <summary>
/// The registry's lookups: child-process modes are dispatched by their first argument, and a
/// headset session kind is runnable only when a compiled-in module declares it (VirtualDesktop stays
/// core-owned until the Quest module exists). These are what keep a module-off build from silently
/// running another headset's flow.
/// </summary>
public class ModuleCatalogTests
{
    private sealed class FakeModule : IVrsmModule
    {
        public string Id { get; init; } = "fake";
        public string DisplayName => "Fake";
        public IReadOnlyCollection<HeadsetSessionKind> SessionKinds { get; init; } = Array.Empty<HeadsetSessionKind>();
        public IReadOnlyDictionary<string, Func<string[], int>> ChildModes { get; init; } = new Dictionary<string, Func<string[], int>>();
        public IReadOnlyList<string> OscParameters(MonitorConfig config) => Array.Empty<string>();
        public ModuleContributions Attach(ModuleContext context) => new();
    }

    [Fact]
    public void FindChildMode_returns_the_handler_registered_for_the_arg()
    {
        var mods = new[] { new FakeModule { ChildModes = new Dictionary<string, Func<string[], int>> { ["--x"] = _ => 7 } } };
        var handler = ModuleCatalog.FindChildMode(mods, "--x");
        Assert.NotNull(handler);
        Assert.Equal(7, handler!(new[] { "--x" }));
    }

    [Fact]
    public void FindChildMode_returns_null_for_an_unknown_arg()
    {
        var mods = new[] { new FakeModule { ChildModes = new Dictionary<string, Func<string[], int>> { ["--x"] = _ => 7 } } };
        Assert.Null(ModuleCatalog.FindChildMode(mods, "--y"));
    }

    [Fact]
    public void VirtualDesktop_is_always_supported()
    {
        Assert.True(ModuleCatalog.SupportsSessionKind(Array.Empty<IVrsmModule>(), HeadsetSessionKind.VirtualDesktop));
    }

    [Fact]
    public void SteamLink_is_supported_only_when_a_module_declares_it()
    {
        Assert.False(ModuleCatalog.SupportsSessionKind(Array.Empty<IVrsmModule>(), HeadsetSessionKind.SteamLink));
        var frame = new FakeModule { SessionKinds = new[] { HeadsetSessionKind.SteamLink } };
        Assert.True(ModuleCatalog.SupportsSessionKind(new IVrsmModule[] { frame }, HeadsetSessionKind.SteamLink));
    }
}
