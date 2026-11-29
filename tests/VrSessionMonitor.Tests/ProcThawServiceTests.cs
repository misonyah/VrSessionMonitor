using System;
using System.Collections.Generic;
using System.Linq;
using VrSessionMonitor.Modules.Mcp;
using VrSessionMonitor.Modules.Suspend;
using Xunit;

namespace VrSessionMonitor.Tests;

/// <summary>
/// The proc-thaw MCP server's core logic: find suspended processes, and resume/suspend strictly by
/// PID. Every mutating operation takes an int PID and validates existence; name resolution only
/// lists candidates and never acts, so an agent cannot blanket-suspend an image name.
/// </summary>
public class ProcThawServiceTests
{
    private sealed class FakeInventory : IProcessInventory
    {
        public readonly Dictionary<int, SuspendedProcessInfo> Store = new();

        public void Add(int pid, string name, int suspended, int total, bool responding, string title = "")
            => Store[pid] = new SuspendedProcessInfo(pid, name, suspended, total, responding, title);

        public IReadOnlyList<SuspendedProcessInfo> Snapshot() => Store.Values.ToList();
        public SuspendedProcessInfo? Get(int pid) => Store.TryGetValue(pid, out var i) ? i : null;
    }

    private sealed class FakeSuspender : IProcessSuspender
    {
        public FakeInventory? Inv;
        public readonly Dictionary<string, List<int>> ByName = new(StringComparer.OrdinalIgnoreCase);
        public readonly HashSet<int> Alive = new();
        public readonly List<int> ResumeCalls = new();
        public readonly List<int> SuspendCalls = new();

        public IReadOnlyList<int> GetProcessIds(string n) => ByName.TryGetValue(n, out var p) ? p : new List<int>();
        public bool IsRunning(int pid) => Alive.Contains(pid);

        public bool Resume(int pid)
        {
            ResumeCalls.Add(pid);
            if (Inv != null && Inv.Store.TryGetValue(pid, out var i))
                Inv.Store[pid] = i with { SuspendedThreads = 0, Responding = true };
            return true;
        }

        public bool Suspend(int pid)
        {
            SuspendCalls.Add(pid);
            if (Inv != null && Inv.Store.TryGetValue(pid, out var i))
                Inv.Store[pid] = i with { SuspendedThreads = i.TotalThreads, Responding = false };
            return true;
        }

        public bool IsSuspended(int pid) => Inv != null && Inv.Store.TryGetValue(pid, out var i) && i.FullySuspended;
        public bool TrimWorkingSet(int pid) => true;
        public long GetWorkingSetBytes(int pid) => 0;
        public string GetMainWindowTitle(int pid) => Inv != null && Inv.Store.TryGetValue(pid, out var i) ? i.WindowTitle : "";
    }

    private static (ProcThawService svc, FakeInventory inv, FakeSuspender sus) Build()
    {
        var inv = new FakeInventory();
        var sus = new FakeSuspender { Inv = inv };
        return (new ProcThawService(inv, sus), inv, sus);
    }

    [Fact]
    public void ListSuspended_returns_only_processes_with_suspended_threads_and_flags_fully_suspended()
    {
        var (svc, inv, _) = Build();
        inv.Add(100, "Unity", suspended: 40, total: 40, responding: false, title: "MyProject - Unity");
        inv.Add(200, "chrome", suspended: 0, total: 30, responding: true);   // not suspended at all
        inv.Add(300, "blender", suspended: 3, total: 12, responding: true);  // partially suspended

        var list = svc.ListSuspended();

        Assert.Equal(new[] { 100, 300 }, list.Select(p => p.Pid));
        var unity = list.Single(p => p.Pid == 100);
        Assert.True(unity.FullySuspended);
        Assert.Equal("MyProject - Unity", unity.WindowTitle);
        Assert.False(list.Single(p => p.Pid == 300).FullySuspended);
    }

    [Fact]
    public void ListSuspended_orders_most_suspended_first()
    {
        var (svc, inv, _) = Build();
        inv.Add(300, "blender", suspended: 3, total: 12, responding: true);  // 25%
        inv.Add(100, "Unity", suspended: 40, total: 40, responding: false);  // 100%

        Assert.Equal(new[] { 100, 300 }, svc.ListSuspended().Select(p => p.Pid));
    }

    [Fact]
    public void Resume_unknown_pid_fails_soft_and_does_not_touch_suspender()
    {
        var (svc, _, sus) = Build();

        var result = svc.Resume(4242);

        Assert.False(result.Success);
        Assert.Contains("4242", result.Message);
        Assert.Empty(sus.ResumeCalls);
    }

    [Fact]
    public void Resume_running_frozen_process_resumes_and_reports_zero_suspended_and_responding()
    {
        var (svc, inv, sus) = Build();
        inv.Add(100, "Unity", suspended: 40, total: 40, responding: false, title: "MyProject - Unity");
        sus.Alive.Add(100);

        var result = svc.Resume(100);

        Assert.True(result.Success);
        Assert.Equal(100, result.Pid);
        Assert.Equal("Unity", result.Name);
        Assert.Equal(0, result.SuspendedThreads);
        Assert.True(result.Responding);
        Assert.Equal(new[] { 100 }, sus.ResumeCalls);
    }

    [Fact]
    public void Suspend_running_process_suspends_and_reports_fully_suspended()
    {
        var (svc, inv, sus) = Build();
        inv.Add(100, "Unity", suspended: 0, total: 40, responding: true);
        sus.Alive.Add(100);

        var result = svc.Suspend(100);

        Assert.True(result.Success);
        Assert.Equal(40, result.SuspendedThreads);
        Assert.Equal(40, result.TotalThreads);
        Assert.False(result.Responding);
        Assert.Equal(new[] { 100 }, sus.SuspendCalls);
    }

    [Fact]
    public void FindByName_returns_candidates_with_suspended_state_and_never_acts()
    {
        var (svc, inv, sus) = Build();
        sus.ByName["Unity"] = new List<int> { 100, 101 };
        inv.Add(100, "Unity", suspended: 40, total: 40, responding: false, title: "A - Unity");
        inv.Add(101, "Unity", suspended: 0, total: 38, responding: true, title: "B - Unity");

        var candidates = svc.FindByName("Unity");

        Assert.Equal(new[] { 100, 101 }, candidates.Select(c => c.Pid));
        Assert.True(candidates.Single(c => c.Pid == 100).Suspended);
        Assert.False(candidates.Single(c => c.Pid == 101).Suspended);
        Assert.Empty(sus.ResumeCalls);
        Assert.Empty(sus.SuspendCalls);
    }
}
