using System;
using System.Collections.Generic;
using VrSessionMonitor.Config;
using VrSessionMonitor.Modules.ModuleSystem;
using Xunit;

namespace VrSessionMonitor.Tests;

/// <summary>
/// A build without a module must neither seed a headset profile it cannot run nor record it as
/// "offered" (so a later build with the module still seeds it), and must not show checkboxes for
/// parts only that module reads.
/// </summary>
public class ModuleSeedingTests
{
    private sealed class FakeModule : IVrsmModule
    {
        public string Id { get; init; } = "fake";
        public string DisplayName => "Fake";
        public IReadOnlyCollection<HeadsetSessionKind> SessionKinds => Array.Empty<HeadsetSessionKind>();
        public IReadOnlyDictionary<string, Func<string[], int>> ChildModes { get; } = new Dictionary<string, Func<string[], int>>();
        public IReadOnlyList<string> OscParameters(MonitorConfig config) => Array.Empty<string>();
        public ModuleContributions Attach(ModuleContext context) => new();
    }

    [Fact]
    public void Unsupported_profile_is_not_seeded_and_not_marked_offered()
    {
        var c = new MonitorConfig();

        HeadsetProfiles.SeedDefaults(c, k => k == HeadsetSessionKind.VirtualDesktop);

        Assert.Null(HeadsetProfiles.Find(c, HeadsetProfiles.FrameId));
        Assert.DoesNotContain(HeadsetProfiles.FrameId, c.SeededHeadsetIds);

        HeadsetProfiles.SeedDefaults(c, _ => true);

        Assert.NotNull(HeadsetProfiles.Find(c, HeadsetProfiles.FrameId));
    }

    [Fact]
    public void All_supported_seeds_both_built_in_profiles()
    {
        var c = new MonitorConfig();
        HeadsetProfiles.SeedDefaults(c, _ => true);
        Assert.NotNull(HeadsetProfiles.Find(c, HeadsetProfiles.QuestId));
        Assert.NotNull(HeadsetProfiles.Find(c, HeadsetProfiles.FrameId));
    }

    [Fact]
    public void Frame_parts_are_owned_by_the_frame_module()
    {
        Assert.Equal("frame", HeadsetPartNames.OwningModule(HeadsetPartNames.FrameFloor));
        Assert.Null(HeadsetPartNames.OwningModule(HeadsetPartNames.Adb));
        Assert.Null(HeadsetPartNames.OwningModule(HeadsetPartNames.RemoteFaceTracking));
    }

    [Fact]
    public void Frame_part_is_unavailable_without_the_frame_module()
    {
        Assert.False(ModuleCatalog.IsPartAvailable(Array.Empty<IVrsmModule>(), HeadsetPartNames.FrameFloor));
        Assert.True(ModuleCatalog.IsPartAvailable(new IVrsmModule[] { new FakeModule { Id = "frame" } }, HeadsetPartNames.FrameFloor));
        Assert.True(ModuleCatalog.IsPartAvailable(Array.Empty<IVrsmModule>(), HeadsetPartNames.Adb));
    }
}
