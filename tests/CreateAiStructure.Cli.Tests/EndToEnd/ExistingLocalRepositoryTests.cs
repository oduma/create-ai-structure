using CreateAiStructure.Cli.Tests.EndToEnd.TestSupport;
using CreateAiStructure.Domain.Workflow;
using CreateAiStructure.Infrastructure.T3;
using FluentAssertions;
using static CreateAiStructure.Cli.Tests.EndToEnd.TestSupport.InProcessCliHarness;

namespace CreateAiStructure.Cli.Tests.EndToEnd;

/// <summary>
/// AC-5 / AC-6 (existing local repository, <c>UpdatedExistingLocal</c>): the CLI reuses a pre-seeded local clone,
/// validates and syncs it with <c>origin/main</c>, writes only the missing manifest files and never touches GitHub
/// provisioning (<c>gh api</c>, <c>gh repo create</c>, <c>gh repo clone</c>).
/// </summary>
public sealed class ExistingLocalRepositoryTests : IDisposable
{
    private const string ProjectType = "webApp";

    /// <summary>Customized manifest files and unrelated user files pre-seeded into the existing clone.</summary>
    private static readonly IReadOnlyDictionary<string, string> PartialSeed = new Dictionary<string, string>
    {
        ["CLAUDE.md"] = "# My own CLAUDE.md\nHand-written directives that must survive.\n",
        [".gitignore"] = "bin/\nobj/\n# custom ignore\n",
        [".claude/agents/TDD-Specialist.md"] = "# Custom TDD specialist\n",
        ["README.md"] = "# Existing project\n",
        ["src/App.cs"] = "namespace App;\n\npublic static class Program { }\n",
    };

    private static readonly string[] SeededManifestFiles = ["CLAUDE.md", ".gitignore", ".claude/agents/TDD-Specialist.md"];

    private readonly InProcessCliHarness _harness = new();

    public ExistingLocalRepositoryTests() => _harness.ScriptCleanExistingClone();

    public void Dispose() => _harness.Dispose();

    /// <summary>Both invocation layouts: from the parent directory, and from inside the repository directory.</summary>
    public static TheoryData<bool> Layouts => new() { false, true };

    [Theory]
    [MemberData(nameof(Layouts))]
    public async Task Partial_existing_files_are_preserved_and_only_missing_files_are_written(bool runFromInsideRepository)
    {
        var repo = _harness.RepositoryDirectory;
        SeedFiles(repo, PartialSeed);
        var before = Snapshot(repo);
        var manifest = ManifestFor(ProjectType);
        var missing = manifest.Files.Except(SeededManifestFiles, StringComparer.Ordinal).ToList();

        var exitCode = await _harness.RunAsync(ProjectType, runFromInsideRepository ? repo : null);

        exitCode.Should().Be(CliExitCodes.Success);
        _harness.StandardError.Should().BeEmpty();
        _harness.OutputLines.Should().Equal(
            $"Reused existing local repository at {repo} (synced with origin/main)",
            $"Materialized {missing.Count} missing files ({SeededManifestFiles.Length} existing files skipped).",
            CliOutputFormatter.ChangesCommittedMessage,
            CliOutputFormatter.T3AlreadyRunningMessage,
            T3AppLauncher.ImportReminderMessage);

        ShouldBeByteForByteUnchanged(before);
        var missingPaths = missing.Select(file => PathUnder(repo, file)).ToList();
        ShouldBeRenderedWithoutBomOrTokens(missingPaths);
        Directory.EnumerateFiles(repo, "*", SearchOption.AllDirectories)
            .Should().BeEquivalentTo(before.Keys.Concat(missingPaths), "only the missing manifest files are added");
    }

    [Theory]
    [MemberData(nameof(Layouts))]
    public async Task Partial_existing_files_run_validates_syncs_commits_pushes_and_opens_t3_without_github_provisioning(
        bool runFromInsideRepository)
    {
        var repo = _harness.RepositoryDirectory;
        SeedFiles(repo, PartialSeed);

        await _harness.RunSuccessfullyAsync(ProjectType, runFromInsideRepository ? repo : null);

        _harness.DescribedCalls.Should().Equal(
        [
            .. ExistingCloneValidationAndSync(repo),
            .. FinalizationCalls(repo, committed: true),
            Describe(repo, "t3", "app"),
        ]);
        ShouldNotProvisionFromGitHub();
    }

    [Fact]
    public async Task Idempotent_rerun_with_zero_missing_files_changes_no_bytes_and_skips_commit_and_push()
    {
        var repo = _harness.RepositoryDirectory;
        var manifest = ManifestFor(ProjectType);
        SeedFiles(repo, manifest.Files.ToDictionary(file => file, file => $"customized content of {file}\n"));
        SeedFiles(repo, new Dictionary<string, string> { ["README.md"] = "# Existing project\n" });
        var before = Snapshot(repo);
        _harness.ProcessRunner.On("git", ["diff", "--cached", "--quiet"], ScriptedProcessRunner.Success());

        var exitCode = await _harness.RunAsync(ProjectType);

        exitCode.Should().Be(CliExitCodes.Success);
        _harness.StandardError.Should().BeEmpty();
        _harness.OutputLines.Should().Equal(
            $"Reused existing local repository at {repo} (synced with origin/main)",
            $"No missing template files to write ({manifest.Files.Count} existing files skipped).",
            CliOutputFormatter.NoChangesToCommitMessage,
            CliOutputFormatter.T3AlreadyRunningMessage,
            T3AppLauncher.ImportReminderMessage);

        ShouldBeByteForByteUnchanged(before);
        Snapshot(repo).Keys.Should().BeEquivalentTo(before.Keys, "no file may be added");

        _harness.DescribedCalls.Should().Equal(
        [
            .. ExistingCloneValidationAndSync(repo),
            .. FinalizationCalls(repo, committed: false),
            Describe(repo, "t3", "app"),
        ]);
        _harness.ProcessRunner.CountCalls("depviz", "init").Should().Be(1);
        _harness.ProcessRunner.CountCalls("gh", "label", "create").Should().Be(WorkflowLabelCatalog.All.Count);
        _harness.ProcessRunner.CountCalls("git", "add", "--all").Should().Be(1);
        _harness.ProcessRunner.CountCalls("git", "diff", "--cached", "--quiet").Should().Be(1);
        _harness.ProcessRunner.CountCalls("t3", "app").Should().Be(1);
        _harness.ProcessRunner.CountCalls("git", "commit").Should().Be(0);
        _harness.ProcessRunner.CountCalls("git", "push").Should().Be(0);
        ShouldNotProvisionFromGitHub();
    }

    private void ShouldNotProvisionFromGitHub()
    {
        _harness.ProcessRunner.CountCalls("gh", "api").Should().Be(0);
        _harness.ProcessRunner.CountCalls("gh", "repo", "create").Should().Be(0);
        _harness.ProcessRunner.CountCalls("gh", "repo", "clone").Should().Be(0);
    }
}
