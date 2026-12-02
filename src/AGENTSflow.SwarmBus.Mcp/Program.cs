using System.Text;
using AGENTSflow.SwarmBus.Core.Store;
using AGENTSflow.SwarmBus.Core.Wake;

namespace AGENTSflow.SwarmBus.Mcp;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        Console.InputEncoding = utf8NoBom;
        Console.OutputEncoding = utf8NoBom;

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
        };

        try
        {
            var wakeDispatcher = new CodexWakeDispatcher();
            var store = new SwarmBusStore(
                dbPath: null,
                options: new SwarmBusStoreOptions
                {
                    WakeDispatcher = wakeDispatcher.CreateWakeDelegate()
                });

            var cliIndex = Array.FindIndex(args, static a => string.Equals(a, "--cli", StringComparison.Ordinal));

            // stderr only: stdout must stay pure JSON-RPC in MCP stdio mode.
            await Console.Error.WriteAsync(BuildStartupBanner(store, cliIndex >= 0 ? "cli" : "mcp-stdio")).ConfigureAwait(false);

            if (cliIndex >= 0)
            {
                var cliArgs = args[(cliIndex + 1)..];
                return await CliRunner.RunAsync(store, cliArgs, Console.Out, Console.Error, cts.Token).ConfigureAwait(false);
            }

            return await McpStdioServer.RunAsync(store, Console.In, Console.Out, Console.Error, cts.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await Console.Error.WriteLineAsync($"[agentsflow-swarm-bus-mcp] Fatal startup error: {ex}").ConfigureAwait(false);
            return 1;
        }
    }

    internal static string BuildStartupBanner(SwarmBusStore store, string mode)
    {
        var summary = store.GetStartupSummary();
        var toolCount = SwarmBusToolCatalog.BuildToolDefinitions().Count;
        return string.Join('\n',
            $"[AGENTSflow.SwarmBus] v2.2 ready (mode: {mode})",
            $"  DB     : {summary.DbPath}",
            $"  State  : {summary.Projects} projects | {summary.ActiveSubTasks} active sub-tasks | {summary.ActiveLocks} active locks | {summary.UnreadMessages} unread messages",
            $"  Tools  : {toolCount} MCP tools registered (incl. bus_subtasks, bus_project_sync, bus_sessions, bus_ideas)") + "\n";
    }
}
