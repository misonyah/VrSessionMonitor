namespace VrSessionMonitor.Modules.Frame;

/// <summary>
/// Detects a "double-flick → sprint" on a single stick and latches a sprint state. Push the stick past
/// <c>pushThreshold</c>, let it return below <c>centerThreshold</c>, then push past
/// <c>pushThreshold</c> again within <c>windowSeconds</c> → sprint. Sprint holds while the stick stays
/// above <c>centerThreshold</c> and ends the instant it returns to center; re-arm with another
/// double-flick. A single sustained push (no release between) never sprints, so normal walking is
/// unaffected. Pure and OpenVR-free so the gesture is unit-testable; the mover feeds it the deadzoned
/// stick magnitude each tick and multiplies movement speed while <see cref="Sprinting"/> is true. The
/// hysteresis between push and center keeps a stick hovering near one threshold from chattering.
/// </summary>
public sealed class SprintFlick
{
    private enum State { Idle, Pushed, Gap, Sprint }

    private readonly double _window;
    private readonly float _push;
    private readonly float _center;

    private State _state = State.Idle;
    private double _gapElapsed;

    /// <param name="windowSeconds">Max time between the first flick's release and the second push for the
    /// pair to count as a double-flick.</param>
    /// <param name="pushThreshold">Stick magnitude (0..1) that counts as "pushed".</param>
    /// <param name="centerThreshold">Stick magnitude below which the stick counts as released/centered;
    /// below <paramref name="pushThreshold"/> for hysteresis.</param>
    public SprintFlick(double windowSeconds = 0.25, float pushThreshold = 0.5f, float centerThreshold = 0.2f)
    {
        _window = Math.Max(0.0, windowSeconds);
        _push = pushThreshold;
        _center = centerThreshold;
    }

    /// <summary>True while the sprint state is latched on.</summary>
    public bool Sprinting => _state == State.Sprint;

    /// <summary>Advances the detector with this tick's stick <paramref name="magnitude"/> (0..1) and
    /// elapsed <paramref name="dtSeconds"/>, and returns whether sprint is active after this tick.</summary>
    public bool Step(float magnitude, double dtSeconds)
    {
        switch (_state)
        {
            case State.Idle:
                // First push of a potential double-flick.
                if (magnitude >= _push) _state = State.Pushed;
                break;

            case State.Pushed:
                // The first push must be RELEASED to count as a flick; holding from idle stays here
                // forever, so a single sustained push is just normal (un-sprinted) movement.
                if (magnitude < _center) { _state = State.Gap; _gapElapsed = 0; }
                break;

            case State.Gap:
                _gapElapsed += Math.Max(0.0, dtSeconds);
                if (magnitude >= _push) _state = State.Sprint;       // second push in time → sprint
                else if (_gapElapsed > _window) _state = State.Idle; // too slow → start over
                break;

            case State.Sprint:
                if (magnitude < _center) _state = State.Idle;        // centering ends the sprint
                break;
        }

        return _state == State.Sprint;
    }
}
