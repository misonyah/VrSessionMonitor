#if INCLUDE_PROC_THAW_MCP
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;
using VrSessionMonitor.Modules.Suspend;

namespace VrSessionMonitor.Modules.Mcp;

/// <summary>Hosts the proc-thaw MCP server over stdio. Entered from <c>VrSessionMonitor.exe --mcp</c>
/// (see <c>Program.Main</c>), as an independent process that never starts the tray and takes no
/// single-instance mutex, so it runs alongside a live tray — including the one that froze things.
///
/// stdout carries the MCP JSON-RPC stream; any stray stdout write corrupts the protocol, so console
/// logging is pinned to stderr.</summary>
public static class McpServerHost
{
    public static async Task RunAsync(string[] args)
    {
        var builder = Host.CreateApplicationBuilder(args);

        builder.Logging.AddConsole(options => options.LogToStandardErrorThreshold = LogLevel.Trace);

        builder.Services.AddSingleton<IProcessSuspender, ProcessSuspender>();
        builder.Services.AddSingleton<IProcessInventory, ProcessInventory>();
        builder.Services.AddSingleton<ProcThawService>();

        builder.Services
            .AddMcpServer()
            .WithStdioServerTransport()
            .WithToolsFromAssembly();

        await builder.Build().RunAsync();
    }
}
#endif
