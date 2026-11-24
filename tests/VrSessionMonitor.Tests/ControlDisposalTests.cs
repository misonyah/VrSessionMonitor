using VrSessionMonitor.Tray;
using Xunit;

namespace VrSessionMonitor.Tests;

/// <summary>
/// The Status tab rebuilds its freeze table whenever the running process set changes. WinForms'
/// Controls.Clear() detaches controls but does not dispose them, so each rebuild leaks the USER
/// (window) handles the old buttons and labels own until the GC finalizes them. Over a long session
/// with churning processes that exhausts the per-process 10,000-handle ceiling and every later
/// control creation throws Win32 1158 — the freeze/thaw buttons silently stop appearing. The fix is
/// a clear that also disposes, released here as ControlDisposal.ClearAndDispose.
/// </summary>
public class ControlDisposalTests
{
    [Fact]
    public void ClearAndDispose_removes_and_disposes_every_child()
    {
        using var parent = new Panel();
        var label = new Label();
        var button = new Button();
        parent.Controls.Add(label);
        parent.Controls.Add(button);

        ControlDisposal.ClearAndDispose(parent);

        Assert.Empty(parent.Controls);
        Assert.True(label.IsDisposed);
        Assert.True(button.IsDisposed);
    }

    [Fact]
    public void ClearAndDispose_disposes_nested_children_too()
    {
        using var parent = new Panel();
        var table = new TableLayoutPanel();
        var cell = new Label();
        table.Controls.Add(cell);
        parent.Controls.Add(table);

        ControlDisposal.ClearAndDispose(parent);

        Assert.Empty(parent.Controls);
        Assert.True(table.IsDisposed);
        Assert.True(cell.IsDisposed);   // disposing the container disposes its descendants
    }

    [Fact]
    public void ClearAndDispose_on_an_empty_container_is_a_no_op()
    {
        using var parent = new Panel();
        ControlDisposal.ClearAndDispose(parent);
        Assert.Empty(parent.Controls);
    }
}
