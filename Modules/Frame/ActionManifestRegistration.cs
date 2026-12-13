using Valve.VR;

namespace VrSessionMonitor.Modules.Frame;

/// <summary>
/// Registers the playspace mover's SteamVR Input action manifest, waiting out a SteamVR that is not
/// ready for it yet. The mover is started the moment vrserver appears, and SteamVR's input system can
/// still answer <see cref="EVRInputError.IPCError"/> for the next few seconds; registering only once
/// left the mover on grips-only for the whole session, deaf to the Frame's back buttons. Any other
/// error (a bad or mismatched manifest) is returned at once, since waiting cannot fix it.
/// </summary>
public static class ActionManifestRegistration
{
    public static EVRInputError Register(Func<EVRInputError> setManifestPath, Action<int> sleep,
        int maxAttempts, int delayMs)
    {
        var result = setManifestPath();
        for (var attempt = 1; result == EVRInputError.IPCError && attempt < maxAttempts; attempt++)
        {
            sleep(delayMs);
            result = setManifestPath();
        }
        return result;
    }
}
