using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace AGENTSflow.Architecture.Tests;

/// <summary>
/// Automated open-source publication readiness fitness suite (#57 Slice 4).
/// Enforces secret-free tracked files, zero personal home-directory leakage, neutral OSS entrypoints,
/// loopback-only default bind URLs, root <c>.gitignore</c> safety invariants, and post-merge decoupling
/// across <c>agents/</c>, <c>skills/</c>, and <c>scripts/</c> once <c>examples/mobaflow/</c> is present.
/// </summary>
public sealed partial class OpenSourceReadinessArchitectureTests
{
    private const string OssAuditDocRelativePath = "docs/oss-publication-audit.md";

    private static readonly HashSet<string> FallbackSkippedDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git",
        ".vs",
        "bin",
        "obj",
        "node_modules",
        "dist",
        ".vite",
        "artifacts",
        ".artifacts",
        "TestResults",
        "publish",
    };

    private static readonly HashSet<string> BinaryFileExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png",
        ".jpg",
        ".jpeg",
        ".gif",
        ".webp",
        ".ico",
        ".pdf",
        ".zip",
        ".dll",
        ".exe",
        ".pdb",
        ".pfx",
        ".snk",
        ".woff",
        ".woff2",
        ".ttf",
        ".db",
        ".db-shm",
        ".db-wal",
        ".sqlite",
        ".sqlite3",
    };

    private static readonly string[] NeutralEntrypointForbiddenLiterals =
    [
        "ahuelsmann",
        "MOBAflow",
        "MONEYflow",
        "SentiX",
        @"C:\Repo",
        "C:/Repo",
    ];

    private static readonly string[] Slice3DecouplingForbiddenLiterals =
    [
        "ahuelsmann",
        @"C:\Repo",
        "C:/Repo",
    ];

    private static readonly SecretRule[] SecretRules =
    [
        new("GitHubToken", GitHubTokenRegex()),
        new("GitHubFineGrainedPat", GitHubFineGrainedPatRegex()),
        new("AnthropicApiKey", AnthropicApiKeyRegex()),
        new("OpenAiStyleSecretKey", OpenAiSecretKeyRegex()),
        new("GoogleApiKey", GoogleApiKeyRegex()),
        new("AwsAccessKeyId", AwsAccessKeyIdRegex()),
        new("PrivateKeyPemHeader", PrivateKeyHeaderRegex()),
        new("SlackToken", SlackTokenRegex()),
    ];

    [Fact]
    public void TrackedFiles_ContainZeroCredentialOrPrivateKeyLiterals()
    {
        var repoRoot = FindRepositoryRoot();
        var trackedFiles = EnumerateRepositoryFiles(repoRoot);
        Assert.NotEmpty(trackedFiles);

        var violations = new List<string>();
        foreach (var relativePath in trackedFiles)
        {
            if (!TryReadTrackedTextFile(repoRoot, relativePath, out var content))
            {
                continue;
            }

            CollectSecretViolations(relativePath, content, violations);
        }

        Assert.True(
            violations.Count == 0,
            "Credential or private-key literal(s) detected in tracked repository files:" +
            Environment.NewLine +
            string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void NonTestTrackedFiles_ContainZeroPersonalHomeDirectoryPaths()
    {
        var repoRoot = FindRepositoryRoot();
        var trackedFiles = EnumerateRepositoryFiles(repoRoot);
        Assert.NotEmpty(trackedFiles);

        var violations = new List<string>();
        foreach (var relativePath in trackedFiles)
        {
            if (relativePath.StartsWith("tests/", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!TryReadTrackedTextFile(repoRoot, relativePath, out var content))
            {
                continue;
            }

            if (string.Equals(relativePath, OssAuditDocRelativePath, StringComparison.OrdinalIgnoreCase))
            {
                // docs/oss-publication-audit.md may discuss generic `<user>` placeholders,
                // but must never contain a concrete OS username in a home-directory path.
                CollectHomeDirectoryViolations(relativePath, content, allowAngleBracketPlaceholder: true, violations);
                continue;
            }

            CollectHomeDirectoryViolations(relativePath, content, allowAngleBracketPlaceholder: false, violations);
        }

        Assert.True(
            violations.Count == 0,
            "Personal home-directory path(s) detected in non-test tracked files:" +
            Environment.NewLine +
            string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void NeutralOssEntrypoints_ContainZeroMaintainerOrSiblingProjectIdentifiers()
    {
        var repoRoot = FindRepositoryRoot();
        var issueTemplatesDir = Path.Combine(repoRoot, ".github", "ISSUE_TEMPLATE");
        Assert.True(
            Directory.Exists(issueTemplatesDir),
            $"Expected GitHub issue templates directory at '{issueTemplatesDir}'.");

        var issueTemplateFiles = Directory
            .EnumerateFiles(issueTemplatesDir, "*", SearchOption.AllDirectories)
            .Select(full => ToRelativePosixPath(repoRoot, full))
            .OrderBy(static p => p, StringComparer.Ordinal)
            .ToList();

        Assert.NotEmpty(issueTemplateFiles);

        var entrypointFiles = new List<string>
        {
            "presets/starter.swarm.json",
            "CONTRIBUTING.md",
            "SECURITY.md",
            "CODE_OF_CONDUCT.md",
            ".github/workflows/quality.yml",
        };
        entrypointFiles.AddRange(issueTemplateFiles);

        var violations = new List<string>();
        foreach (var relativePath in entrypointFiles)
        {
            var fullPath = ToPlatformPath(repoRoot, relativePath);
            Assert.True(File.Exists(fullPath), $"Required neutral OSS entrypoint file is missing: '{relativePath}'.");

            var content = File.ReadAllText(fullPath, Encoding.UTF8);
            CollectForbiddenLiteralViolations(relativePath, content, NeutralEntrypointForbiddenLiterals, violations);
        }

        Assert.True(
            violations.Count == 0,
            "Maintainer-specific or sibling-project identifier(s) found in neutral OSS entrypoint file(s):" +
            Environment.NewLine +
            string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void DefaultBindUrls_AreStrictlyLoopback127001_AndNeverWildcard()
    {
        var repoRoot = FindRepositoryRoot();

        // 1. Verify src/AGENTSflow.Dashboard.Api/appsettings.json
        var appSettingsRelative = "src/AGENTSflow.Dashboard.Api/appsettings.json";
        var appSettingsPath = ToPlatformPath(repoRoot, appSettingsRelative);
        Assert.True(File.Exists(appSettingsPath), $"Expected API appsettings at '{appSettingsPath}'.");

        var appSettingsRaw = File.ReadAllText(appSettingsPath, Encoding.UTF8);
        AssertNoWildcardBindText(appSettingsRelative, appSettingsRaw);

        using (var appSettingsDoc = JsonDocument.Parse(appSettingsRaw))
        {
            var bindUrlElement = GetRequiredJsonProperty(appSettingsDoc.RootElement, appSettingsRelative, "Dashboard", "BindUrl");
            AssertStrictIpv4LoopbackUrl(appSettingsRelative, bindUrlElement.GetString());
        }

        // 2. Verify all presets/*.swarm.json files
        var presetsDir = Path.Combine(repoRoot, "presets");
        Assert.True(Directory.Exists(presetsDir), $"Expected presets directory at '{presetsDir}'.");

        var presetFiles = Directory
            .EnumerateFiles(presetsDir, "*.swarm.json", SearchOption.TopDirectoryOnly)
            .OrderBy(static p => p, StringComparer.Ordinal)
            .ToList();

        Assert.NotEmpty(presetFiles);
        Assert.Contains(presetFiles, static p => string.Equals(Path.GetFileName(p), "starter.swarm.json", StringComparison.Ordinal));
        Assert.Contains(presetFiles, static p => string.Equals(Path.GetFileName(p), "mobaflow.swarm.json", StringComparison.Ordinal));

        foreach (var presetFullPath in presetFiles)
        {
            var presetRelative = ToRelativePosixPath(repoRoot, presetFullPath);
            var presetRaw = File.ReadAllText(presetFullPath, Encoding.UTF8);
            AssertNoWildcardBindText(presetRelative, presetRaw);

            using var presetDoc = JsonDocument.Parse(presetRaw);
            var bindUrlElement = GetRequiredJsonProperty(presetDoc.RootElement, presetRelative, "dashboard", "bindUrl");
            AssertStrictIpv4LoopbackUrl(presetRelative, bindUrlElement.GetString());
        }

        // 3. Verify schemas/swarm.config.schema.json enforces loopback-only bindUrl pattern
        var schemaRelative = "schemas/swarm.config.schema.json";
        var schemaPath = ToPlatformPath(repoRoot, schemaRelative);
        Assert.True(File.Exists(schemaPath), $"Expected schema file at '{schemaPath}'.");

        var schemaRaw = File.ReadAllText(schemaPath, Encoding.UTF8);
        AssertNoWildcardBindText(schemaRelative, schemaRaw);

        using var schemaDoc = JsonDocument.Parse(schemaRaw);
        var patternElement = GetRequiredJsonProperty(
            schemaDoc.RootElement,
            schemaRelative,
            "properties",
            "dashboard",
            "properties",
            "bindUrl",
            "pattern");

        var pattern = patternElement.GetString();
        Assert.False(string.IsNullOrWhiteSpace(pattern), $"Empty bindUrl pattern in '{schemaRelative}'.");
        Assert.Contains(@"127\.0\.0\.1", pattern!, StringComparison.Ordinal);

        var timeout = TimeSpan.FromSeconds(2);
        Assert.True(
            Regex.IsMatch("http://127.0.0.1:5179", pattern!, RegexOptions.CultureInvariant, timeout),
            $"Schema bindUrl pattern '{pattern}' must accept 'http://127.0.0.1:5179'.");

        string[] forbiddenUrls =
        [
            "http://0.0.0.0:5179",
            "https://0.0.0.0:5179",
            "http://[::]:5179",
            "https://[::]:5179",
            "http://*:5179",
            "http://+:5179",
            "http://192.168.1.10:5179",
            "https://example.com:5179",
        ];

        foreach (var forbiddenUrl in forbiddenUrls)
        {
            Assert.False(
                Regex.IsMatch(forbiddenUrl, pattern!, RegexOptions.CultureInvariant, timeout),
                $"Schema bindUrl pattern '{pattern}' in '{schemaRelative}' must reject non-loopback URL '{forbiddenUrl}'.");
        }
    }

    [Fact]
    public void RootGitIgnore_CoversPersonalConfigSqliteDatabasesArtifactsAndDevelopmentSettings()
    {
        var repoRoot = FindRepositoryRoot();
        var gitIgnorePath = Path.Combine(repoRoot, ".gitignore");
        Assert.True(File.Exists(gitIgnorePath), $"Expected root .gitignore at '{gitIgnorePath}'.");

        var activeRules = File.ReadAllLines(gitIgnorePath, Encoding.UTF8)
            .Select(static line => line.Trim())
            .Where(static line => line.Length > 0 && !line.StartsWith('#') && !line.StartsWith('!'))
            .ToHashSet(StringComparer.Ordinal);

        Assert.True(
            activeRules.Contains("/swarm.config.json") || activeRules.Contains("swarm.config.json"),
            "Root .gitignore must ignore 'swarm.config.json' (or '/swarm.config.json').");

        Assert.True(
            activeRules.Contains("*.db"),
            "Root .gitignore must ignore '*.db' SQLite database files (not merely Visual Studio '*.VC.db').");
        Assert.True(
            activeRules.Contains("*.db-shm"),
            "Root .gitignore must ignore '*.db-shm' SQLite shared-memory files.");
        Assert.True(
            activeRules.Contains("*.db-wal"),
            "Root .gitignore must ignore '*.db-wal' SQLite write-ahead log files.");

        Assert.True(
            activeRules.Contains("artifacts/") || activeRules.Contains("/artifacts/"),
            "Root .gitignore must ignore 'artifacts/'.");

        Assert.True(
            activeRules.Contains("src/**/appsettings.Development.json") ||
            activeRules.Contains("**/appsettings.Development.json") ||
            activeRules.Contains("appsettings.Development.json"),
            "Root .gitignore must ignore 'appsettings.Development.json' under 'src/'.");

        // When running inside a Git repository/worktree with `git` installed, also verify real `git check-ignore` resolution.
        if (IsGitMetadataPresent(repoRoot) && CanExecuteGitVersion(repoRoot))
        {
            string[] mustIgnoreProbes =
            [
                "swarm.config.json",
                "swarm-bus-v2.db",
                "nested/local-state.db",
                "swarm-bus-v2.db-shm",
                "swarm-bus-v2.db-wal",
                "artifacts/probe.txt",
                "src/AGENTSflow.Dashboard.Api/appsettings.Development.json",
            ];

            foreach (var probe in mustIgnoreProbes)
            {
                Assert.True(
                    IsIgnoredByGit(repoRoot, probe),
                    $"Expected `git check-ignore` to ignore '{probe}' via root .gitignore.");
            }
        }
    }

    [Fact]
    public void ConditionalSlice3PostMergeGuard_WhenExamplesMobaflowExists_AgentsSkillsAndScriptsAreDecoupled()
    {
        var repoRoot = FindRepositoryRoot();
        var examplesMobaflowDir = Path.Combine(repoRoot, "examples", "mobaflow");
        if (!Directory.Exists(examplesMobaflowDir))
        {
            // Standalone branch before #57 Slice 3 merges: verify detector logic deterministically and pass.
            var syntheticViolations = new List<string>();
            CollectForbiddenLiteralViolations(
                "scripts/SyntheticSample.ps1",
                "param([string]$Root = 'C:\\Repo\\ahuelsmann\\MOBAflow')",
                Slice3DecouplingForbiddenLiterals,
                syntheticViolations);
            Assert.NotEmpty(syntheticViolations);
            return;
        }

        var trackedFiles = EnumerateRepositoryFiles(repoRoot);
        var scopedFiles = trackedFiles
            .Where(static path =>
                path.StartsWith("agents/", StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith("skills/", StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith("scripts/", StringComparison.OrdinalIgnoreCase))
            .ToList();

        Assert.NotEmpty(scopedFiles);

        var violations = new List<string>();
        foreach (var relativePath in scopedFiles)
        {
            if (!TryReadTrackedTextFile(repoRoot, relativePath, out var content))
            {
                continue;
            }

            CollectForbiddenLiteralViolations(relativePath, content, Slice3DecouplingForbiddenLiterals, violations);
        }

        Assert.True(
            violations.Count == 0,
            "Once 'examples/mobaflow/' exists (#57 Slice 3), tracked files under 'agents/', 'skills/', and 'scripts/' " +
            "must contain zero maintainer/checkout literals ('ahuelsmann', 'C:\\Repo', 'C:/Repo'):" +
            Environment.NewLine +
            string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void FilesystemFallbackEnumeration_SkipsBuildArtifactNodeAndGitDirectories()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "agentsflow-oss-fallback-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            CreateEmptyFile(Path.Combine(tempRoot, "README.md"));
            CreateEmptyFile(Path.Combine(tempRoot, "src", "App", "Program.cs"));
            CreateEmptyFile(Path.Combine(tempRoot, ".git", "config"));
            CreateEmptyFile(Path.Combine(tempRoot, "src", "App", "bin", "Release", "App.dll"));
            CreateEmptyFile(Path.Combine(tempRoot, "src", "App", "obj", "project.assets.json"));
            CreateEmptyFile(Path.Combine(tempRoot, "src", "Web", "node_modules", "pkg", "index.js"));
            CreateEmptyFile(Path.Combine(tempRoot, "src", "Web", "dist", "bundle.js"));
            CreateEmptyFile(Path.Combine(tempRoot, "artifacts", "worktrees", "slice", "temp.txt"));

            var discovered = EnumerateFilesystemFallbackFiles(tempRoot);

            Assert.Equal(["README.md", "src/App/Program.cs"], discovered);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public void SecretAndHomePathDetectors_DetectSyntheticViolationsAndAllowSafePlaceholders()
    {
        // Construct synthetic tokens dynamically so this test file contains zero literal secret substrings.
        var syntheticTokens = new (string ExpectedRule, string Sample)[]
        {
            ("GitHubToken", "ghp_" + new string('a', 24)),
            ("GitHubToken", "gho_" + new string('B', 24)),
            ("GitHubToken", "ghu_" + new string('c', 24)),
            ("GitHubToken", "ghs_" + new string('D', 24)),
            ("GitHubToken", "ghr_" + new string('e', 24)),
            ("GitHubFineGrainedPat", "github_pat_" + new string('c', 26)),
            ("AnthropicApiKey", "sk-ant-" + new string('d', 24)),
            ("OpenAiStyleSecretKey", "sk-" + new string('E', 28)),
            ("OpenAiStyleSecretKey", "sk-proj-" + new string('m', 12) + "_" + new string('N', 12)),
            ("OpenAiStyleSecretKey", "sk-svcacct-" + new string('p', 12) + "-" + new string('Q', 12)),
            ("OpenAiStyleSecretKey", "sk-admin-" + new string('r', 24)),
            ("GoogleApiKey", "AIza" + new string('F', 35)),
            ("AwsAccessKeyId", "AKIA" + new string('G', 16)),
            ("PrivateKeyPemHeader", "-----BEGIN " + "OPENSSH PRIVATE KEY-----"),
            ("SlackToken", "xoxb-" + new string('9', 14)),
        };

        foreach (var (expectedRule, sample) in syntheticTokens)
        {
            var hits = new List<string>();
            CollectSecretViolations("synthetic.txt", sample, hits);
            Assert.Contains(hits, hit => hit.Contains(expectedRule, StringComparison.Ordinal));
        }

        var benignHits = new List<string>();
        CollectSecretViolations(
            "benign.json",
            "{\"executableOrEnv\": \"${AGENTSFLOW_CLAUDE_EXE}\", \"slug\": \"task-something-something-long-enough\", \"css\": \"sk-custom-css-class-name-example\"}",
            benignHits);
        Assert.Empty(benignHits);

        var windowsHomeHits = new List<string>();
        CollectHomeDirectoryViolations("doc.md", @"Path is C:\Users\alice\project", allowAngleBracketPlaceholder: false, windowsHomeHits);
        var windowsHit = Assert.Single(windowsHomeHits);
        Assert.Contains(@"C:\Users\<redacted>", windowsHit, StringComparison.Ordinal);
        Assert.DoesNotContain("alice", windowsHit, StringComparison.OrdinalIgnoreCase);

        var unixHomeHits = new List<string>();
        CollectHomeDirectoryViolations("doc.md", "export ROOT=/home/alice/repos", allowAngleBracketPlaceholder: false, unixHomeHits);
        var unixHit = Assert.Single(unixHomeHits);
        Assert.Contains("/home/<redacted>/", unixHit, StringComparison.Ordinal);
        Assert.DoesNotContain("alice", unixHit, StringComparison.OrdinalIgnoreCase);

        var macHomeHits = new List<string>();
        CollectHomeDirectoryViolations("doc.md", "export ROOT=/Users/alice/repos", allowAngleBracketPlaceholder: false, macHomeHits);
        var macHit = Assert.Single(macHomeHits);
        Assert.Contains("/Users/<redacted>/", macHit, StringComparison.Ordinal);
        Assert.DoesNotContain("alice", macHit, StringComparison.OrdinalIgnoreCase);

        var auditPlaceholderHits = new List<string>();
        CollectHomeDirectoryViolations(
            OssAuditDocRelativePath,
            @"Generic placeholders: C:\Users\<user>, C:/Users/<user>, /Users/<user>/, /home/<user>/",
            allowAngleBracketPlaceholder: true,
            auditPlaceholderHits);
        Assert.Empty(auditPlaceholderHits);

        var urlPathHits = new List<string>();
        CollectHomeDirectoryViolations("doc.md", "See https://example.org/Users/guide/overview", allowAngleBracketPlaceholder: false, urlPathHits);
        Assert.Empty(urlPathHits);
    }

    private static JsonElement GetRequiredJsonProperty(JsonElement root, string relativePath, params string[] propertyPath)
    {
        var current = root;
        foreach (var segment in propertyPath)
        {
            Assert.Equal(JsonValueKind.Object, current.ValueKind);
            Assert.True(
                current.TryGetProperty(segment, out var next),
                $"Expected JSON property '{string.Join('.', propertyPath)}' in '{relativePath}'.");
            current = next;
        }

        return current;
    }

    private static void AssertStrictIpv4LoopbackUrl(string relativePath, string? rawUrl)
    {
        Assert.False(string.IsNullOrWhiteSpace(rawUrl), $"Bind URL in '{relativePath}' must not be empty.");
        Assert.True(
            Uri.TryCreate(rawUrl, UriKind.Absolute, out var uri),
            $"Bind URL '{rawUrl}' in '{relativePath}' is not a valid absolute URI.");
        Assert.True(
            string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase),
            $"Bind URL '{rawUrl}' in '{relativePath}' must use http or https.");
        Assert.Equal("127.0.0.1", uri.Host);
    }

    private static void AssertNoWildcardBindText(string relativePath, string rawContent)
    {
        Assert.DoesNotContain("0.0.0.0", rawContent, StringComparison.Ordinal);
        Assert.DoesNotContain("//[::]:", rawContent, StringComparison.Ordinal);
        Assert.DoesNotContain("//*:", rawContent, StringComparison.Ordinal);
        Assert.DoesNotContain("//+:", rawContent, StringComparison.Ordinal);
    }

    private static void CollectSecretViolations(string relativePath, string content, List<string> violations)
    {
        var lines = SplitLines(content);
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            foreach (var rule in SecretRules)
            {
                if (rule.Pattern.IsMatch(line))
                {
                    violations.Add(string.Create(
                        CultureInfo.InvariantCulture,
                        $"{relativePath}:{i + 1} [{rule.Name}]"));
                }
            }
        }
    }

    private static void CollectHomeDirectoryViolations(
        string relativePath,
        string content,
        bool allowAngleBracketPlaceholder,
        List<string> violations)
    {
        var lines = SplitLines(content);
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            foreach (Match match in WindowsHomePathRegex().Matches(line))
            {
                if (allowAngleBracketPlaceholder && IsAngleBracketPlaceholderPath(match.Value))
                {
                    continue;
                }

                var redactedPath = match.Groups["prefix"].Value + "<redacted>";
                violations.Add(string.Create(
                    CultureInfo.InvariantCulture,
                    $"{relativePath}:{i + 1} [WindowsHomePath: {redactedPath}]"));
            }

            foreach (Match match in PosixHomePathRegex().Matches(line))
            {
                if (allowAngleBracketPlaceholder && IsAngleBracketPlaceholderPath(match.Value))
                {
                    continue;
                }

                var redactedPath = match.Groups["prefix"].Value + "<redacted>/";
                violations.Add(string.Create(
                    CultureInfo.InvariantCulture,
                    $"{relativePath}:{i + 1} [PosixHomePath: {redactedPath}]"));
            }
        }
    }

    private static bool IsAngleBracketPlaceholderPath(string matchedSegment) =>
        matchedSegment.Contains("<user>", StringComparison.OrdinalIgnoreCase);

    private static void CollectForbiddenLiteralViolations(
        string relativePath,
        string content,
        string[] forbiddenLiterals,
        List<string> violations)
    {
        var lines = SplitLines(content);
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            foreach (var literal in forbiddenLiterals)
            {
                if (line.Contains(literal, StringComparison.OrdinalIgnoreCase))
                {
                    violations.Add(string.Create(
                        CultureInfo.InvariantCulture,
                        $"{relativePath}:{i + 1} contains forbidden literal '{literal}'"));
                }
            }
        }
    }

    private static string[] SplitLines(string content) =>
        content.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');

    private static bool TryReadTrackedTextFile(string repoRoot, string relativePath, out string content)
    {
        content = string.Empty;
        var extension = Path.GetExtension(relativePath);
        if (!string.IsNullOrEmpty(extension) && BinaryFileExtensions.Contains(extension))
        {
            return false;
        }

        var fullPath = ToPlatformPath(repoRoot, relativePath);
        if (!File.Exists(fullPath))
        {
            return false;
        }

        var bytes = File.ReadAllBytes(fullPath);
        if (Array.IndexOf(bytes, (byte)0) >= 0)
        {
            return false;
        }

        content = Encoding.UTF8.GetString(bytes);
        return true;
    }

    private static List<string> EnumerateRepositoryFiles(string repoRoot)
    {
        var gitTracked = TryEnumerateGitTrackedFiles(repoRoot);
        if (gitTracked is { Count: > 0 })
        {
            return gitTracked;
        }

        return EnumerateFilesystemFallbackFiles(repoRoot);
    }

    private static List<string>? TryEnumerateGitTrackedFiles(string repoRoot)
    {
        if (!IsGitMetadataPresent(repoRoot))
        {
            return null;
        }

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "git",
                WorkingDirectory = repoRoot,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            psi.ArgumentList.Add("--no-optional-locks");
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add("core.quotePath=false");
            psi.ArgumentList.Add("ls-files");
            psi.ArgumentList.Add("-z");

            using var process = Process.Start(psi);
            if (process is null)
            {
                return null;
            }

            var stdoutTask = process.StandardOutput.ReadToEndAsync();
            var stderrTask = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(15_000))
            {
                TryKillProcess(process);
                return null;
            }

            var stdout = stdoutTask.GetAwaiter().GetResult();
            _ = stderrTask.GetAwaiter().GetResult();
            if (process.ExitCode != 0)
            {
                return null;
            }

            return stdout
                .Split('\0', StringSplitOptions.RemoveEmptyEntries)
                .Select(static entry => entry.Replace('\\', '/'))
                .Where(entry => File.Exists(ToPlatformPath(repoRoot, entry)))
                .OrderBy(static entry => entry, StringComparer.Ordinal)
                .ToList();
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            return null;
        }
    }

    private static List<string> EnumerateFilesystemFallbackFiles(string repoRoot)
    {
        var results = new List<string>();
        var pendingDirs = new Stack<string>();
        pendingDirs.Push(repoRoot);

        while (pendingDirs.Count > 0)
        {
            var currentDir = pendingDirs.Pop();
            foreach (var subDir in Directory.EnumerateDirectories(currentDir))
            {
                var dirName = Path.GetFileName(subDir);
                if (FallbackSkippedDirectories.Contains(dirName))
                {
                    continue;
                }

                pendingDirs.Push(subDir);
            }

            foreach (var file in Directory.EnumerateFiles(currentDir))
            {
                results.Add(ToRelativePosixPath(repoRoot, file));
            }
        }

        results.Sort(StringComparer.Ordinal);
        return results;
    }

    private static bool IsGitMetadataPresent(string repoRoot)
    {
        var dotGitPath = Path.Combine(repoRoot, ".git");
        return Directory.Exists(dotGitPath) || File.Exists(dotGitPath);
    }

    private static bool CanExecuteGitVersion(string repoRoot)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "git",
                WorkingDirectory = repoRoot,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add("--version");

            using var process = Process.Start(psi);
            if (process is null)
            {
                return false;
            }

            _ = process.StandardOutput.ReadToEnd();
            _ = process.StandardError.ReadToEnd();
            return process.WaitForExit(5_000) && process.ExitCode == 0;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            return false;
        }
    }

    private static bool IsIgnoredByGit(string repoRoot, string relativeProbePath)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "git",
            WorkingDirectory = repoRoot,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("--no-optional-locks");
        psi.ArgumentList.Add("check-ignore");
        psi.ArgumentList.Add("-q");
        psi.ArgumentList.Add("--");
        psi.ArgumentList.Add(relativeProbePath);

        using var process = Process.Start(psi)
            ?? throw new InvalidOperationException("Failed to start `git check-ignore` process.");
        _ = process.StandardOutput.ReadToEnd();
        _ = process.StandardError.ReadToEnd();
        return process.WaitForExit(5_000) && process.ExitCode == 0;
    }

    private static void TryKillProcess(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            // Process already exited.
        }
    }

    private static void CreateEmptyFile(string fullPath)
    {
        var parent = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(parent))
        {
            Directory.CreateDirectory(parent);
        }

        File.WriteAllText(fullPath, string.Empty, Encoding.UTF8);
    }

    private static string ToPlatformPath(string repoRoot, string relativePosixPath) =>
        Path.Combine(repoRoot, relativePosixPath.Replace('/', Path.DirectorySeparatorChar));

    private static string ToRelativePosixPath(string repoRoot, string fullPath) =>
        Path.GetRelativePath(repoRoot, fullPath).Replace('\\', '/');

    private static string FindRepositoryRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "AGENTSflow.slnx")) &&
                File.Exists(Path.Combine(current.FullName, "Directory.Build.props")))
            {
                return current.FullName;
            }

            current = current.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate repository root containing AGENTSflow.slnx.");
    }

    [GeneratedRegex(@"(?<![A-Za-z0-9_])gh[pousr]_[A-Za-z0-9]{20,}", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 2000)]
    private static partial Regex GitHubTokenRegex();

    [GeneratedRegex(@"github_pat_[A-Za-z0-9_]{20,}", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 2000)]
    private static partial Regex GitHubFineGrainedPatRegex();

    [GeneratedRegex(@"sk-ant-[A-Za-z0-9_\-]{20,}", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 2000)]
    private static partial Regex AnthropicApiKeyRegex();

    [GeneratedRegex(@"(?<![A-Za-z0-9_\-])sk-(?:proj-[A-Za-z0-9_\-]{20,}|svcacct-[A-Za-z0-9_\-]{20,}|admin-[A-Za-z0-9_\-]{20,}|[A-Za-z0-9]{24,})", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 2000)]
    private static partial Regex OpenAiSecretKeyRegex();

    [GeneratedRegex(@"AIza[0-9A-Za-z\-_]{35}", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 2000)]
    private static partial Regex GoogleApiKeyRegex();

    [GeneratedRegex(@"AKIA[0-9A-Z]{16}", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 2000)]
    private static partial Regex AwsAccessKeyIdRegex();

    [GeneratedRegex(@"-----BEGIN (RSA |EC |OPENSSH )?PRIVATE KEY-----", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 2000)]
    private static partial Regex PrivateKeyHeaderRegex();

    [GeneratedRegex(@"xox[baprs]-[0-9A-Za-z-]{10,}", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 2000)]
    private static partial Regex SlackTokenRegex();

    [GeneratedRegex(@"(?<prefix>[A-Za-z]:[\\/]Users[\\/])(?:<[^>]+>|[^\\/\s""'`<>]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 2000)]
    private static partial Regex WindowsHomePathRegex();

    [GeneratedRegex(@"(?<![A-Za-z0-9_\-.:/])(?<prefix>/(?:Users|home)/)(?:<[^>]+>|[^/\s""'`<>]+)/", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 2000)]
    private static partial Regex PosixHomePathRegex();

    private sealed record SecretRule(string Name, Regex Pattern);
}
