using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using VrSessionMonitor.Logging;

namespace VrSessionMonitor.Modules;

/// <summary>Spots an app instance that has died but left its fatal-error dialog open. Unity apps (OVR
/// Toolkit among them) show a "Fatal error" message box when they cannot start, for instance on
/// "Another instance is already running", and the process stays alive until someone clicks OK. Matched
/// by name, it looks like a running app, so a launch is skipped and the app never comes up.</summary>
public static class StuckInstance
{
    /// <summary>A visible top-level window of the process: its window class and title.</summary>
    public sealed record Window(string ClassName, string Title);

    private const string DialogClass = "#32770";   // the standard Windows dialog box (MessageBox)
    private const string FatalErrorTitle = "Fatal error";

    /// <summary>True when every visible top-level window the process has is a standard dialog box
    /// titled "Fatal error": nothing of the app itself is left. No window at all is not stuck, since a
    /// starting app has none yet.</summary>
    public static bool IsStuckOnFatalError(IReadOnlyCollection<Window> windows) =>
        windows.Count > 0 && windows.All(w =>
            string.Equals(w.ClassName, DialogClass, StringComparison.Ordinal)
            && string.Equals(w.Title.Trim(), FatalErrorTitle, StringComparison.OrdinalIgnoreCase));

    /// <summary>Kills (by PID) every process in <paramref name="pids"/> that is stuck on a fatal-error
    /// dialog. Returns how many it closed.</summary>
    public static int CloseStuck(string processName, IEnumerable<int> pids)
    {
        var closed = 0;
        foreach (var pid in pids)
        {
            if (!IsStuckOnFatalError(VisibleWindowsOf(pid))) continue;
            try
            {
                using var p = Process.GetProcessById(pid);
                p.Kill();
                p.WaitForExit(2000);
                closed++;
                Log.Warn("ProcessLauncher", $"'{processName}' (PID {pid}) was stuck on a \"Fatal error\" dialog — closed it so the app can start again.");
            }
            catch (Exception ex)
            {
                Log.Debug("ProcessLauncher", $"Could not close stuck '{processName}' (PID {pid}): {ex.Message}");
            }
        }
        return closed;
    }

    private static List<Window> VisibleWindowsOf(int pid)
    {
        var windows = new List<Window>();
        try
        {
            EnumWindows((hWnd, _) =>
            {
                if (IsWindowVisible(hWnd) && GetWindowThreadProcessId(hWnd, out var owner) != 0 && owner == pid)
                {
                    var cls = new StringBuilder(256);
                    GetClassName(hWnd, cls, cls.Capacity);
                    var title = new StringBuilder(256);
                    GetWindowText(hWnd, title, title.Capacity);
                    windows.Add(new Window(cls.ToString(), title.ToString()));
                }
                return true;
            }, IntPtr.Zero);
        }
        catch (Exception ex)
        {
            Log.Debug("ProcessLauncher", $"Enumerating windows of PID {pid} failed: {ex.Message}");
            return new List<Window>();   // can't tell: treat as not stuck
        }
        return windows;
    }

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);
}
