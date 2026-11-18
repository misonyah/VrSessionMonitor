namespace VrSessionMonitor.Modules.Floor;

/// <summary>The measurement child's one-line stdout contract (JSON).
/// <paramref name="Status"/> is "committed" | "noop" | "failed". On "committed" from a probe,
/// <paramref name="EyeHeight"/> carries the newly learned eye-height; otherwise it is null.
/// <paramref name="Reason"/> carries the no-op/failure message for the chatbox.</summary>
public sealed record FloorMeasureResult(string Status, double FloorY, double? EyeHeight, string? Reason);
