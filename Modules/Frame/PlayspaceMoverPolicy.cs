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
    /// <summary>Still holding and the hands moved: shift the standing origin by (Dx,Dy,Dz).</summary>
    Move,
    /// <summary>Both triggers released: the last commit already holds; just stop dragging.</summary>
    Release,
}

/// <summary>A standing-pose command with the raw-space translation delta for <see cref="MoveKind.Move"/>.</summary>
public readonly record struct MoveCommand(MoveKind Kind, float Dx, float Dy, float Dz)
{
    public static readonly MoveCommand None = new(MoveKind.None, 0, 0, 0);
    public static readonly MoveCommand Grab = new(MoveKind.Grab, 0, 0, 0);
    public static readonly MoveCommand Release = new(MoveKind.Release, 0, 0, 0);
    public static MoveCommand Move(float dx, float dy, float dz) => new(MoveKind.Move, dx, dy, dz);
}

/// <summary>
/// The two-hand grab-drag as a pure state machine, with no OpenVR: feed it per tick whether both
/// triggers (grips or the bound back buttons) are held and the raw-space hand midpoint, and it
/// returns what to do to the chaperone standing pose. Holding both triggers grabs; moving the hands
/// pulls the playspace by the hand delta times <paramref name="speed"/> in all three axes (lift to
/// rise, lower to sink); releasing locks. Measuring the midpoint in RAW space is what stops a move
/// from feeding back on itself when the standing origin shifts — the same reasoning as
/// <see cref="Floor.FrameFloorPolicy"/>.
///
/// There is deliberately no hold-still auto-recenter: standing still must never snap the playspace
/// back (the behaviour the standalone tool's --noreset removed).
/// </summary>
public sealed class PlayspaceMoverPolicy
{
    private readonly float _speed;
    private bool _dragging;
    private Vec3 _anchor;

    public PlayspaceMoverPolicy(float speed) => _speed = speed;

    /// <summary>True while both triggers are held with the hands tracking.</summary>
    public bool Dragging => _dragging;

    public MoveCommand Step(bool bothHeld, bool handsValid, Vec3 midpoint)
    {
        if (bothHeld && handsValid)
        {
            if (!_dragging)
            {
                _dragging = true;
                _anchor = midpoint;
                return MoveCommand.Grab;
            }

            var cmd = MoveCommand.Move(
                (midpoint.X - _anchor.X) * _speed,
                (midpoint.Y - _anchor.Y) * _speed,
                (midpoint.Z - _anchor.Z) * _speed);
            _anchor = midpoint;
            return cmd;
        }

        if (_dragging && !bothHeld)
        {
            _dragging = false;
            return MoveCommand.Release;
        }

        // Held but hands not tracking (keep the drag and the anchor, emit no motion so a tracking
        // blip can't fling the playspace), or simply idle.
        return MoveCommand.None;
    }
}
