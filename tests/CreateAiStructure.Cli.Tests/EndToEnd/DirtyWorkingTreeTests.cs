using CreateAiStructure.Cli.Tests.EndToEnd.TestSupport;
using FluentAssertions;
using static CreateAiStructure.Cli.Tests.EndToEnd.TestSupport.InProcessCliHarness;

namespace CreateAiStructure.Cli.Tests.EndToEnd;

/// <summary>
/// AC-7 (dirty working tree, <c>Provisioning.WorkingTreeDirty</c>): an existing local clone with uncommitted changes
/// fails fast before any sync, materialization, finalization or T3 launch.
/// </summary>
public sealed class DirtyWorkingTreeTests : IDisposable
{
    private readonly InProcessCliHarness _harness = new();

    public void Dispose() => _harness.Dispose();

    [Fact]
    public async Task Dirty_working_tree_fails_fast_without_writing_or_running_downstream_commands()
    {
        var repo = _harness.RepositoryDirectory;
        SeedFiles(repo, new Dictionary<string, string>
        {
            ["CLAUDE.md"] = "# Locally edited CLAUDE.md\n",
            ["README.md"] = "# Existing project\n",
        });
        var before = Snapshot(repo);
        _harness.ScriptCleanExistingClone();
        _harness.ProcessRunner.On("git", ["status", "--porcelain"], ScriptedProcessRunner.Success(" M CLAUDE.md\n"));

        var exitCode = await _harness.RunAsync("webApp");

        exitCode.Should().Be(CliExitCodes.ExecutionFailure);
        _harness.StandardOutput.Should().BeEmpty();
        _harness.StandardError.Should().Contain("Error [Provisioning.WorkingTreeDirty]:");

        _harness.DescribedCalls.Should().Equal(
            Describe(repo, "git", "rev-parse", "--is-inside-work-tree"),
            Describe(repo, "git", "rev-parse", "--show-prefix"),
            Describe(repo, "git", "remote", "get-url", "origin"),
            Describe(repo, "git", "status", "--porcelain"));
        var runner = _harness.ProcessRunner;
        runner.CountCalls("git", "fetch").Should().Be(0);
        runner.CountCalls("depviz").Should().Be(0);
        runner.CountCalls("gh", "label").Should().Be(0);
        runner.CountCalls("git", "add").Should().Be(0);
        runner.CountCalls("git", "commit").Should().Be(0);
        runner.CountCalls("git", "push").Should().Be(0);
        runner.CountCalls("t3").Should().Be(0);

        ShouldBeByteForByteUnchanged(before);
        Snapshot(repo).Keys.Should().BeEquivalentTo(before.Keys, "no template file may be written");
    }
}
