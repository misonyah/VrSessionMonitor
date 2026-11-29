#if INCLUDE_PROC_THAW_MCP
using System.ComponentModel;
using ModelContextProtocol.Server;

namespace VrSessionMonitor.Modules.Mcp;

/// <summary>MCP tool surface — a thin pass-through to <see cref="ProcThawService"/>. Every mutating
/// tool takes an <c>int pid</c>; <c>find_by_name</c> only lists candidates, so there is no
/// blanket-by-image-name path. The service is supplied by DI.</summary>
[McpServerToolType]
public static class ProcThawTools
{
    [McpServerTool(Name = "list_suspended")]
    [Description("List running processes that have suspended threads — frozen or partly frozen, e.g. an app VrSessionMonitor's session-suspend left frozen. Returns pid, name, suspendedThreads, totalThreads, responding, windowTitle and fullySuspended, most-suspended first. Read-only.")]
    public static IReadOnlyList<SuspendedProcessInfo> ListSuspended(ProcThawService service)
        => service.ListSuspended();

    [McpServerTool(Name = "resume")]
    [Description("Resume (unfreeze) a single process BY PID. Use this to recover an app VrSessionMonitor froze — e.g. a Unity editor with all threads suspended and responding=false. Validates the PID exists and fails soft otherwise; returns the state read back after the action (expect suspendedThreads=0 and responding=true on success).")]
    public static ThawActionResult Resume(
        ProcThawService service,
        [Description("The exact process id to resume. A PID, never an image name — get one from list_suspended or find_by_name.")] int pid)
        => service.Resume(pid);

    [McpServerTool(Name = "suspend")]
    [Description("Suspend (freeze) a single process BY PID. Validates the PID exists and fails soft otherwise; returns the state read back after the action.")]
    public static ThawActionResult Suspend(
        ProcThawService service,
        [Description("The exact process id to suspend. A PID, never an image name.")] int pid)
        => service.Suspend(pid);

    [McpServerTool(Name = "find_by_name")]
    [Description("Resolve a process image name (e.g. \"Unity\") to the candidate PIDs running under it, each with its suspend state and window title, so you can pick the right one. This NEVER suspends or resumes anything — act on a PID from the result with resume/suspend.")]
    public static IReadOnlyList<ProcessCandidate> FindByName(
        ProcThawService service,
        [Description("Process image name without the .exe suffix, e.g. \"Unity\", \"blender\". Case-insensitive.")] string name)
        => service.FindByName(name);
}
#endif
