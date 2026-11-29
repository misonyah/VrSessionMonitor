namespace VrSessionMonitor.Modules.Frame;

/// <summary>A point in RAW tracking space (metres). Deliberately not a Valve.VR type so the policy
/// stays free of OpenVR and unit-testable.</summary>
public readonly record struct Vec3(float X, float Y, float Z);

/// <summary>What a tick asks the OpenVR loop to do to the chaperone standing pose.</summary>
public enum MoveKind
{
    /// <summary>Nothing this tick.</summary>
    None,
    /// <summary>Both triggers just went down: anchor here and seed a full chaperone commit.</summary>
    Grab,
    /// <summary>Still holding and the hands moved/turned: shift and/or yaw the standing origin.</summary>
    Move,
    /// <summary>Both triggers released: the last commit already holds; just stop dragging.</summary>
    Release,
}

/// <summary>A discrete gesture recognised from a both-held-STILL hold (as opposed to a drag). Fired
/// once per hold when the hold has stayed within the move threshold for long enough.</summary>
public enum GestureEvent
{
    /// <summary>No gesture this tick.</summary>
    None,
    /// <summary>Held both still past the mode-hold time: toggle lock mode.</summary>
    ModeToggle,
    /// <summary>Held both still past the reset-hold time: reset modes and the playspace offset.</summary>
    Reset,
}

/// <summary>A standing-pose command for <see cref="MoveKind.Move"/>: a raw-space translation delta
/// (Dx,Dy,Dz) plus a yaw delta <paramref name="Dyaw"/> in radians, to be applied about the hand
/// midpoint. The two compose — a two-handed grab can slide and twist the playspace at once.</summary>
public readonly record struct MoveCommand(MoveKind Kind, float Dx, float Dy, float Dz, float Dyaw)
{
    public static readonly MoveCommand None = new(MoveKind.None, 0, 0, 0, 0);
    public static readonly MoveCommand Grab = new(MoveKind.Grab, 0, 0, 0, 0);
    public static readonly MoveCommand Release = new(MoveKind.Release, 0, 0, 0, 0);
    public static MoveCommand Move(float dx, float dy, float dz, float dyaw) => new(MoveKind.Move, dx, dy, dz, dyaw);
}

/// <summary>One tick's full outcome: the standing-pose <see cref="Move"/> command, any discrete
/// <see cref="Gesture"/> recognised this tick, and <see cref="DragConfirmed"/> — true on the single
/// tick a hold is first recognised as a real drag (hands moved past the threshold).</summary>
public readonly record struct TickResult(MoveCommand Move, GestureEvent Gesture, bool DragConfirmed)
{
    public static readonly TickResult Idle = new(MoveCommand.None, GestureEvent.None, false);
    public static TickResult Of(MoveCommand move, GestureEvent gesture = GestureEvent.None, bool dragConfirmed = false)
        => new(move, gesture, dragConfirmed);
}

/// <summary>
/// The two-hand grab-drag (translate + yaw) plus the both-held-still gestures, as a pure state machine
/// with no OpenVR: feed it per tick whether both triggers (grips or the bound back buttons) are held,
/// whether the hands are tracking, the raw-space hand midpoint, the raw-space heading of the line
/// between the hands (radians), and a monotonic clock. It returns what to do to the chaperone standing
/// pose, plus any discrete gesture.
///
/// Dragging: holding both grabs; moving the (low-passed) hand midpoint pulls the playspace by the hand
/// delta times <paramref name="speed"/> in all three axes; TWISTING the two-hand line yaws the
/// playspace 1:1 about the midpoint; releasing locks. Measuring the midpoint and heading in RAW space
/// is what stops a move from feeding back on itself when the standing origin shifts.
///
/// Gestures layer on top WITHOUT changing drag behaviour. While both are held, the policy tracks how
/// far the midpoint has strayed from where the hold began: move past <c>moveThresholdMeters</c> → it
/// is a drag (<see cref="TickResult.DragConfirmed"/> fires once, no gesture can fire this hold); stay
/// within it past <c>modeHoldSeconds</c> → <see cref="GestureEvent.ModeToggle"/>, past
/// <c>resetHoldSeconds</c> → <see cref="GestureEvent.Reset"/>. There is no hold-still auto-recenter of
/// the drag itself: standing still never snaps the playspace back on its own.
/// </summary>
public sealed class PlayspaceMoverPolicy
{
    private readonly float _speed;
    private readonly float _alpha;
    private readonly double _modeHold;
    private readonly double _resetHold;
    private readonly float _moveThreshold;

    private bool _dragging;
    private Vec3 _anchor;
    private Vec3 _smoothed;

    // Yaw tracking (continuous/unwrapped so the EMA is wrap-safe), the rotation analog of _anchor/_smoothed.
    private float _prevRawHeading;
    private float _contHeading;
    private float _smoothHeading;
    private float _anchorHeading;

    // Gesture tracking for the current both-held hold.
    private double _heldStart;
    private Vec3 _heldStartMid;
    private float _maxDisp;
    private bool _dragConfirmed;
    private bool _modeFired;
    private bool _resetFired;

    /// <param name="speed">Hand-movement → playspace-movement gain (translation only; yaw is 1:1).</param>
    /// <param name="smoothing">Low-pass factor in (0,1] applied to the hand midpoint and heading BEFORE
    /// the deltas are taken, so noise is damped without steady-state error (reach and total rotation are
    /// unaffected). 1 = no smoothing.</param>
    /// <param name="modeHoldSeconds">Both-held-still time before <see cref="GestureEvent.ModeToggle"/>.</param>
    /// <param name="resetHoldSeconds">Both-held-still time before <see cref="GestureEvent.Reset"/>.</param>
    /// <param name="moveThresholdMeters">How far the midpoint may stray from the hold's start before the
    /// hold counts as a drag and gestures are suppressed.</param>
    public PlayspaceMoverPolicy(float speed, float smoothing = 1f,
        double modeHoldSeconds = 1.0, double resetHoldSeconds = 3.0, float moveThresholdMeters = 0.04f)
    {
        _speed = speed;
        _alpha = Math.Clamp(smoothing, 0.001f, 1f);
        _modeHold = modeHoldSeconds;
        _resetHold = resetHoldSeconds;
        _moveThreshold = moveThresholdMeters;
    }

    /// <summary>True while both triggers are held with the hands tracking.</summary>
    public bool Dragging => _dragging;

    public TickResult Step(bool bothHeld, bool handsValid, Vec3 midpoint, float headingRadians, double nowSeconds)
    {
        if (bothHeld && handsValid)
        {
            if (!_dragging)
            {
                _dragging = true;
                _anchor = _smoothed = midpoint;
                _prevRawHeading = _contHeading = _smoothHeading = _anchorHeading = headingRadians;
                _heldStart = nowSeconds;
                _heldStartMid = midpoint;
                _maxDisp = 0f;
                _dragConfirmed = false;
                _modeFired = false;
                _resetFired = false;
                return TickResult.Of(MoveCommand.Grab);
            }

            // Translation: low-pass the midpoint, then measure the delta from the smoothed point. With
            // _alpha == 1 this collapses to the raw (midpoint - anchor) * speed.
            _smoothed = new Vec3(
                _smoothed.X + _alpha * (midpoint.X - _smoothed.X),
                _smoothed.Y + _alpha * (midpoint.Y - _smoothed.Y),
                _smoothed.Z + _alpha * (midpoint.Z - _smoothed.Z));

            var dx = (_smoothed.X - _anchor.X) * _speed;
            var dy = (_smoothed.Y - _anchor.Y) * _speed;
            var dz = (_smoothed.Z - _anchor.Z) * _speed;
            _anchor = _smoothed;

            // Yaw: accumulate wrapped per-tick heading changes into a continuous angle, low-pass that,
            // then emit the delta from the (advancing) anchor. 1:1 — twisting hands 30° yaws 30°.
            _contHeading += WrapPi(headingRadians - _prevRawHeading);
            _prevRawHeading = headingRadians;
            _smoothHeading += _alpha * (_contHeading - _smoothHeading);
            var dyaw = _smoothHeading - _anchorHeading;
            _anchorHeading = _smoothHeading;

            // Gesture recognition runs off the RAW midpoint (not the smoothed one) so the still/drag
            // decision reflects real hand travel.
            var disp = Dist(midpoint, _heldStartMid);
            if (disp > _maxDisp) _maxDisp = disp;

            var dragConfirmed = false;
            var gesture = GestureEvent.None;

            if (_maxDisp > _moveThreshold)
            {
                if (!_dragConfirmed) { _dragConfirmed = true; dragConfirmed = true; }
            }
            else
            {
                var elapsed = nowSeconds - _heldStart;
                if (!_resetFired && elapsed >= _resetHold) { _resetFired = true; gesture = GestureEvent.Reset; }
                else if (!_modeFired && elapsed >= _modeHold) { _modeFired = true; gesture = GestureEvent.ModeToggle; }
            }

            return TickResult.Of(MoveCommand.Move(dx, dy, dz, dyaw), gesture, dragConfirmed);
        }

        if (_dragging && !bothHeld)
        {
            _dragging = false;
            return TickResult.Of(MoveCommand.Release);
        }

        // Held but hands not tracking (keep the drag and the anchor, emit no motion so a tracking
        // blip can't fling the playspace), or simply idle.
        return TickResult.Idle;
    }

    private static float Dist(Vec3 a, Vec3 b)
    {
        float dx = a.X - b.X, dy = a.Y - b.Y, dz = a.Z - b.Z;
        return MathF.Sqrt(dx * dx + dy * dy + dz * dz);
    }

    /// <summary>Wraps an angle to (-π, π]; used so a heading crossing ±π produces a small per-tick delta
    /// rather than a ~2π jump.</summary>
    private static float WrapPi(float a)
    {
        while (a > MathF.PI) a -= 2 * MathF.PI;
        while (a < -MathF.PI) a += 2 * MathF.PI;
        return a;
    }
}
