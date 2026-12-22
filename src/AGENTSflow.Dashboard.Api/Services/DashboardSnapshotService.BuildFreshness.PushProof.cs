namespace AGENTSflow.Dashboard.Api.Services;

public sealed partial class DashboardSnapshotService
{
    /// <summary>
    /// Walks back over the newest consecutive <c>update by push</c> reflog entries. They count only on top of a tip that
    /// was already seen from the canonical remote, because a push entry alone cannot disprove external URL rewrites.
    /// </summary>
    private bool IsPushedOnTopOfVerifiedTip(
        string commonGitDir,
        string fullRefName,
        string refLogContent,
        string oid,
        IReadOnlyDictionary<string, List<string>> fetchHeadUrlsBySha)
    {
        var verifiedOid = TryGetVerifiedTrackingTip(commonGitDir, fullRefName, out var prior) ? prior.Oid : null;
        var expectedOid = oid;
        var lines = refLogContent.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        for (var i = lines.Length - 1; i >= 0; i--)
        {
            var tabIdx = lines[i].IndexOf('\t', StringComparison.Ordinal);
            var parts = tabIdx >= 0 ? lines[i][..tabIdx].Split(' ', StringSplitOptions.RemoveEmptyEntries) : [];
            if (parts.Length < 4 ||
                !string.Equals(lines[i][(tabIdx + 1)..].Trim(), "update by push", StringComparison.Ordinal) ||
                !string.Equals(NormalizeCommitSha(parts[1]), expectedOid, StringComparison.OrdinalIgnoreCase) ||
                NormalizeCommitSha(parts[0]) is not { } previousOid)
            {
                return false;
            }

            if (string.Equals(verifiedOid, expectedOid, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(verifiedOid, previousOid, StringComparison.OrdinalIgnoreCase) ||
                (fetchHeadUrlsBySha.TryGetValue(previousOid, out var urls) && urls.Any(IsCanonicalAgentsFlowRemoteUrl)))
            {
                return true;
            }

            expectedOid = previousOid;
        }

        return false;
    }
}
