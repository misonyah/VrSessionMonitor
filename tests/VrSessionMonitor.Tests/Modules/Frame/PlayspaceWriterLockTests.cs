using VrSessionMonitor.Modules.Frame;
using Xunit;

namespace VrSessionMonitor.Tests.Modules.Frame;

/// <summary>
/// Two playspace movers reacting to the same grab each commit their own pose, and the playspace jumps
/// between them. The writer lock makes the second one stand down. A named mutex is owned per THREAD,
/// so each "mover" here runs on its own thread, as it would in its own process.
/// </summary>
public class PlayspaceWriterLockTests
{
    private static string UniqueName() => $"VrSessionMonitor-Test-PlayspaceWriter-{Guid.NewGuid():N}";

    private static T OnThread<T>(Func<T> f)
    {
        T result = default!;
        var t = new Thread(() => result = f());
        t.Start();
        t.Join();
        return result;
    }

    [Fact]
    public void Second_writer_is_refused_while_the_first_holds_the_lock()
    {
        var name = UniqueName();
        using var hold = new ManualResetEventSlim();
        using var acquired = new ManualResetEventSlim();
        var first = new Thread(() =>
        {
            using var l = new PlayspaceWriterLock(name);
            Assert.True(l.TryAcquire(TimeSpan.Zero));
            acquired.Set();
            hold.Wait();
            l.Release();
        });
        first.Start();
        acquired.Wait();

        Assert.False(OnThread(() => { using var l = new PlayspaceWriterLock(name); return l.TryAcquire(TimeSpan.Zero); }));

        hold.Set();
        first.Join();
        Assert.True(OnThread(() => { using var l = new PlayspaceWriterLock(name); return l.TryAcquire(TimeSpan.Zero); }));
    }

    [Fact]
    public void A_writer_that_died_without_releasing_does_not_block_the_next()
    {
        var name = UniqueName();
        // Acquire and let the thread end without Release — what a killed process leaves behind.
        OnThread(() => new PlayspaceWriterLock(name).TryAcquire(TimeSpan.Zero));

        Assert.True(OnThread(() => { using var l = new PlayspaceWriterLock(name); return l.TryAcquire(TimeSpan.Zero); }));
    }
}
