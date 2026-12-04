using CreateAiStructure.Application.Runtime;
using CreateAiStructure.Cli.Tests.EndToEnd.TestSupport;
using CreateAiStructure.Infrastructure.T3;
using FluentAssertions;
using static CreateAiStructure.Cli.Tests.EndToEnd.TestSupport.InProcessCliHarness;

namespace CreateAiStructure.Cli.Tests.EndToEnd;

/// <summary>
/// AC-8 / FR-6.1 (Epic #76): the <c>--force-overwrite</c> option end to end with the real DI graph and the real
/// <c>SystemFileSystem</c> across every provisioning mode (existing local, existing remote, greenfield) plus the
/// dirty-working-tree fail-fast guard.
/// </summary>
public sealed class ForceOverwriteEndToEndTests : IDisposable
{
    private const string ProjectType = "webApp";

    /// <summary>The webApp manifest size (verified against <c>TemplateManifest</c> below).</summary>
    private const int WebAppFileCount = 24;

    private static readonly string Slug = $"{ScriptedProcessRunner.RemoteOwner}/{TestRepositoryName}";

    /// <summary>Customized manifest files pre-seeded into the existing clone.</summary>
    private static readonly IReadOnlyDictionary<string, string> SeededManifestFiles = new Dictionary<string, string>
    {
        ["CLAUDE.md"] = "# My own CLAUDE.md\nHand-written directives.\n",
        [".gitignore"] = "bin/\nobj/\n# custom ignore\n",
        [".claude/agents/TDD-Specialist.md"] = "# Custom TDD specialist\n",
    };

    /// <summary>Unrelated user files pre-seeded into the existing clone; never touched.</summary>
    private static readonly IReadOnlyDictionary<string, string> UnrelatedFiles = new Dictionary<string, string>
    {
        ["README.md"] = "# Existing project\n",
        ["src/App.cs"] = "namespace App;\n\npublic static class Program { }\n",
    };

    private readonly List<InProcessCliHarness> _harnesses = [];

    public void Dispose()
    {
        foreach (var harness in _harnesses)
        {
            harness.Dispose();
        }
    }

    /// <summary>Force-overwrite enabling argument spellings × invocation layout (parent dir / inside repo dir).</summary>
    public static TheoryData<string[], bool> ForceTrueArguments => new()
    {
        { ["--force-overwrite", "true"], false },
        { ["--force-overwrite", "true"], true },
        { ["--force-overwrite=true"], false },
        { ["--force-overwrite=true"], true },
    };

    /// <summary>Argument spellings that resolve to skip mode × invocation layout.</summary>
    public static TheoryData<string[], bool> SkipModeArguments => new()
    {
        { ["--force-overwrite", "false"], false },
        { ["--force-overwrite", "false"], true },
        { ["--force-overwrite"], false },
        { ["--force-overwrite"], true },
        { ["--force-overwrite="], false },
        { ["--force-overwrite="], true },
        { [], false },
        { [], true },
    };

    [Fact]
    public void WebApp_manifest_has_the_file_count_the_scenarios_rely_on()
    {
        var manifest = ManifestFor(ProjectType);

        manifest.Files.Should().HaveCount(WebAppFileCount);
        manifest.Files.Should().Contain(SeededManifestFiles.Keys);
        manifest.Files.Should().NotContain(UnrelatedFiles.Keys);
    }

    [Theory]
    [MemberData(nameof(ForceTrueArguments))]
    public async Task Existing_local_with_force_true_overwrites_seeded_files_writes_missing_and_preserves_unrelated_files(
        string[] arguments, bool runFromInsideRepository)
    {
        var harness = NewExistingLocalHarness();
        var repo = harness.RepositoryDirectory;
        SeedFiles(repo, SeededManifestFiles);
        SeedFiles(repo, UnrelatedFiles);
        var unrelatedBefore = Snapshot(repo).Where(entry => IsUnrelated(repo, entry.Key)).ToDictionary();
        var manifestPaths = ManifestFor(ProjectType).Files.Select(file => PathUnder(repo, file)).ToList();

        var exitCode = await harness.RunAsync(ProjectType, runFromInsideRepository ? repo : null, arguments);

        exitCode.Should().Be(CliExitCodes.Success);
        harness.StandardError.Should().BeEmpty();
        harness.OutputLines.Should().Equal(
            $"Reused existing local repository at {repo} (synced with origin/main)",
            $"Materialized {WebAppFileCount} files ({SeededManifestFiles.Count} overwritten).",
            CliOutputFormatter.ChangesCommittedMessage,
            CliOutputFormatter.T3AlreadyRunningMessage,
            T3AppLauncher.ImportReminderMessage);

        unrelatedBefore.Should().HaveCount(UnrelatedFiles.Count);
        ShouldBeByteForByteUnchanged(unrelatedBefore);
        ShouldBeRenderedWithoutBomOrTokens(manifestPaths);
        foreach (var (relativePath, seededContent) in SeededManifestFiles)
        {
            File.ReadAllText(PathUnder(repo, relativePath)).Should().NotBe(
                seededContent, "'{0}' must be overwritten with the freshly rendered template", relativePath);
        }

        File.ReadAllText(PathUnder(repo, "CLAUDE.md")).Should().Contain($"You are working on {TestRepositoryName}.");
        Directory.EnumerateFiles(repo, "*", SearchOption.AllDirectories)
            .Should().BeEquivalentTo(manifestPaths.Concat(unrelatedBefore.Keys));

        harness.DescribedCalls.Should().Equal(
        [
            .. ExistingCloneValidationAndSync(repo),
            .. FinalizationCalls(repo, committed: true),
            Describe(repo, "t3", "app"),
        ]);
        ShouldNotProvisionFromGitHub(harness);
    }

    [Theory]
    [MemberData(nameof(SkipModeArguments))]
    public async Task Existing_local_in_skip_mode_preserves_seeded_files_and_writes_only_missing_files(
        string[] arguments, bool runFromInsideRepository)
    {
        var harness = NewExistingLocalHarness();
        var repo = harness.RepositoryDirectory;
        SeedFiles(repo, SeededManifestFiles);
        SeedFiles(repo, UnrelatedFiles);
        var before = Snapshot(repo);
        var missingPaths = ManifestFor(ProjectType).Files
            .Except(SeededManifestFiles.Keys, StringComparer.Ordinal)
            .Select(file => PathUnder(repo, file))
            .ToList();

        var exitCode = await harness.RunAsync(ProjectType, runFromInsideRepository ? repo : null, arguments);

        exitCode.Should().Be(CliExitCodes.Success);
        harness.StandardError.Should().BeEmpty();
        harness.OutputLines.Should().Equal(
            $"Reused existing local repository at {repo} (synced with origin/main)",
            $"Materialized {WebAppFileCount - SeededManifestFiles.Count} missing files ({SeededManifestFiles.Count} existing files skipped).",
            CliOutputFormatter.ChangesCommittedMessage,
            CliOutputFormatter.T3AlreadyRunningMessage,
            T3AppLauncher.ImportReminderMessage);
        harness.OutputLines[1].Should().Be("Materialized 21 missing files (3 existing files skipped).");

        before.Should().HaveCount(SeededManifestFiles.Count + UnrelatedFiles.Count);
        ShouldBeByteForByteUnchanged(before);
        ShouldBeRenderedWithoutBomOrTokens(missingPaths);
        Directory.EnumerateFiles(repo, "*", SearchOption.AllDirectories)
            .Should().BeEquivalentTo(before.Keys.Concat(missingPaths));

        harness.DescribedCalls.Should().Equal(
        [
            .. ExistingCloneValidationAndSync(repo),
            .. FinalizationCalls(repo, committed: true),
            Describe(repo, "t3", "app"),
        ]);
        ShouldNotProvisionFromGitHub(harness);
    }

    [Fact]
    public async Task Existing_local_rerun_with_force_true_and_matching_content_overwrites_all_and_skips_commit_and_push()
    {
        // First run: produce the freshly rendered content for this repository name.
        var firstRun = NewExistingLocalHarness();
        SeedFiles(firstRun.RepositoryDirectory, UnrelatedFiles);
        await firstRun.RunSuccessfullyAsync(ProjectType, extraArguments: ["--force-overwrite", "true"]);
        var rendered = ManifestFor(ProjectType).Files.ToDictionary(
            file => file, file => File.ReadAllText(PathUnder(firstRun.RepositoryDirectory, file)), StringComparer.Ordinal);

        // Re-run against a repository whose manifest files already match the rendered content.
        var harness = NewExistingLocalHarness();
        var repo = harness.RepositoryDirectory;
        SeedFiles(repo, rendered);
        SeedFiles(repo, UnrelatedFiles);
        var before = Snapshot(repo);
        harness.ProcessRunner.On("git", ["diff", "--cached", "--quiet"], ScriptedProcessRunner.Success());

        var exitCode = await harness.RunAsync(ProjectType, extraArguments: ["--force-overwrite", "true"]);

        exitCode.Should().Be(CliExitCodes.Success);
        harness.StandardError.Should().BeEmpty();
        harness.OutputLines.Should().Equal(
            $"Reused existing local repository at {repo} (synced with origin/main)",
            $"Materialized {WebAppFileCount} files ({WebAppFileCount} overwritten).",
            CliOutputFormatter.NoChangesToCommitMessage,
            CliOutputFormatter.T3AlreadyRunningMessage,
            T3AppLauncher.ImportReminderMessage);

        before.Should().HaveCount(WebAppFileCount + UnrelatedFiles.Count);
        ShouldBeByteForByteUnchanged(before);
        Snapshot(repo).Keys.Should().BeEquivalentTo(before.Keys, "no file may be added");

        harness.DescribedCalls.Should().Equal(
        [
            .. ExistingCloneValidationAndSync(repo),
            .. FinalizationCalls(repo, committed: false),
            Describe(repo, "t3", "app"),
        ]);
        harness.ProcessRunner.CountCalls("git", "commit").Should().Be(0);
        harness.ProcessRunner.CountCalls("git", "push").Should().Be(0);
        ShouldNotProvisionFromGitHub(harness);
    }

    [Fact]
    public async Task Existing_remote_with_force_true_overwrites_the_remote_claude_md_and_preserves_readme()
    {
        const string remoteClaudeMd = "# Remote CLAUDE.md\nMaintained on GitHub.\n";
        var harness = NewHarness();
        IReadOnlyDictionary<string, byte[]> readmeSnapshot = new Dictionary<string, byte[]>();
        harness.ProcessRunner
            .On("gh", ["api", $"repos/{Slug}", "--jq", ".full_name"], ScriptedProcessRunner.Success($"{Slug}\n"))
            .On("gh", ["repo", "clone", Slug, TestRepositoryName], ScriptedProcessRunner.Success(), request =>
            {
                var cloneDirectory = Path.Combine(request.WorkingDirectory!, request.Arguments[^1]);
                SeedFiles(cloneDirectory, new Dictionary<string, string>
                {
                    ["CLAUDE.md"] = remoteClaudeMd,
                    ["README.md"] = "# Remote project\n",
                });
                readmeSnapshot = Snapshot(cloneDirectory)
                    .Where(entry => Path.GetFileName(entry.Key) == "README.md")
                    .ToDictionary();
            });
        harness.ScriptCleanExistingClone();
        var repo = harness.RepositoryDirectory;
        var cwd = harness.Sandbox.WorkingDirectory;
        var manifestPaths = ManifestFor(ProjectType).Files.Select(file => PathUnder(repo, file)).ToList();

        var exitCode = await harness.RunAsync(ProjectType, extraArguments: ["--force-overwrite", "true"]);

        exitCode.Should().Be(CliExitCodes.Success);
        harness.StandardError.Should().BeEmpty();
        harness.OutputLines.Should().Equal(
            $"Cloned existing remote repository to {repo} (synced with origin/main)",
            $"Materialized {WebAppFileCount} files (1 overwritten).",
            CliOutputFormatter.ChangesCommittedMessage,
            CliOutputFormatter.T3AlreadyRunningMessage,
            T3AppLauncher.ImportReminderMessage);

        readmeSnapshot.Should().ContainSingle();
        ShouldBeByteForByteUnchanged(readmeSnapshot);
        ShouldBeRenderedWithoutBomOrTokens(manifestPaths);
        var claudeMd = File.ReadAllText(PathUnder(repo, "CLAUDE.md"));
        claudeMd.Should().NotBe(remoteClaudeMd);
        claudeMd.Should().Contain($"You are working on {TestRepositoryName}.");
        Directory.EnumerateFiles(repo, "*", SearchOption.AllDirectories)
            .Should().BeEquivalentTo(manifestPaths.Concat(readmeSnapshot.Keys));

        harness.DescribedCalls.Should().Equal(
        [
            Describe(cwd, "gh", "api", "user", "--jq", ".login"),
            Describe(cwd, "gh", "api", $"repos/{Slug}", "--jq", ".full_name"),
            Describe(cwd, "gh", "repo", "clone", Slug, TestRepositoryName),
            Describe(repo, "git", "remote", "get-url", "origin"),
            .. OriginMainSync(repo),
            .. FinalizationCalls(repo, committed: true),
            Describe(repo, "t3", "app"),
        ]);
        harness.ProcessRunner.CountCalls("gh", "repo", "create").Should().Be(0);
    }

    [Fact]
    public async Task Greenfield_with_force_true_writes_every_manifest_file_with_zero_overwritten()
    {
        var harness = NewHarness();
        var repo = harness.RepositoryDirectory;
        var manifestPaths = ManifestFor(ProjectType).Files.Select(file => PathUnder(repo, file)).ToList();

        var exitCode = await harness.RunAsync(ProjectType, extraArguments: ["--force-overwrite", "true"]);

        exitCode.Should().Be(CliExitCodes.Success);
        harness.StandardError.Should().BeEmpty();
        harness.OutputLines.Should().Equal(
            $"Repository created at {repo}",
            $"Materialized {WebAppFileCount} files.",
            CliOutputFormatter.ChangesCommittedMessage,
            CliOutputFormatter.T3AlreadyRunningMessage,
            T3AppLauncher.ImportReminderMessage);

        Directory.EnumerateFiles(repo, "*", SearchOption.AllDirectories).Should().BeEquivalentTo(manifestPaths);
        ShouldBeRenderedWithoutBomOrTokens(manifestPaths);

        var cwd = harness.Sandbox.WorkingDirectory;
        harness.DescribedCalls.Should().Equal(
        [
            Describe(cwd, "gh", "api", "user", "--jq", ".login"),
            Describe(cwd, "gh", "api", $"repos/{Slug}", "--jq", ".full_name"),
            Describe(cwd, "gh", "repo", "create", "--public", "--clone", "--", TestRepositoryName),
            Describe(repo, "git", "branch", "-M", "main"),
            Describe(repo, "git", "remote", "get-url", "origin"),
            .. FinalizationCalls(repo, committed: true),
            Describe(repo, "t3", "app"),
        ]);
    }

    [Fact]
    public async Task Dirty_working_tree_with_force_true_fails_fast_without_touching_files_or_running_downstream_commands()
    {
        var harness = NewExistingLocalHarness();
        var repo = harness.RepositoryDirectory;
        SeedFiles(repo, new Dictionary<string, string>
        {
            ["CLAUDE.md"] = "# Locally edited CLAUDE.md\n",
            ["README.md"] = "# Existing project\n",
        });
        var before = Snapshot(repo);
        harness.ProcessRunner.On("git", ["status", "--porcelain"], ScriptedProcessRunner.Success(" M CLAUDE.md\n"));

        var exitCode = await harness.RunAsync(ProjectType, extraArguments: ["--force-overwrite", "true"]);

        exitCode.Should().Be(CliExitCodes.ExecutionFailure);
        harness.StandardOutput.Should().BeEmpty();
        var errorLines = harness.StandardError.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
        errorLines.Should().ContainSingle().Which.Should().StartWith("Error [Provisioning.WorkingTreeDirty]:");

        harness.DescribedCalls.Should().Equal(
            Describe(repo, "git", "rev-parse", "--is-inside-work-tree"),
            Describe(repo, "git", "rev-parse", "--show-prefix"),
            Describe(repo, "git", "remote", "get-url", "origin"),
            Describe(repo, "git", "status", "--porcelain"));
        var runner = harness.ProcessRunner;
        runner.CountCalls("git", "fetch").Should().Be(0);
        runner.CountCalls("depviz").Should().Be(0);
        runner.CountCalls("gh", "label").Should().Be(0);
        runner.CountCalls("git", "add").Should().Be(0);
        runner.CountCalls("git", "commit").Should().Be(0);
        runner.CountCalls("git", "push").Should().Be(0);
        runner.CountCalls("t3").Should().Be(0);

        before.Should().HaveCount(2);
        ShouldBeByteForByteUnchanged(before);
        Snapshot(repo).Keys.Should().BeEquivalentTo(before.Keys, "no template file may be written");
    }

    private InProcessCliHarness NewHarness()
    {
        var harness = new InProcessCliHarness();
        _harnesses.Add(harness);
        return harness;
    }

    private InProcessCliHarness NewExistingLocalHarness()
    {
        var harness = NewHarness();
        harness.ScriptCleanExistingClone();
        return harness;
    }

    private static bool IsUnrelated(string repo, string fullPath) =>
        UnrelatedFiles.Keys.Any(relativePath =>
            string.Equals(PathUnder(repo, relativePath), fullPath, StringComparison.OrdinalIgnoreCase));

    private static void ShouldNotProvisionFromGitHub(InProcessCliHarness harness)
    {
        harness.ProcessRunner.CountCalls("gh", "api").Should().Be(0);
        harness.ProcessRunner.CountCalls("gh", "repo", "create").Should().Be(0);
        harness.ProcessRunner.CountCalls("gh", "repo", "clone").Should().Be(0);
    }
}
