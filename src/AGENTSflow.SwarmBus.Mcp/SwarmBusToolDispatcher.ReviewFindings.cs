using System.Text.Json;
using AGENTSflow.SwarmBus.Core.Contracts;
using AGENTSflow.SwarmBus.Core.Store;

namespace AGENTSflow.SwarmBus.Mcp;

internal static partial class SwarmBusToolDispatcher
{
    private static async Task<(object Payload, bool IsError)> ExecuteReviewFindingAsync(
        SwarmBusStore store,
        JsonElement args,
        CancellationToken ct)
    {
        var request = new ReviewFindingRequest(
            Action: GetString(args, "action") ?? "record",
            Id: GetString(args, "id"),
            Repo: GetString(args, "repo"),
            IssueNumber: GetOptionalInt32(args, "issue_number", "issueNumber", "issue"),
            ModelFamily: GetString(args, "model_family", "modelFamily", "model"),
            Role: GetString(args, "role"),
            Severity: GetString(args, "severity"),
            Category: GetString(args, "category"),
            Summary: GetString(args, "summary"),
            Status: GetString(args, "status"),
            Round: GetOptionalInt32(args, "round"),
            WorkspaceId: GetString(args, "workspace_id", "workspaceId"));

        var result = await store.ReviewFindingAsync(request, ct).ConfigureAwait(false);
        return (result, !result.Ok);
    }
}
