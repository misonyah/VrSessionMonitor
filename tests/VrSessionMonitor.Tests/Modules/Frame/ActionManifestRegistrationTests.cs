using Valve.VR;
using VrSessionMonitor.Modules.Frame;
using Xunit;

namespace VrSessionMonitor.Tests;

/// <summary>
/// The playspace mover is started the moment vrserver appears, which can be before SteamVR's input
/// system accepts an action manifest (SetActionManifestPath returns IPCError). Without a retry the
/// mover fell back to grips-only for the whole session and never saw the Frame's back buttons.
/// </summary>
public class ActionManifestRegistrationTests
{
    private static (EVRInputError result, int calls, List<int> sleeps) Run(
        IEnumerable<EVRInputError> answers, int maxAttempts = 5)
    {
        using var e = answers.GetEnumerator();
        int calls = 0;
        var sleeps = new List<int>();
        var result = ActionManifestRegistration.Register(
            () => { calls++; e.MoveNext(); return e.Current; },
            sleeps.Add, maxAttempts, delayMs: 1000);
        return (result, calls, sleeps);
    }

    [Fact]
    public void Retries_while_SteamVR_input_is_not_ready_yet()
    {
        var (result, calls, sleeps) = Run(new[] { EVRInputError.IPCError, EVRInputError.IPCError, EVRInputError.None });

        Assert.Equal(EVRInputError.None, result);
        Assert.Equal(3, calls);
        Assert.Equal(new[] { 1000, 1000 }, sleeps);
    }

    [Fact]
    public void Succeeds_on_the_first_attempt_without_waiting()
    {
        var (result, calls, sleeps) = Run(new[] { EVRInputError.None });

        Assert.Equal(EVRInputError.None, result);
        Assert.Equal(1, calls);
        Assert.Empty(sleeps);
    }

    [Fact]
    public void Does_not_retry_an_error_that_waiting_cannot_fix()
    {
        var (result, calls, _) = Run(new[] { EVRInputError.MismatchedActionManifest, EVRInputError.None });

        Assert.Equal(EVRInputError.MismatchedActionManifest, result);
        Assert.Equal(1, calls);
    }

    [Fact]
    public void Gives_up_after_the_attempt_limit()
    {
        var (result, calls, sleeps) = Run(new[]
        {
            EVRInputError.IPCError, EVRInputError.IPCError, EVRInputError.IPCError, EVRInputError.None,
        }, maxAttempts: 3);

        Assert.Equal(EVRInputError.IPCError, result);
        Assert.Equal(3, calls);
        Assert.Equal(2, sleeps.Count);
    }
}
