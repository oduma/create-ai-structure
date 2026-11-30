using CreateAiStructure.Application.Runtime;
using CreateAiStructure.Cli.Tests.EndToEnd.TestSupport;
using CreateAiStructure.Infrastructure.T3;
using FluentAssertions;
using static CreateAiStructure.Cli.Tests.EndToEnd.TestSupport.InProcessCliHarness;

namespace CreateAiStructure.Cli.Tests.EndToEnd;

/// <summary>
/// AC-7 (existing remote repository, <c>ClonedExistingRemote</c>): no local clone exists, the GitHub lookup finds the
/// repository, so it is cloned (never created), synced with <c>origin/main</c>, completed with the missing manifest
/// files, committed, pushed and opened in T3 Code.
/// </summary>
public sealed class ExistingRemoteRepositoryTests : IDisposable
{
    private const string ProjectType = "webApp";

    private static readonly string Slug = $"{ScriptedProcessRunner.RemoteOwner}/{TestRepositoryName}";

    /// <summary>The files the scripted <c>gh repo clone</c> materializes, as if pulled from the remote.</summary>
    private static readonly IReadOnlyDictionary<string, string> RemoteFiles = new Dictionary<string, string>
    {
        ["CLAUDE.md"] = "# Remote CLAUDE.md\nMaintained on GitHub.\n",
        ["README.md"] = "# Remote project\n",
    };

    private readonly InProcessCliHarness _harness = new();
    private IReadOnlyDictionary<string, byte[]> _clonedSnapshot = new Dictionary<string, byte[]>();

    public ExistingRemoteRepositoryTests()
    {
        _harness.ProcessRunner
            .On("gh", ["api", $"repos/{Slug}", "--jq", ".full_name"], ScriptedProcessRunner.Success($"{Slug}\n"))
            .On("gh", ["repo", "clone", Slug, TestRepositoryName], ScriptedProcessRunner.Success(), SimulateClone);
        _harness.ScriptCleanExistingClone();
    }

    public void Dispose() => _harness.Dispose();

    [Fact]
    public async Task Existing_remote_is_cloned_synced_completed_and_reported()
    {
        var repo = _harness.RepositoryDirectory;
        var manifest = ManifestFor(ProjectType);
        var missing = manifest.Files.Except(["CLAUDE.md"], StringComparer.Ordinal).ToList();

        var exitCode = await _harness.RunAsync(ProjectType);

        exitCode.Should().Be(CliExitCodes.Success);
        _harness.StandardError.Should().BeEmpty();
        _harness.OutputLines.Should().Equal(
            $"Cloned existing remote repository to {repo} (synced with origin/main)",
            $"Materialized {missing.Count} missing files (1 existing file skipped).",
            CliOutputFormatter.ChangesCommittedMessage,
            CliOutputFormatter.T3AlreadyRunningMessage,
            T3AppLauncher.ImportReminderMessage);

        _clonedSnapshot.Should().HaveCount(RemoteFiles.Count, "the scripted clone seeds the remote files");
        ShouldBeByteForByteUnchanged(_clonedSnapshot);
        var missingPaths = missing.Select(file => PathUnder(repo, file)).ToList();
        ShouldBeRenderedWithoutBomOrTokens(missingPaths);
        Directory.EnumerateFiles(repo, "*", SearchOption.AllDirectories)
            .Should().BeEquivalentTo(_clonedSnapshot.Keys.Concat(missingPaths));
    }

    [Fact]
    public async Task Existing_remote_run_clones_instead_of_creating_then_syncs_commits_pushes_and_opens_t3()
    {
        await _harness.RunSuccessfullyAsync(ProjectType);

        var cwd = _harness.Sandbox.WorkingDirectory;
        var repo = _harness.RepositoryDirectory;
        _harness.DescribedCalls.Should().Equal(
        [
            Describe(cwd, "gh", "api", "user", "--jq", ".login"),
            Describe(cwd, "gh", "api", $"repos/{Slug}", "--jq", ".full_name"),
            Describe(cwd, "gh", "repo", "clone", Slug, TestRepositoryName),
            Describe(repo, "git", "remote", "get-url", "origin"),
            .. OriginMainSync(repo),
            .. FinalizationCalls(repo, committed: true),
            Describe(repo, "t3", "app"),
        ]);
        _harness.ProcessRunner.CountCalls("gh", "repo", "create").Should().Be(0);
        _harness.ProcessRunner.CountCalls("gh", "repo", "clone").Should().Be(1);
    }

    /// <summary>The <c>gh repo clone &lt;slug&gt; &lt;repo&gt;</c> side effect: creates <c>&lt;cwd&gt;/&lt;repo&gt;</c> with the remote files.</summary>
    private void SimulateClone(ProcessExecutionRequest request)
    {
        var cloneDirectory = Path.Combine(request.WorkingDirectory!, request.Arguments[^1]);
        SeedFiles(cloneDirectory, RemoteFiles);
        _clonedSnapshot = Snapshot(cloneDirectory);
    }
}
