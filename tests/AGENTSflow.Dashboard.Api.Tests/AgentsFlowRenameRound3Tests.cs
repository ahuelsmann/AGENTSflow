using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Providers;
using Xunit;
using static AGENTSflow.Dashboard.Api.Tests.PipelineAndWorktreeProviderTests;

namespace AGENTSflow.Dashboard.Api.Tests;

/// <summary>
/// AGENTSflow #69 Round 3: configured-board PR statuses are keyed by repository + PR number, so a same-number PR of
/// another repository on the shared board never supplies the status, and an unrelated inline board never overrides it.
/// </summary>
public sealed class AgentsFlowRenameRound3Tests
{
    private static DashboardOptions CreateOptions() => new()
    {
        GitHubRepository = "ahuelsmann/MOBAflow",
        GitHubProjectOwner = "ahuelsmann",
        GitHubProjectNumber = 1
    };

    [Theory]
    [InlineData("ahuelsmann/MOBAflow", 501, "ahuelsmann/mobaflow#501")]
    [InlineData(" ahuelsmann/MOBAdev ", 69, "ahuelsmann/agentsflow#69")]
    [InlineData("ahuelsmann/AGENTSflow", 69, "ahuelsmann/agentsflow#69")]
    [InlineData(null, 1, null)]
    [InlineData("", 1, null)]
    [InlineData("not-a-slug", 1, null)]
    [InlineData("ahuelsmann/MOBAflow", 0, null)]
    public void BuildPrStatusKey_NormalizesRepositoryAndFailsClosed(string? repository, int number, string? expected)
    {
        Assert.Equal(expected, PipelineProvider.BuildPrStatusKey(repository, number));
    }

    [Fact]
    public async Task ConfiguredBoard_SameNumberPrFromOtherRepository_DoesNotSupplyStatus()
    {
        var board = BuildBoardJson(
            BoardPr(501, "ahuelsmann/MONEYflow", "Done", includeRepositoryField: true));

        var result = await RunPipelineAsync(board, inlineBoards: """{ "title": "MOBAflow Kanban", "status": { "name": "In progress" } }""");

        var pr = Assert.Single(result.PullRequests, p => p.Number == 501);
        Assert.Equal("In progress", pr.ProjectStatus);
    }

    [Fact]
    public async Task ConfiguredBoard_WithoutRepositoryIdentity_IsIgnored()
    {
        var board = BuildBoardJson("""
            {
              "fieldValues": { "nodes": [ { "name": "Done", "field": { "name": "Status" } } ] },
              "content": { "__typename": "PullRequest", "number": 501, "title": "anonymous", "state": "OPEN", "isDraft": false }
            }
            """);

        var result = await RunPipelineAsync(board, inlineBoards: null);

        Assert.Null(Assert.Single(result.PullRequests, p => p.Number == 501).ProjectStatus);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ConfiguredBoard_OwnRepositoryStatusWinsOverForeignSameNumberAndUnrelatedInlineBoard(bool foreignFirst)
    {
        var own = BoardPr(501, "ahuelsmann/MOBAflow", "In review", includeRepositoryField: false);
        var foreign = BoardPr(501, "ahuelsmann/MONEYflow", "Done", includeRepositoryField: true);
        var board = foreignFirst ? BuildBoardJson(foreign, own) : BuildBoardJson(own, foreign);

        var result = await RunPipelineAsync(board, inlineBoards: """{ "title": "Unrelated Board", "status": { "name": "Ready" } }""");

        Assert.Equal("In review", Assert.Single(result.PullRequests, p => p.Number == 501).ProjectStatus);
    }

    private static string BoardPr(int number, string repository, string status, bool includeRepositoryField)
    {
        var repositoryField = includeRepositoryField
            ? $$""", "repository": { "nameWithOwner": "{{repository}}" }"""
            : string.Empty;
        return $$"""
            {
              "fieldValues": { "nodes": [ { "name": "{{status}}", "field": { "name": "Status" } } ] },
              "content": {
                "__typename": "PullRequest",
                "number": {{number}},
                "title": "PR {{number}} in {{repository}}",
                "url": "https://github.com/{{repository}}/pull/{{number}}",
                "state": "OPEN",
                "isDraft": false,
                "updatedAt": "2026-11-29T10:00:00Z"{{repositoryField}}
              }
            }
            """;
    }

    private static string BuildBoardJson(params string[] nodes) => $$"""
        { "data": { "user": { "projectV2": { "items": { "nodes": [ {{string.Join(",", nodes)}} ] } } } } }
        """;

    private static async Task<AGENTSflow.Dashboard.Api.Contracts.PipelineResponse> RunPipelineAsync(string graphQlJson, string? inlineBoards)
    {
        var projectItems = inlineBoards is null ? string.Empty : $$""", "projectItems": [ {{inlineBoards}} ]""";
        var openPrJson = $$"""
            [
              {
                "number": 501,
                "title": "feat: same-number PR",
                "url": "https://github.com/ahuelsmann/MOBAflow/pull/501",
                "headRefName": "feat/501",
                "isDraft": false,
                "mergeStateStatus": "CLEAN",
                "reviewDecision": "",
                "autoMergeRequest": null,
                "updatedAt": "2026-11-29T10:00:00Z",
                "body": "",
                "statusCheckRollup": [],
                "comments": [],
                "closingIssuesReferences": []{{projectItems}}
              }
            ]
            """;

        var runner = new FakeCommandRunner((fileName, args) =>
        {
            if (fileName == "gh" && args.Contains("pr") && args.Contains("open"))
            {
                return new CommandResult(0, openPrJson, string.Empty);
            }

            if (fileName == "gh" && args.Contains("pr") && args.Contains("merged"))
            {
                return new CommandResult(0, "[]", string.Empty);
            }

            if (fileName == "gh" && args.Contains("issue"))
            {
                return new CommandResult(0, "[]", string.Empty);
            }

            if (fileName == "gh" && args.Contains("graphql"))
            {
                return new CommandResult(0, graphQlJson, string.Empty);
            }

            return new CommandResult(1, string.Empty, "unexpected");
        });

        var provider = new PipelineProvider(runner);
        var result = await provider.GetPipelineAsync(CreateOptions(), CancellationToken.None);
        Assert.True(result.ProjectBoardAvailable);
        return result;
    }
}
