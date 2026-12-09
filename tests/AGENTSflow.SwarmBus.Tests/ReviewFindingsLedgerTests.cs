using AGENTSflow.SwarmBus.Core.Contracts;
using AGENTSflow.SwarmBus.Core.Store;
using AGENTSflow.SwarmBus.Mcp;
using System.Text.Json;
using Xunit;

namespace AGENTSflow.SwarmBus.Tests;

public sealed class ReviewFindingsLedgerTests
{
    [Fact]
    public async Task BusReviewFinding_RecordsMarksFixedAndListsFindings_AcrossMcpDispatcher()
    {
        using var fx = new TempBusFixture();
        var store = fx.CreateStore();

        using var recordArgs = JsonDocument.Parse("""
            {
              "action": "record",
              "workspace_id": "agentsflow",
              "repo": "example/AGENTSflow",
              "issue_number": 85,
              "model_family": "GPT-6.2 Sol",
              "role": "Cross-Family Reviewer",
              "severity": "high",
              "category": "Security",
              "summary": "Verify ledger containment before reading review findings.",
              "status": "open",
              "round": 1
            }
            """);

        var (recordPayload, recordErr) = await SwarmBusToolDispatcher.ExecuteAsync(
            store,
            "bus_review_finding",
            recordArgs.RootElement,
            CancellationToken.None);
        Assert.False(recordErr);

        var recordResult = Assert.IsType<ReviewFindingResult>(recordPayload);
        Assert.True(recordResult.Ok);
        Assert.NotNull(recordResult.Finding);
        Assert.Equal("high", recordResult.Finding!.Severity);
        Assert.Equal("open", recordResult.Finding.Status);

        // Workspace isolation: mark-fixed from another workspace must not modify agentsflow finding
        var wrongWsFix = await store.ReviewFindingAsync(new ReviewFindingRequest(
            Action: "mark-fixed",
            Id: recordResult.Finding.Id,
            WorkspaceId: "civitas"));
        Assert.False(wrongWsFix.Ok);

        using var fixArgs = JsonDocument.Parse($$"""
            {
              "action": "mark-fixed",
              "workspace_id": "agentsflow",
              "id": "{{recordResult.Finding.Id}}"
            }
            """);

        var (fixPayload, fixErr) = await SwarmBusToolDispatcher.ExecuteAsync(
            store,
            "bus_review_finding",
            fixArgs.RootElement,
            CancellationToken.None);
        Assert.False(fixErr);
        var fixResult = Assert.IsType<ReviewFindingResult>(fixPayload);
        Assert.Equal("fixed", fixResult.Finding!.Status);

        using var listArgs = JsonDocument.Parse("""
            {
              "action": "list",
              "workspace_id": "agentsflow",
              "issue_number": 85
            }
            """);

        var (listPayload, listErr) = await SwarmBusToolDispatcher.ExecuteAsync(
            store,
            "bus_review_finding",
            listArgs.RootElement,
            CancellationToken.None);
        Assert.False(listErr);
        var listResult = Assert.IsType<ReviewFindingResult>(listPayload);
        var listed = Assert.Single(listResult.Findings!);
        Assert.Equal("fixed", listed.Status);
    }

    [Fact]
    public async Task BusReviewFinding_CompactsLargeLedgersAndHandlesConcurrentStoreWrites()
    {
        using var fx = new TempBusFixture();
        var storeA = fx.CreateStore();
        var storeB = new SwarmBusStore(storeA.DatabasePath);

        // Exceed CompactTriggerLineCount (1200) across two store instances running concurrently without ThreadPool starvation
        const int WorkerCount = 8;
        const int RecordsPerWorker = 155; // 1,240 records > CompactTriggerLineCount (1,200)
        var workers = Enumerable.Range(0, WorkerCount).Select(worker => Task.Run(() =>
        {
            var targetStore = worker % 2 == 0 ? storeA : storeB;
            for (var n = 0; n < RecordsPerWorker; n++)
            {
                var id = (worker * RecordsPerWorker) + n + 1;
                targetStore.ReviewFinding(new ReviewFindingRequest(
                    Action: "record",
                    Id: $"rf-batch-{id:D4}",
                    Repo: "example/AGENTSflow",
                    IssueNumber: 85,
                    ModelFamily: "Claude Opus 5.5",
                    Severity: "low",
                    Summary: $"Concurrent ledger compaction entry {id:D4}.",
                    Status: "open",
                    Round: 1,
                    WorkspaceId: "agentsflow"));
            }
        }));

        await Task.WhenAll(workers);

        // Verify surviving entries after compaction can be listed and marked fixed on the sibling store instance
        var listed = await storeB.ReviewFindingAsync(new ReviewFindingRequest(
            Action: "list",
            WorkspaceId: "agentsflow",
            IssueNumber: 85));
        Assert.True(listed.Ok);
        Assert.NotNull(listed.Findings);
        Assert.InRange(listed.Findings!.Count, 1, 200);

        var survivingFix = await storeB.ReviewFindingAsync(new ReviewFindingRequest(
            Action: "mark-fixed",
            Id: listed.Findings[0].Id,
            WorkspaceId: "agentsflow"));
        Assert.True(survivingFix.Ok);
        Assert.Equal("fixed", survivingFix.Finding!.Status);

        var ledgerPath = SwarmBusStore.ResolveReviewFindingsLedgerPath(storeA.DatabasePath);
        var lineCount = File.ReadLines(ledgerPath).Count();
        Assert.True(lineCount < 1000, $"Expected compacted ledger < 1000 lines, got {lineCount}.");
    }

    [Fact]
    public void BusReviewFinding_RejectsInvalidSeverityOrStatus()
    {
        using var fx = new TempBusFixture();
        var store = fx.CreateStore();

        Assert.Throws<ArgumentException>(() => store.ReviewFinding(new ReviewFindingRequest(
            Action: "record",
            Repo: "example/AGENTSflow",
            IssueNumber: 85,
            ModelFamily: "GPT-6.2 Sol",
            Severity: "bogus",
            Summary: "Invalid severity must throw instead of inventing a default.",
            WorkspaceId: "agentsflow")));

        Assert.Throws<ArgumentException>(() => store.ReviewFinding(new ReviewFindingRequest(
            Action: "record",
            Repo: "example/AGENTSflow",
            IssueNumber: 85,
            ModelFamily: "GPT-6.2 Sol",
            Severity: "medium",
            Status: "bogus",
            Summary: "Invalid status must throw instead of inventing a default.",
            WorkspaceId: "agentsflow")));
    }
}
