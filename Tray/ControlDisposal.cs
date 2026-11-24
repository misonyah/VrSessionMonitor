namespace VrSessionMonitor.Tray;

internal static class ControlDisposal
{
    /// <summary>
    /// Remove every child control from <paramref name="container"/> and dispose it, releasing the
    /// USER (window) handles it owns immediately.
    ///
    /// WinForms' <see cref="Control.ControlCollection.Clear"/> only detaches the controls; the
    /// handles they hold survive until the GC finalizes them. A panel that tears down and rebuilds
    /// its contents on a timer (the Status tab's freeze table) therefore leaks a batch of handles on
    /// every rebuild, and over a long session with churning processes that exhausts the per-process
    /// 10,000 USER-handle ceiling — after which every control creation throws
    /// <c>Win32Exception (1158)</c> and the freeze/thaw buttons silently stop rendering.
    ///
    /// Disposing a container disposes its descendants, so disposing the direct children is enough.
    /// </summary>
    public static void ClearAndDispose(Control container)
    {
        var children = new Control[container.Controls.Count];
        container.Controls.CopyTo(children, 0);
        container.Controls.Clear();
        foreach (var child in children)
            child.Dispose();
    }
}
