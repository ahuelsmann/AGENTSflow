using System.Text;
using AGENTSflow.Dashboard.Api.Providers;
using Xunit;

namespace AGENTSflow.Dashboard.Api.Tests;

public sealed class ProcessCommandRunnerTests
{
    [Fact]
    public void CreateStartInfo_ConfiguresUtf8StandardOutputAndErrorEncodings()
    {
        var startInfo = ProcessCommandRunner.CreateStartInfo(
            "gh",
            ["issue", "list", "--json", "title"],
            workingDirectory: null);

        Assert.Equal(Encoding.UTF8, startInfo.StandardOutputEncoding);
        Assert.Equal(Encoding.UTF8, startInfo.StandardErrorEncoding);
        Assert.True(startInfo.RedirectStandardOutput);
        Assert.True(startInfo.RedirectStandardError);
        Assert.False(startInfo.UseShellExecute);
        Assert.Equal(["issue", "list", "--json", "title"], startInfo.ArgumentList);
    }

    [Fact]
    public void CreateStartInfo_ForGit_StripsInheritedRepositoryOverrideEnvVars()
    {
        var prevCommonDir = Environment.GetEnvironmentVariable("GIT_COMMON_DIR");
        var prevGitDir = Environment.GetEnvironmentVariable("GIT_DIR");
        var prevGraft = Environment.GetEnvironmentVariable("GIT_GRAFT_FILE");
        var prevShallow = Environment.GetEnvironmentVariable("GIT_SHALLOW_FILE");
        try
        {
            Environment.SetEnvironmentVariable("GIT_COMMON_DIR", "C:\\redirected\\common");
            Environment.SetEnvironmentVariable("GIT_DIR", "C:\\redirected\\git");
            Environment.SetEnvironmentVariable("GIT_GRAFT_FILE", "C:\\redirected\\grafts");
            Environment.SetEnvironmentVariable("GIT_SHALLOW_FILE", "C:\\redirected\\shallow");

            var startInfo = ProcessCommandRunner.CreateStartInfo(
                "git",
                ["--no-optional-locks", "status", "--porcelain"],
                workingDirectory: null);

            Assert.False(startInfo.Environment.ContainsKey("GIT_COMMON_DIR"));
            Assert.False(startInfo.Environment.ContainsKey("GIT_DIR"));
            Assert.False(startInfo.Environment.ContainsKey("GIT_GRAFT_FILE"));
            Assert.False(startInfo.Environment.ContainsKey("GIT_SHALLOW_FILE"));
        }
        finally
        {
            Environment.SetEnvironmentVariable("GIT_COMMON_DIR", prevCommonDir);
            Environment.SetEnvironmentVariable("GIT_DIR", prevGitDir);
            Environment.SetEnvironmentVariable("GIT_GRAFT_FILE", prevGraft);
            Environment.SetEnvironmentVariable("GIT_SHALLOW_FILE", prevShallow);
        }
    }
}
