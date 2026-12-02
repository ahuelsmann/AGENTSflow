using System.Diagnostics.CodeAnalysis;

[assembly: SuppressMessage(
    "Reliability",
    "CA2016:Forward the 'CancellationToken' parameter to methods",
    Justification = "SemaphoreSlim.Wait(0) is a non-blocking immediate concurrency slot probe; loop cancellation is handled on stdio reads and responses.",
    Scope = "member",
    Target = "~M:AGENTSflow.SwarmBus.Mcp.McpStdioServer.RunAsync(AGENTSflow.SwarmBus.Core.Store.SwarmBusStore,System.IO.TextReader,System.IO.TextWriter,System.IO.TextWriter,System.Threading.CancellationToken)~System.Threading.Tasks.Task{System.Int32}")]
