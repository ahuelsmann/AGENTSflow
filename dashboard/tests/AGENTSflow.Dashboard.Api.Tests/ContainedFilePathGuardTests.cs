using System.Diagnostics;
using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Providers;
using AGENTSflow.Dashboard.Api.Security;
using Xunit;

namespace AGENTSflow.Dashboard.Api.Tests;

/// <summary>
/// Covers <see cref="PathWhitelistGuard.IsAllowedContainedFilePath"/> and its enforcement in
/// <see cref="ConfigDocsProvider"/> (#71 RF-01: containment, size bound, symlink/junction rejection on the root's
/// ancestors, the root and every segment, directory guards before enumeration, opened-handle verification and the
/// streaming byte cap).
/// </summary>
public sealed class ContainedFilePathGuardTests
{
    [Fact]
    public void IsAllowedContainedFilePath_AllowsRegularMarkdownInsideRoot()
    {
        using var fx = new TempDashboardFixture();
        var docsDir = Path.Combine(fx.AgentsFlowPath, "docs");
        Directory.CreateDirectory(docsDir);
        var doc = Path.Combine(docsDir, "guide.md");
        File.WriteAllText(doc, "# Guide\n");

        Assert.True(PathWhitelistGuard.IsAllowedContainedFilePath(doc, fx.AgentsFlowPath));
        Assert.True(PathWhitelistGuard.IsAllowedContainedFilePath(doc, fx.AgentsFlowPath + Path.DirectorySeparatorChar));
        Assert.True(PathWhitelistGuard.IsAllowedContainedFilePath(Path.Combine(fx.AgentsFlowPath, "docs", ".", "guide.md"), fx.AgentsFlowPath));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("docs\0guide.md")]
    public void IsAllowedContainedFilePath_RejectsNullEmptyAndNulFilePaths(string? filePath)
    {
        using var fx = new TempDashboardFixture();
        var candidate = filePath is null || string.IsNullOrWhiteSpace(filePath) ? filePath : Path.Combine(fx.AgentsFlowPath, filePath);

        Assert.False(PathWhitelistGuard.IsAllowedContainedFilePath(candidate, fx.AgentsFlowPath));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void IsAllowedContainedFilePath_RejectsMissingRoot(string? root)
    {
        using var fx = new TempDashboardFixture();
        var doc = Path.Combine(fx.AgentsFlowPath, "manifest.md");
        File.WriteAllText(doc, "# Manifest\n");

        Assert.False(PathWhitelistGuard.IsAllowedContainedFilePath(doc, root));
        Assert.False(PathWhitelistGuard.IsAllowedContainedFilePath(doc, fx.AgentsFlowPath + "\0"));
        Assert.False(PathWhitelistGuard.IsAllowedContainedFilePath(doc, Path.Combine(fx.RootPath, "does-not-exist")));
    }

    [Fact]
    public void IsAllowedContainedFilePath_RejectsTraversalSiblingPrefixAndRootItself()
    {
        using var fx = new TempDashboardFixture();
        var outside = Path.Combine(fx.RootPath, "outside.md");
        File.WriteAllText(outside, "# Outside\n");

        // Sibling directory sharing the root's name as a prefix ("AGENTSflow-evil") must not count as contained.
        var siblingDir = fx.AgentsFlowPath + "-evil";
        Directory.CreateDirectory(siblingDir);
        var siblingDoc = Path.Combine(siblingDir, "doc.md");
        File.WriteAllText(siblingDoc, "# Sibling\n");

        Assert.False(PathWhitelistGuard.IsAllowedContainedFilePath(Path.Combine(fx.AgentsFlowPath, "..", "outside.md"), fx.AgentsFlowPath));
        Assert.False(PathWhitelistGuard.IsAllowedContainedFilePath(outside, fx.AgentsFlowPath));
        Assert.False(PathWhitelistGuard.IsAllowedContainedFilePath(siblingDoc, fx.AgentsFlowPath));
        Assert.False(PathWhitelistGuard.IsAllowedContainedFilePath(fx.AgentsFlowPath, fx.AgentsFlowPath));
    }

    [Fact]
    public void IsAllowedContainedFilePath_RejectsMissingFilesDirectoriesAndCredentialNames()
    {
        using var fx = new TempDashboardFixture();
        var subDir = Path.Combine(fx.AgentsFlowPath, "docs");
        Directory.CreateDirectory(subDir);
        var env = Path.Combine(fx.AgentsFlowPath, ".env");
        File.WriteAllText(env, "SECRET=1\n");
        var tokenJson = Path.Combine(fx.AgentsFlowPath, "oauth_token.json");
        File.WriteAllText(tokenJson, "{}");

        Assert.False(PathWhitelistGuard.IsAllowedContainedFilePath(Path.Combine(fx.AgentsFlowPath, "missing.md"), fx.AgentsFlowPath));
        Assert.False(PathWhitelistGuard.IsAllowedContainedFilePath(subDir, fx.AgentsFlowPath));
        Assert.False(PathWhitelistGuard.IsAllowedContainedFilePath(env, fx.AgentsFlowPath));
        Assert.False(PathWhitelistGuard.IsAllowedContainedFilePath(tokenJson, fx.AgentsFlowPath));
    }

    [Fact]
    public void IsAllowedContainedFilePath_EnforcesMaxBytes()
    {
        using var fx = new TempDashboardFixture();
        var doc = Path.Combine(fx.AgentsFlowPath, "big.md");
        File.WriteAllBytes(doc, new byte[1025]);

        Assert.True(PathWhitelistGuard.IsAllowedContainedFilePath(doc, fx.AgentsFlowPath, maxBytes: 1025));
        Assert.False(PathWhitelistGuard.IsAllowedContainedFilePath(doc, fx.AgentsFlowPath, maxBytes: 1024));
        Assert.False(PathWhitelistGuard.IsAllowedContainedFilePath(doc, fx.AgentsFlowPath, maxBytes: -1));

        var huge = Path.Combine(fx.AgentsFlowPath, "huge.md");
        using (var stream = File.Create(huge))
        {
            stream.SetLength(PathWhitelistGuard.DefaultMaxContainedFileBytes + 1);
        }

        Assert.False(PathWhitelistGuard.IsAllowedContainedFilePath(huge, fx.AgentsFlowPath));
    }

    [Fact]
    public void IsAllowedContainedFilePath_RejectsJunctionOrSymlinkDirectorySegment()
    {
        using var fx = new TempDashboardFixture();
        var outsideDir = Path.Combine(fx.RootPath, "outside-target");
        Directory.CreateDirectory(outsideDir);
        File.WriteAllText(Path.Combine(outsideDir, "leak.md"), "# Leak\n");

        var linkDir = Path.Combine(fx.AgentsFlowPath, "docs");
        if (!LinkTestHelper.CreateDirectoryLinkOrRequireOnWindows(linkDir, outsideDir))
        {
            return; // Non-Windows platform cannot create directory links in this environment.
        }

        Assert.False(PathWhitelistGuard.IsAllowedContainedFilePath(Path.Combine(linkDir, "leak.md"), fx.AgentsFlowPath));

        // A link deeper in the chain is rejected as well.
        var nestedParent = Path.Combine(fx.AgentsFlowPath, "skills");
        Directory.CreateDirectory(nestedParent);
        var nestedLink = Path.Combine(nestedParent, "evil");
        Assert.True(LinkTestHelper.CreateDirectoryLinkOrRequireOnWindows(nestedLink, outsideDir));
        Assert.False(PathWhitelistGuard.IsAllowedContainedFilePath(Path.Combine(nestedLink, "leak.md"), fx.AgentsFlowPath));
    }

    [Fact]
    public void IsAllowedContainedFilePath_RejectsReparsePointRoot()
    {
        using var fx = new TempDashboardFixture();
        File.WriteAllText(Path.Combine(fx.AgentsFlowPath, "manifest.md"), "# Manifest\n");
        var linkedRoot = Path.Combine(fx.RootPath, "linked-root");
        if (!LinkTestHelper.CreateDirectoryLinkOrRequireOnWindows(linkedRoot, fx.AgentsFlowPath))
        {
            return;
        }

        Assert.False(PathWhitelistGuard.IsAllowedContainedFilePath(Path.Combine(linkedRoot, "manifest.md"), linkedRoot));
        Assert.False(PathWhitelistGuard.IsAllowedContainedDirectoryPath(linkedRoot, linkedRoot));
    }

    [Fact]
    public void ContainedPathGuards_RejectJunctionOnAncestorAboveRoot()
    {
        using var fx = new TempDashboardFixture();
        var realRepo = Path.Combine(fx.RootPath, "real_parent", "repo");
        var realDocs = Path.Combine(realRepo, "docs");
        Directory.CreateDirectory(realDocs);
        File.WriteAllText(Path.Combine(realRepo, "README.md"), "# Readme\n");

        // Control: the real (link-free) chain is accepted, so the rejection below is caused by the ancestor link.
        Assert.True(PathWhitelistGuard.IsAllowedContainedFilePath(Path.Combine(realRepo, "README.md"), realRepo));
        Assert.True(PathWhitelistGuard.IsAllowedContainedDirectoryPath(realDocs, realRepo));

        var junctionParent = Path.Combine(fx.RootPath, "junction_parent");
        if (!LinkTestHelper.CreateDirectoryLinkOrRequireOnWindows(junctionParent, Path.Combine(fx.RootPath, "real_parent")))
        {
            return;
        }

        var linkedRepo = Path.Combine(junctionParent, "repo");
        Assert.True(File.Exists(Path.Combine(linkedRepo, "README.md")));
        Assert.False(PathWhitelistGuard.IsAllowedContainedFilePath(Path.Combine(linkedRepo, "README.md"), linkedRepo));
        Assert.False(PathWhitelistGuard.IsAllowedContainedDirectoryPath(Path.Combine(linkedRepo, "docs"), linkedRepo));
        Assert.False(PathWhitelistGuard.IsAllowedContainedDirectoryPath(linkedRepo, linkedRepo));
    }

    [Fact]
    public void IsAllowedContainedDirectoryPath_AcceptsRealDirectoriesAndRejectsOutsideOrLinkedOnes()
    {
        using var fx = new TempDashboardFixture();
        var docs = Path.Combine(fx.AgentsFlowPath, "docs");
        Directory.CreateDirectory(docs);
        var outside = Path.Combine(fx.RootPath, "outside-dir");
        Directory.CreateDirectory(outside);

        Assert.True(PathWhitelistGuard.IsAllowedContainedDirectoryPath(docs, fx.AgentsFlowPath));
        Assert.True(PathWhitelistGuard.IsAllowedContainedDirectoryPath(fx.AgentsFlowPath, fx.AgentsFlowPath));
        Assert.False(PathWhitelistGuard.IsAllowedContainedDirectoryPath(null, fx.AgentsFlowPath));
        Assert.False(PathWhitelistGuard.IsAllowedContainedDirectoryPath(docs, null));
        Assert.False(PathWhitelistGuard.IsAllowedContainedDirectoryPath(docs + "\0", fx.AgentsFlowPath));
        Assert.False(PathWhitelistGuard.IsAllowedContainedDirectoryPath(outside, fx.AgentsFlowPath));
        Assert.False(PathWhitelistGuard.IsAllowedContainedDirectoryPath(fx.AgentsFlowPath + "-evil", fx.AgentsFlowPath));
        Assert.False(PathWhitelistGuard.IsAllowedContainedDirectoryPath(Path.Combine(fx.AgentsFlowPath, "missing"), fx.AgentsFlowPath));

        var skills = Path.Combine(fx.AgentsFlowPath, "skills");
        Directory.CreateDirectory(skills);
        var skillLink = Path.Combine(skills, "evil");
        if (!LinkTestHelper.CreateDirectoryLinkOrRequireOnWindows(skillLink, outside))
        {
            return;
        }

        Assert.True(PathWhitelistGuard.IsAllowedContainedDirectoryPath(skills, fx.AgentsFlowPath));
        Assert.False(PathWhitelistGuard.IsAllowedContainedDirectoryPath(skillLink, fx.AgentsFlowPath));
        Assert.False(PathWhitelistGuard.IsAllowedContainedDirectoryPath(Path.Combine(skillLink, "nested"), fx.AgentsFlowPath));
    }

    [Fact]
    public void IsOpenedFileHandleContained_VerifiesTheOpenedHandleNotThePathString()
    {
        using var fx = new TempDashboardFixture();
        var inside = Path.Combine(fx.AgentsFlowPath, "inside.md");
        File.WriteAllText(inside, "# Inside\n");
        var outsideDir = Path.Combine(fx.RootPath, "outside-target");
        Directory.CreateDirectory(outsideDir);
        var outsideFile = Path.Combine(outsideDir, "leak.md");
        File.WriteAllText(outsideFile, "# Leak\n");

        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux())
        {
            using var unsupported = new FileStream(inside, FileMode.Open, FileAccess.Read, FileShare.Read);
            Assert.False(PathWhitelistGuard.IsOpenedFileHandleContained(unsupported.SafeFileHandle, fx.AgentsFlowPath));
            return;
        }

        using (var insideStream = new FileStream(inside, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.True(PathWhitelistGuard.IsOpenedFileHandleContained(insideStream.SafeFileHandle, fx.AgentsFlowPath));
            Assert.False(PathWhitelistGuard.IsOpenedFileHandleContained(insideStream.SafeFileHandle, null));
            Assert.False(PathWhitelistGuard.IsOpenedFileHandleContained(insideStream.SafeFileHandle, fx.AgentsFlowPath + "-evil"));
        }

        using (var outsideStream = new FileStream(outsideFile, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.False(PathWhitelistGuard.IsOpenedFileHandleContained(outsideStream.SafeFileHandle, fx.AgentsFlowPath));
        }

        Assert.False(PathWhitelistGuard.IsOpenedFileHandleContained(null, fx.AgentsFlowPath));

        // A path that LOOKS contained but was swapped for a junction resolves (via the handle) outside the root.
        var swappedDir = Path.Combine(fx.AgentsFlowPath, "docs");
        if (!LinkTestHelper.CreateDirectoryLinkOrRequireOnWindows(swappedDir, outsideDir))
        {
            return;
        }

        using var swappedStream = new FileStream(Path.Combine(swappedDir, "leak.md"), FileMode.Open, FileAccess.Read, FileShare.Read);
        Assert.False(PathWhitelistGuard.IsOpenedFileHandleContained(swappedStream.SafeFileHandle, fx.AgentsFlowPath));

        // A junctioned root (or root under a junctioned ancestor) is also rejected even if both resolve to the same target.
        var linkedRoot = Path.Combine(fx.RootPath, "linked-root");
        Assert.True(LinkTestHelper.CreateDirectoryLinkOrRequireOnWindows(linkedRoot, outsideDir));
        using var linkedRootStream = new FileStream(Path.Combine(linkedRoot, "leak.md"), FileMode.Open, FileAccess.Read, FileShare.Read);
        Assert.False(PathWhitelistGuard.IsOpenedFileHandleContained(linkedRootStream.SafeFileHandle, linkedRoot));
    }

    [Fact]
    public void ReadBoundedUtf8_EnforcesByteCapDuringReadEvenWhenLengthLies()
    {
        // A stream that reports Length == 0 but keeps yielding bytes (post-open growth) is cut off at maxBytes + 1.
        using var growing = new GrowingStream();
        Assert.Null(ConfigDocsProvider.ReadBoundedUtf8(growing, 1024));
        Assert.Equal(1025, growing.BytesServed);

        // Exactly at the cap: served; one byte over: rejected.
        Assert.Equal(new string('a', 1024), ConfigDocsProvider.ReadBoundedUtf8(new MemoryStream(Enumerable.Repeat((byte)'a', 1024).ToArray()), 1024));
        Assert.Null(ConfigDocsProvider.ReadBoundedUtf8(new MemoryStream(Enumerable.Repeat((byte)'a', 1025).ToArray()), 1024));
        Assert.Equal(string.Empty, ConfigDocsProvider.ReadBoundedUtf8(new MemoryStream(), 1024));
        Assert.Null(ConfigDocsProvider.ReadBoundedUtf8(new MemoryStream([1]), -1));

        // UTF-8 BOM is stripped; multi-byte characters decode correctly.
        byte[] withBom = [0xEF, 0xBB, 0xBF, .. "# Grüße\n"u8.ToArray()];
        Assert.Equal("# Grüße\n", ConfigDocsProvider.ReadBoundedUtf8(new MemoryStream(withBom), 1024));
    }

    [Fact]
    public async Task ConfigDocsProvider_SkipsJunctionedDocsDirectoryBeforeEnumeration()
    {
        using var fx = new TempDashboardFixture();
        await File.WriteAllTextAsync(Path.Combine(fx.AgentsFlowPath, "manifest.md"), "# Manifest\n");
        var outsideDocs = Path.Combine(fx.RootPath, "outside-docs");
        Directory.CreateDirectory(outsideDocs);
        await File.WriteAllTextAsync(Path.Combine(outsideDocs, "leak.md"), "# Leak\n");
        var docsLink = Path.Combine(fx.AgentsFlowPath, "docs");
        if (!LinkTestHelper.CreateDirectoryLinkOrRequireOnWindows(docsLink, outsideDocs))
        {
            return;
        }

        Assert.False(PathWhitelistGuard.IsAllowedContainedDirectoryPath(docsLink, fx.AgentsFlowPath));

        var provider = new ConfigDocsProvider();
        var paths = new ResolvedDashboardPaths(
            fx.AgentsFlowPath, fx.MobaFlowPath, fx.ClaudeHomePath, fx.CodexHomePath,
            fx.AntigravityHomePath, fx.GeminiConfigPath, string.Empty);
        var catalog = await provider.GetCatalogAsync(paths, "agentsflow", CancellationToken.None);

        Assert.Contains(catalog.Files, f => f.RelativePath == "manifest.md");
        Assert.DoesNotContain(catalog.Files, f => f.RelativePath.StartsWith("docs/", StringComparison.Ordinal));
        Assert.Null(await provider.GetDocumentContentAsync(paths, "agentsflow", "docs/leak.md", CancellationToken.None));
    }

    private sealed class GrowingStream : Stream
    {
        public long BytesServed { get; private set; }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => 0;
        public override long Position { get => BytesServed; set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            Array.Fill(buffer, (byte)'x', offset, count);
            BytesServed += count;
            return count;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public void IsAllowedContainedFilePath_RejectsSymlinkFile()
    {
        using var fx = new TempDashboardFixture();
        var outsideFile = Path.Combine(fx.RootPath, "outside-secret.md");
        File.WriteAllText(outsideFile, "# Outside\n");
        var link = Path.Combine(fx.AgentsFlowPath, "manifest.md");
        if (!LinkTestHelper.TryCreateFileSymlink(link, outsideFile))
        {
            return; // Unprivileged Windows sessions without Developer Mode cannot create file symlinks.
        }

        Assert.False(PathWhitelistGuard.IsAllowedContainedFilePath(link, fx.AgentsFlowPath));
    }

    [Fact]
    public async Task ConfigDocsProvider_ServesNormalMarkdownButRejectsOversizedAndLinkedDocs()
    {
        using var fx = new TempDashboardFixture();
        await File.WriteAllTextAsync(Path.Combine(fx.AgentsFlowPath, "manifest.md"), "# Manifest\n");
        var docsDir = Path.Combine(fx.AgentsFlowPath, "docs");
        Directory.CreateDirectory(docsDir);
        await File.WriteAllTextAsync(Path.Combine(docsDir, "normal.md"), "# Normal\n");
        await using (var stream = File.Create(Path.Combine(docsDir, "oversized.md")))
        {
            stream.SetLength(PathWhitelistGuard.DefaultMaxContainedFileBytes + 1);
        }

        // Skill directory junctioned to a folder outside the repository root.
        var outsideSkill = Path.Combine(fx.RootPath, "outside-skill");
        Directory.CreateDirectory(outsideSkill);
        await File.WriteAllTextAsync(Path.Combine(outsideSkill, "SKILL.md"), "# Exfiltrated\n");
        var skillsDir = Path.Combine(fx.AgentsFlowPath, "skills");
        Directory.CreateDirectory(skillsDir);
        var skillLinkCreated = LinkTestHelper.CreateDirectoryLinkOrRequireOnWindows(Path.Combine(skillsDir, "evil"), outsideSkill);

        // Agents directory itself junctioned outside the root.
        var outsideAgents = Path.Combine(fx.RootPath, "outside-agents");
        Directory.CreateDirectory(outsideAgents);
        await File.WriteAllTextAsync(Path.Combine(outsideAgents, "leak.md"), "# Leak\n");
        var claudeDir = Path.Combine(fx.AgentsFlowPath, "agents", "claude");
        Directory.CreateDirectory(claudeDir);
        var agentsLinkCreated = LinkTestHelper.CreateDirectoryLinkOrRequireOnWindows(Path.Combine(claudeDir, "agents"), outsideAgents);

        var provider = new ConfigDocsProvider();
        var paths = new ResolvedDashboardPaths(
            fx.AgentsFlowPath, fx.MobaFlowPath, fx.ClaudeHomePath, fx.CodexHomePath,
            fx.AntigravityHomePath, fx.GeminiConfigPath, string.Empty);

        var catalog = await provider.GetCatalogAsync(paths, "agentsflow", CancellationToken.None);
        Assert.Contains(catalog.Files, f => f.RelativePath == "manifest.md");
        Assert.Contains(catalog.Files, f => f.RelativePath == "docs/normal.md");
        Assert.DoesNotContain(catalog.Files, f => f.RelativePath == "docs/oversized.md");
        Assert.DoesNotContain(catalog.Files, f => f.RelativePath == "skills/evil/SKILL.md");
        Assert.DoesNotContain(catalog.Files, f => f.RelativePath == "agents/claude/agents/leak.md");

        var normal = await provider.GetDocumentContentAsync(paths, "agentsflow", "docs/normal.md", CancellationToken.None);
        Assert.NotNull(normal);
        Assert.Contains("# Normal", normal.Content, StringComparison.Ordinal);

        Assert.Null(await provider.GetDocumentContentAsync(paths, "agentsflow", "docs/oversized.md", CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            provider.GetDocumentContentAsync(paths, "agentsflow", "docs/../../outside-skill/SKILL.md", CancellationToken.None));

        if (skillLinkCreated)
        {
            Assert.Null(await provider.GetDocumentContentAsync(paths, "agentsflow", "skills/evil/SKILL.md", CancellationToken.None));
        }

        if (agentsLinkCreated)
        {
            Assert.Null(await provider.GetDocumentContentAsync(paths, "agentsflow", "agents/claude/agents/leak.md", CancellationToken.None));
        }

        // A catalog entry swapped for a symlink after discovery is re-verified on read.
        var swapped = Path.Combine(docsDir, "normal.md");
        File.Delete(swapped);
        if (LinkTestHelper.TryCreateFileSymlink(swapped, Path.Combine(outsideAgents, "leak.md")))
        {
            Assert.Null(await provider.GetDocumentContentAsync(paths, "agentsflow", "docs/normal.md", CancellationToken.None));
        }
    }
}

internal static class LinkTestHelper
{
    /// <summary>
    /// Creates a directory link. On Windows, junctions need no privilege, so failure is a test failure (never a
    /// silent skip); elsewhere returns false when the platform refuses.
    /// </summary>
    public static bool CreateDirectoryLinkOrRequireOnWindows(string linkPath, string targetPath)
    {
        var created = TryCreateDirectoryLink(linkPath, targetPath);
        if (OperatingSystem.IsWindows())
        {
            Assert.True(created, $"mklink /J '{linkPath}' -> '{targetPath}' failed on Windows.");
        }

        return created;
    }

    /// <summary>
    /// Creates a directory junction on Windows (no privilege required) or a directory symlink elsewhere.
    /// Returns false when the platform refuses to create the link.
    /// </summary>
    public static bool TryCreateDirectoryLink(string linkPath, string targetPath)
    {
        if (OperatingSystem.IsWindows())
        {
            var psi = new ProcessStartInfo("cmd.exe")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("/c");
            psi.ArgumentList.Add("mklink");
            psi.ArgumentList.Add("/J");
            psi.ArgumentList.Add(linkPath);
            psi.ArgumentList.Add(targetPath);
            using var proc = Process.Start(psi);
            if (proc is null)
            {
                return false;
            }

            proc.StandardOutput.ReadToEnd();
            proc.StandardError.ReadToEnd();
            proc.WaitForExit(10_000);
            return Directory.Exists(linkPath) &&
                   (File.GetAttributes(linkPath) & FileAttributes.ReparsePoint) != 0;
        }

        try
        {
            Directory.CreateSymbolicLink(linkPath, targetPath);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return false;
        }
    }

    /// <summary>
    /// Creates a file symbolic link, returning false when the session lacks the privilege (Windows without Developer Mode).
    /// </summary>
    public static bool TryCreateFileSymlink(string linkPath, string targetPath)
    {
        try
        {
            File.CreateSymbolicLink(linkPath, targetPath);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return false;
        }
    }
}
