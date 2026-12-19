using Valve.VR;

namespace VrSessionMonitor.Modules.Frame;

/// <summary>
/// Decides when the playspace mover should re-commit a clean floor on its own. The Steam Frame's
/// driver mints a chaperone universe with no standing zero pose on every connect, so SteamVR reports
/// an <c>Error_*</c> calibration state, puts the floor at eye level and asks for room setup. A full
/// working-set commit fixes it. This policy fires that commit only on an Error state, only once the
/// headset is tracking (a commit made without a valid HMD pose did not take), never while the user is
/// dragging, and with a doubling back-off so a commit SteamVR keeps rejecting is not repeated every
/// tick. Any non-error state resets the back-off, so the next reconnect heals at once.
/// </summary>
public sealed class FloorAutoHealPolicy
{
    private readonly double _initialBackoff;
    private readonly double _maxBackoff;
    private double _backoff;
    private double _nextAllowed = double.NegativeInfinity;

    public FloorAutoHealPolicy(double initialBackoffSeconds = 5, double maxBackoffSeconds = 30)
    {
        _initialBackoff = Math.Max(0, initialBackoffSeconds);
        _maxBackoff = Math.Max(_initialBackoff, maxBackoffSeconds);
        _backoff = _initialBackoff;
    }

    /// <summary>True when SteamVR's calibration state means the chaperone is broken, not merely warned.</summary>
    public static bool IsError(ChaperoneCalibrationState state) => (int)state >= (int)ChaperoneCalibrationState.Error;

    /// <summary>Returns true when the caller should commit a clean floor now.</summary>
    public bool Step(ChaperoneCalibrationState state, bool hmdValid, bool dragging, double nowSeconds)
    {
        if (!IsError(state))
        {
            _backoff = _initialBackoff;
            _nextAllowed = double.NegativeInfinity;
            return false;
        }
        if (!hmdValid || dragging || nowSeconds < _nextAllowed) return false;

        _nextAllowed = nowSeconds + _backoff;
        _backoff = Math.Min(_backoff * 2, _maxBackoff);
        return true;
    }
}
