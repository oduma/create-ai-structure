using CreateAiStructure.Domain.Scaffolding;
using CreateAiStructure.Domain.Templates;
using CreateAiStructure.Infrastructure.T3;
using CreateAiStructure.Tests.Shared;
using FluentAssertions;
using Xunit.Abstractions;

namespace CreateAiStructure.Cli.Tests.Publishing;

/// <summary>
/// AC-8/AC-9/AC-10: the single-file, self-contained <c>win-x64</c> publish produces a lone
/// <c>create-ai-structure.exe</c> that runs from an isolated directory with no companion DLLs and no
/// <c>templates/</c> folder, including a full offline scaffold run against <c>.cmd</c> tool shims.
/// </summary>
[Trait("Category", "Publish")]
public sealed class StandalonePublishTests : IClassFixture<StandalonePublishFixture>
{
    private const string RepositoryName = "standalone-demo";

    /// <summary>A manifest file pre-seeded with custom content in the existing-local scenarios.</summary>
    private const string CustomizedTemplateFile = "CLAUDE.md";

    /// <summary>A pre-seeded file that belongs to no template manifest.</summary>
    private const string UnrelatedFile = "README.md";

    private static readonly TimeSpan RunTimeout = TimeSpan.FromMinutes(3);

    private static readonly string[] SupportedTypes = ["webApp", "api", "console", "MAUI"];

    private readonly StandalonePublishFixture _fixture;
    private readonly ITestOutputHelper _output;

    public StandalonePublishTests(StandalonePublishFixture fixture, ITestOutputHelper output)
    {
        _fixture = fixture;
        _output = output;
    }

    [WindowsOnlyFact]
    public void Publish_succeeds_without_warnings()
    {
        _output.WriteLine($"dotnet publish took {_fixture.PublishDuration.TotalSeconds:F1} s.");

        _fixture.PublishExitCode.Should().Be(0, "publish output:{0}{1}", Environment.NewLine, _fixture.PublishOutput);
        _fixture.PublishOutput.Should().NotContainEquivalentOf("warning");
    }

    [WindowsOnlyFact]
    public void Isolated_directory_outside_the_repository_holds_only_the_executable()
    {
        RequirePublishedExecutable();

        var isolated = Path.GetFullPath(_fixture.IsolatedDirectory);
        var repositoryRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(ProjectFile.RepositoryRoot)) + Path.DirectorySeparatorChar;
        isolated.Should().NotStartWithEquivalentOf(repositoryRoot);

        Directory.EnumerateFileSystemEntries(isolated, "*", SearchOption.AllDirectories)
            .Select(Path.GetFileName)
            .Should().Equal(StandalonePublishFixture.ExecutableName);
        Directory.EnumerateFiles(isolated, "*.dll", SearchOption.AllDirectories).Should().BeEmpty();
        Directory.Exists(Path.Combine(isolated, "templates")).Should().BeFalse();
    }

    [WindowsOnlyFact]
    public async Task Help_lists_every_supported_project_type()
    {
        var result = await RunExecutableAsync(["--help"]);

        result.ExitCode.Should().Be(CliExitCodes.Success, "{0}", result.Describe());
        result.StandardOutput.Should().ContainAll(SupportedTypes);
        result.StandardError.Should().BeEmpty();
    }

    [WindowsOnlyFact]
    public async Task Version_prints_the_tool_version()
    {
        var result = await RunExecutableAsync(["--version"]);

        result.ExitCode.Should().Be(CliExitCodes.Success, "{0}", result.Describe());
        result.StandardOutput.Trim().Should().Be("create-ai-structure 1.0.0");
    }

    [WindowsOnlyFact]
    public async Task Unsupported_type_is_a_usage_error_listing_every_supported_type()
    {
        var result = await RunExecutableAsync(["--type", "invalid", "--repo", "demo"]);

        result.ExitCode.Should().Be(CliExitCodes.UsageError, "{0}", result.Describe());
        result.StandardError.Should().Contain("ProjectType.Unsupported").And.ContainAll(SupportedTypes);
    }

    [WindowsOnlyFact]
    public async Task Greenfield_scaffold_creates_the_repository_and_materializes_every_template()
    {
        using var sandbox = new StubToolSandbox();
        var repositoryDirectory = RepositoryDirectoryIn(sandbox);

        var result = await RunScaffoldAsync(sandbox);

        result.ExitCode.Should().Be(CliExitCodes.Success, "{0}", result.Describe());
        result.StandardError.Should().BeEmpty();
        StandardOutputLines(result).Should().Equal(
            [
                $"Repository created at {repositoryDirectory}",
                "Materialized 24 files.",
                CliOutputFormatter.ChangesCommittedMessage,
                CliOutputFormatter.T3AlreadyRunningMessage,
                T3AppLauncher.ImportReminderMessage,
            ],
            "the t3 shim must keep the launcher off its cold-start path; {0}",
            result.Describe());
        result.StandardOutput.Should().NotContain(CliOutputFormatter.T3StartedMessage, "no real T3 Code desktop app may be started");

        WebAppTemplateFiles.Should().HaveCount(24);
        RelativeFiles(repositoryDirectory).Should().BeEquivalentTo(WebAppTemplateFiles);
        await AssertEveryTokenResolvedAsync(repositoryDirectory, WebAppTemplateFiles);
    }

    [WindowsOnlyFact]
    public async Task Existing_local_partial_repository_keeps_existing_files_and_writes_only_the_missing_templates()
    {
        using var sandbox = new StubToolSandbox();
        var repositoryDirectory = SeedExistingLocalRepository(sandbox);
        var seeded = Snapshot(repositoryDirectory);

        var result = await RunScaffoldAsync(sandbox);

        result.ExitCode.Should().Be(CliExitCodes.Success, "{0}", result.Describe());
        result.StandardError.Should().BeEmpty();
        StandardOutputLines(result).Should().Equal(
            [
                $"Reused existing local repository at {repositoryDirectory} (synced with origin/main)",
                "Materialized 23 missing files (1 existing file skipped).",
                CliOutputFormatter.ChangesCommittedMessage,
                CliOutputFormatter.T3AlreadyRunningMessage,
                T3AppLauncher.ImportReminderMessage,
            ],
            "{0}",
            result.Describe());

        AssertUnchanged(repositoryDirectory, seeded);
        RelativeFiles(repositoryDirectory).Should().BeEquivalentTo([.. WebAppTemplateFiles, UnrelatedFile]);
        await AssertEveryTokenResolvedAsync(
            repositoryDirectory,
            WebAppTemplateFiles.Where(file => !string.Equals(file, CustomizedTemplateFile, StringComparison.Ordinal)));
    }

    [WindowsOnlyFact]
    public async Task Existing_local_re_run_with_nothing_missing_is_idempotent()
    {
        using var sandbox = new StubToolSandbox();
        var repositoryDirectory = SeedExistingLocalRepository(sandbox);
        var firstRun = await RunScaffoldAsync(sandbox);
        firstRun.ExitCode.Should().Be(CliExitCodes.Success, "the first run must complete; {0}", firstRun.Describe());
        var afterFirstRun = Snapshot(repositoryDirectory);
        sandbox.HasStagedChanges = false;

        var result = await RunScaffoldAsync(sandbox);

        result.ExitCode.Should().Be(CliExitCodes.Success, "{0}", result.Describe());
        result.StandardError.Should().BeEmpty();
        StandardOutputLines(result).Should().Equal(
            [
                $"Reused existing local repository at {repositoryDirectory} (synced with origin/main)",
                "No missing template files to write (24 existing files skipped).",
                CliOutputFormatter.NoChangesToCommitMessage,
                CliOutputFormatter.T3AlreadyRunningMessage,
                T3AppLauncher.ImportReminderMessage,
            ],
            "{0}",
            result.Describe());

        RelativeFiles(repositoryDirectory).Should().BeEquivalentTo(afterFirstRun.Keys);
        AssertUnchanged(repositoryDirectory, afterFirstRun);
    }

    [WindowsOnlyFact]
    public async Task Dirty_working_tree_fails_before_writing_any_template()
    {
        using var sandbox = new StubToolSandbox { WorkingTreeDirty = true };
        var repositoryDirectory = SeedExistingLocalRepository(sandbox);
        var seeded = Snapshot(repositoryDirectory);

        var result = await RunScaffoldAsync(sandbox);

        result.ExitCode.Should().Be(CliExitCodes.ExecutionFailure, "{0}", result.Describe());
        result.StandardError.Should().Contain("Provisioning.WorkingTreeDirty", "{0}", result.Describe());
        result.StandardOutput.Should().BeEmpty();
        RelativeFiles(repositoryDirectory).Should().BeEquivalentTo(seeded.Keys, "no template file may be written");
        AssertUnchanged(repositoryDirectory, seeded);
    }

    [WindowsOnlyFact]
    public async Task Help_documents_the_force_overwrite_option()
    {
        var result = await RunExecutableAsync(["--help"]);

        result.ExitCode.Should().Be(CliExitCodes.Success, "{0}", result.Describe());
        result.StandardOutput.Should().Contain("--force-overwrite");
        result.StandardError.Should().BeEmpty();
    }

    [WindowsOnlyFact]
    public async Task Invalid_force_overwrite_value_is_a_usage_error()
    {
        var result = await RunExecutableAsync(["--type", "webApp", "--repo", "demo", "--force-overwrite", "invalid"]);

        result.ExitCode.Should().Be(CliExitCodes.UsageError, "{0}", result.Describe());
        result.StandardError.Should().Contain("Cli.InvalidOptionValue", "{0}", result.Describe());
    }

    [WindowsOnlyFact]
    public async Task Existing_local_repository_with_force_overwrite_true_overwrites_the_customized_template()
    {
        using var sandbox = new StubToolSandbox();
        var repositoryDirectory = SeedExistingLocalRepository(sandbox);
        var seeded = Snapshot(repositoryDirectory);

        var result = await RunScaffoldAsync(sandbox, "--force-overwrite", "true");

        result.ExitCode.Should().Be(CliExitCodes.Success, "{0}", result.Describe());
        result.StandardError.Should().BeEmpty();
        StandardOutputLines(result).Should().Equal(
            [
                $"Reused existing local repository at {repositoryDirectory} (synced with origin/main)",
                "Materialized 24 files (1 overwritten).",
                CliOutputFormatter.ChangesCommittedMessage,
                CliOutputFormatter.T3AlreadyRunningMessage,
                T3AppLauncher.ImportReminderMessage,
            ],
            "{0}",
            result.Describe());

        var claudeMd = await File.ReadAllTextAsync(Path.Combine(repositoryDirectory, CustomizedTemplateFile));
        claudeMd.Should().NotContain("My customized CLAUDE.md").And.NotContain("Keep this as-is.").And.NotContain("{{");
        AssertUnchanged(repositoryDirectory, seeded.Where(entry => entry.Key == UnrelatedFile).ToDictionary());
        RelativeFiles(repositoryDirectory).Should().BeEquivalentTo([.. WebAppTemplateFiles, UnrelatedFile]);
        await AssertEveryTokenResolvedAsync(repositoryDirectory, WebAppTemplateFiles);
    }

    [WindowsOnlyFact]
    public async Task Existing_local_repository_with_bare_force_overwrite_skips_the_customized_template()
    {
        using var sandbox = new StubToolSandbox();
        var repositoryDirectory = SeedExistingLocalRepository(sandbox);
        var seeded = Snapshot(repositoryDirectory);

        var result = await RunScaffoldAsync(sandbox, "--force-overwrite");

        result.ExitCode.Should().Be(CliExitCodes.Success, "{0}", result.Describe());
        result.StandardError.Should().BeEmpty();
        StandardOutputLines(result).Should().Equal(
            [
                $"Reused existing local repository at {repositoryDirectory} (synced with origin/main)",
                "Materialized 23 missing files (1 existing file skipped).",
                CliOutputFormatter.ChangesCommittedMessage,
                CliOutputFormatter.T3AlreadyRunningMessage,
                T3AppLauncher.ImportReminderMessage,
            ],
            "{0}",
            result.Describe());

        AssertUnchanged(repositoryDirectory, seeded);
        RelativeFiles(repositoryDirectory).Should().BeEquivalentTo([.. WebAppTemplateFiles, UnrelatedFile]);
    }

    [WindowsOnlyFact]
    public async Task Dirty_working_tree_with_force_overwrite_true_fails_before_touching_any_file()
    {
        using var sandbox = new StubToolSandbox { WorkingTreeDirty = true };
        var repositoryDirectory = SeedExistingLocalRepository(sandbox);
        var seeded = Snapshot(repositoryDirectory);

        var result = await RunScaffoldAsync(sandbox, "--force-overwrite", "true");

        result.ExitCode.Should().Be(CliExitCodes.ExecutionFailure, "{0}", result.Describe());
        result.StandardError.Should().Contain("Provisioning.WorkingTreeDirty", "{0}", result.Describe());
        result.StandardOutput.Should().BeEmpty();
        RelativeFiles(repositoryDirectory).Should().BeEquivalentTo(seeded.Keys, "no template file may be written");
        AssertUnchanged(repositoryDirectory, seeded);
    }

    private static IReadOnlyList<string> WebAppTemplateFiles =>
        TemplateManifest.For(ProjectType.Parse("webApp").Value).Files;

    /// <summary>The repository directory exactly as the executable prints it: the run's current directory plus the name.</summary>
    private static string RepositoryDirectoryIn(StubToolSandbox sandbox) => Path.Combine(sandbox.WorkingDirectory, RepositoryName);

    /// <summary>
    /// Pre-seeds <c>&lt;work&gt;/&lt;repo&gt;</c> with a customized <see cref="CustomizedTemplateFile"/> (a manifest file)
    /// and an <see cref="UnrelatedFile"/> that belongs to no manifest, so the run takes the existing-local path.
    /// </summary>
    private static string SeedExistingLocalRepository(StubToolSandbox sandbox)
    {
        var repositoryDirectory = Directory.CreateDirectory(RepositoryDirectoryIn(sandbox)).FullName;
        File.WriteAllText(Path.Combine(repositoryDirectory, CustomizedTemplateFile), "# My customized CLAUDE.md\r\nKeep this as-is.\r\n");
        File.WriteAllText(Path.Combine(repositoryDirectory, UnrelatedFile), "# standalone-demo\nAn unrelated README.\n");
        return repositoryDirectory;
    }

    private static List<string> StandardOutputLines(ExternalProcessResult result) =>
        [.. result.StandardOutput.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n')];

    /// <summary>Lists every file under <paramref name="directory"/> as a forward-slash path relative to it.</summary>
    private static List<string> RelativeFiles(string directory) =>
        [.. Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
            .Select(file => Path.GetRelativePath(directory, file).Replace(Path.DirectorySeparatorChar, '/'))];

    private static Dictionary<string, byte[]> Snapshot(string directory) =>
        RelativeFiles(directory).ToDictionary(
            file => file,
            file => File.ReadAllBytes(Path.Combine(directory, file)),
            StringComparer.Ordinal);

    private static void AssertUnchanged(string directory, IReadOnlyDictionary<string, byte[]> snapshot)
    {
        foreach (var (file, bytes) in snapshot)
        {
            File.ReadAllBytes(Path.Combine(directory, file)).Should().Equal(bytes, "'{0}' must stay byte-identical", file);
        }
    }

    private static async Task AssertEveryTokenResolvedAsync(string directory, IEnumerable<string> files)
    {
        foreach (var file in files)
        {
            (await File.ReadAllTextAsync(Path.Combine(directory, file)))
                .Should().NotContain("{{", "'{0}' must have every token resolved", file);
        }
    }

    private Task<ExternalProcessResult> RunScaffoldAsync(StubToolSandbox sandbox, params string[] extraArguments) =>
        RunExecutableAsync(["--type", "webApp", "--repo", RepositoryName, .. extraArguments], sandbox);

    private async Task<ExternalProcessResult> RunExecutableAsync(IReadOnlyList<string> arguments)
    {
        using var sandbox = new StubToolSandbox();
        return await RunExecutableAsync(arguments, sandbox);
    }

    /// <summary>
    /// Every invocation runs inside a <see cref="StubToolSandbox"/>: shim-only <c>PATH</c>, no GitHub credentials, sandboxed
    /// <c>gh</c> config and install directories, and a non-existent T3 desktop override, never the developer's real environment.
    /// </summary>
    private async Task<ExternalProcessResult> RunExecutableAsync(IReadOnlyList<string> arguments, StubToolSandbox sandbox)
    {
        RequirePublishedExecutable();

        return await ExternalProcess.RunAsync(
            _fixture.ExecutablePath,
            arguments,
            sandbox.WorkingDirectory,
            RunTimeout,
            sandbox.Environment);
    }

    private void RequirePublishedExecutable() =>
        File.Exists(_fixture.ExecutablePath).Should().BeTrue(
            "the publish must have produced the executable; publish output:{0}{1}", Environment.NewLine, _fixture.PublishOutput);
}
