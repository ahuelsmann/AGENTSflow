using System.Globalization;
using System.Text.Json;
using AGENTSflow.SwarmBus.Core.Store;

namespace AGENTSflow.SwarmBus.Mcp;

internal static partial class CliRunner
{
    private static async Task<int> RunPruneAsync(
        SwarmBusStore store,
        Dictionary<string, List<string>> flags,
        TextWriter output,
        CancellationToken cancellationToken)
    {
        var messagesMaxBytes = ParseOptionalInt64Flag(flags, "messages-max-bytes", "messages_max_bytes");
        var flowDeckMaxBytes = ParseOptionalInt64Flag(
            flags,
            "flowdeck-max-bytes",
            "flowdeck_max_bytes",
            "flowdeck-history-max-bytes",
            "flowdeck_history_max_bytes");
        var incrementalVacuum = ParseOptionalBoolFlag(flags, "incremental-vacuum", "incremental_vacuum");

        var report = await store.PruneToByteBudgetAsync(
            messagesMaxBytes,
            flowDeckMaxBytes,
            incrementalVacuum,
            cancellationToken).ConfigureAwait(false);

        var json = JsonSerializer.Serialize(
            new
            {
                ok = report.Ok,
                databasePath = store.DatabasePath,
                schemaVersion = await store.GetSchemaVersionAsync(cancellationToken).ConfigureAwait(false),
                prunedMessages = report.PrunedMessages,
                prunedTurns = report.PrunedTurns,
                prunedEvents = report.PrunedEvents,
                remainingMessageBytes = report.RemainingMessageBytes,
                remainingFlowDeckBytes = report.RemainingFlowDeckBytes,
                messagesMaxBytes = report.MessagesMaxBytes,
                flowDeckHistoryMaxBytes = report.FlowDeckHistoryMaxBytes,
                incrementalVacuumRan = report.IncrementalVacuumRan,
                vacuumStatus = report.VacuumStatus
            },
            SwarmBusToolDispatcher.IndentedJsonOptions);

        await output.WriteLineAsync(json.AsMemory(), cancellationToken).ConfigureAwait(false);
        await output.FlushAsync(cancellationToken).ConfigureAwait(false);
        return report.Ok ? 0 : 2;
    }

    private static long? ParseOptionalInt64Flag(Dictionary<string, List<string>> flags, params string[] keys)
    {
        var raw = GetSingle(flags, keys);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        if (!long.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) || parsed < 0)
        {
            throw new ArgumentException($"Invalid non-negative integer value '{raw}' for '--{keys[0]}'.");
        }

        return parsed;
    }

    private static bool? ParseOptionalBoolFlag(Dictionary<string, List<string>> flags, params string[] keys)
    {
        var raw = GetSingle(flags, keys);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        if (!bool.TryParse(raw.Trim(), out var parsed))
        {
            throw new ArgumentException($"Invalid boolean value '{raw}' for '--{keys[0]}'.");
        }

        return parsed;
    }
}
