namespace VrSessionMonitor.Modules;

/// <summary>
/// Turns a stream of per-tracker firmware auto_reset events into a single "this one needs a
/// power-cycle" alert. A lone auto_reset is normal and self-corrects; what signals a latched-dead
/// extension sensor is auto_resets that keep firing because the heal never sticks. Pure and
/// clock-injected so it is fully unit-testable.
///
/// Fires when <paramref name="threshold"/> resets land within <paramref name="window"/> for one
/// tracker, then stays quiet for <paramref name="cooldown"/> so a persistently-failing tracker
/// does not spam the user.
/// </summary>
public sealed class RepeatedResetDetector
{
    private readonly int _threshold;
    private readonly TimeSpan _window;
    private readonly TimeSpan _cooldown;

    private readonly Dictionary<string, Queue<DateTime>> _recent = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTime> _lastAlert = new(StringComparer.OrdinalIgnoreCase);

    public RepeatedResetDetector(int threshold, TimeSpan window, TimeSpan cooldown)
    {
        _threshold = threshold;
        _window = window;
        _cooldown = cooldown;
    }

    /// <summary>Record one auto_reset for <paramref name="mac"/> at <paramref name="nowUtc"/>.
    /// Returns true exactly on the observation that crosses the threshold within the window, honoring
    /// the per-tracker cooldown.</summary>
    public bool Observe(string mac, DateTime nowUtc)
    {
        if (!_recent.TryGetValue(mac, out var q))
        {
            q = new Queue<DateTime>();
            _recent[mac] = q;
        }

        q.Enqueue(nowUtc);
        while (q.Count > 0 && nowUtc - q.Peek() > _window) q.Dequeue();

        if (q.Count < _threshold) return false;

        if (_lastAlert.TryGetValue(mac, out var last) && nowUtc - last < _cooldown) return false;

        _lastAlert[mac] = nowUtc;
        return true;
    }
}
