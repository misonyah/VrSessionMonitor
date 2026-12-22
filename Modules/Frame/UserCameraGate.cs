namespace VrSessionMonitor.Modules.Frame;

/// <summary>
/// Decides whether VRChat's camera is in "Flying" mode. Flying steers the camera with the same
/// controller inputs the playspace mover binds at overlay priority (bumpers, and the sticks in lock
/// mode), so while it is on the mover releases its bindings and ignores grabs.
///
/// The state comes from VRChat's OSCQuery tree: <c>/usercamera/Mode</c> (0 = camera closed) and
/// <c>/usercamera/Flying</c>. Flying is a remembered camera setting that stays true after the camera
/// is closed, so it only counts while the camera is open. Unknown state (VRChat not running, OSC off,
/// an older build without these nodes) fails open: the mover keeps working.
/// </summary>
public static class UserCameraGate
{
    public const string ModePath = "/usercamera/Mode";
    public const string FlyingPath = "/usercamera/Flying";

    public static bool BlocksMover(int? mode, bool? flying) =>
        mode is int m && m != 0 && flying == true;
}
