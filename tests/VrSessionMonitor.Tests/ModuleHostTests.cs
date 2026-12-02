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
