using System.Diagnostics;
using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Providers;
using AGENTSflow.Dashboard.Api.Security;
using Xunit;

namespace AGENTSflow.Dashboard.Api.Tests;

/// <summary>
/// Covers <see cref="PathWhitelistGuard.IsAllowedContainedFilePath"/> and its enforcement in
/// <see cref="ConfigDocsProvider"/> (#71 RF-01: containment, size bound, symlink/junction rejection).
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
        if (!LinkTestHelper.TryCreateDirectoryLink(linkDir, outsideDir))
        {
            return; // Platform cannot create directory links in this environment.
        }

        Assert.False(PathWhitelistGuard.IsAllowedContainedFilePath(Path.Combine(linkDir, "leak.md"), fx.AgentsFlowPath));

        // A link deeper in the chain is rejected as well.
        var nestedParent = Path.Combine(fx.AgentsFlowPath, "skills");
        Directory.CreateDirectory(nestedParent);
        var nestedLink = Path.Combine(nestedParent, "evil");
        Assert.True(LinkTestHelper.TryCreateDirectoryLink(nestedLink, outsideDir));
        Assert.False(PathWhitelistGuard.IsAllowedContainedFilePath(Path.Combine(nestedLink, "leak.md"), fx.AgentsFlowPath));
    }

    [Fact]
    public void IsAllowedContainedFilePath_RejectsReparsePointRoot()
    {
        using var fx = new TempDashboardFixture();
        File.WriteAllText(Path.Combine(fx.AgentsFlowPath, "manifest.md"), "# Manifest\n");
        var linkedRoot = Path.Combine(fx.RootPath, "linked-root");
        if (!LinkTestHelper.TryCreateDirectoryLink(linkedRoot, fx.AgentsFlowPath))
        {
            return;
        }

        Assert.False(PathWhitelistGuard.IsAllowedContainedFilePath(Path.Combine(linkedRoot, "manifest.md"), linkedRoot));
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
        var skillLinkCreated = LinkTestHelper.TryCreateDirectoryLink(Path.Combine(skillsDir, "evil"), outsideSkill);

        // Agents directory itself junctioned outside the root.
        var outsideAgents = Path.Combine(fx.RootPath, "outside-agents");
        Directory.CreateDirectory(outsideAgents);
        await File.WriteAllTextAsync(Path.Combine(outsideAgents, "leak.md"), "# Leak\n");
        var claudeDir = Path.Combine(fx.AgentsFlowPath, "agents", "claude");
        Directory.CreateDirectory(claudeDir);
        var agentsLinkCreated = LinkTestHelper.TryCreateDirectoryLink(Path.Combine(claudeDir, "agents"), outsideAgents);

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
