using CreateAiStructure.Application.Runtime;
using CreateAiStructure.Cli.Tests.EndToEnd.TestSupport;
using CreateAiStructure.Domain.Scaffolding;
using CreateAiStructure.Domain.Templates;
using CreateAiStructure.Domain.Workflow;
using CreateAiStructure.Infrastructure.T3;
using FluentAssertions;
using NSubstitute;
using static CreateAiStructure.Cli.Tests.EndToEnd.TestSupport.InProcessCliHarness;

namespace CreateAiStructure.Cli.Tests.EndToEnd;

/// <summary>
/// AC-4 (greenfield, <c>Created</c>): runs the real composition root against the real embedded templates and real disk
/// I/O inside an isolated temp sandbox. Only the process boundary (<see cref="IProcessRunner"/>,
/// <see cref="IDetachedProcessLauncher"/>) and the process-wide environment (<see cref="IEnvironmentProvider"/>) are
/// replaced, so no network, git or GUI is used.
/// </summary>
public sealed class InProcessScaffoldTests : IDisposable
{
    private readonly InProcessCliHarness _harness = new();

    public void Dispose() => _harness.Dispose();

    public static TheoryData<string, int> ProjectTypes => new()
    {
        { "webApp", 24 },
        { "MAUI", 23 },
    };

    [Theory]
    [MemberData(nameof(ProjectTypes))]
    public async Task Scaffold_run_succeeds_end_to_end_and_reports_the_summary(string type, int expectedFileCount)
    {
        var manifest = ManifestFor(type);
        manifest.Files.Should().HaveCount(expectedFileCount, "the AC-4 file count must match the domain manifest");

        var exitCode = await _harness.RunAsync(type);

        exitCode.Should().Be(CliExitCodes.Success);
        _harness.StandardError.Should().BeEmpty();
        _harness.OutputLines.Should().Equal(
            $"Repository created at {_harness.RepositoryDirectory}",
            $"Materialized {expectedFileCount} files.",
            CliOutputFormatter.ChangesCommittedMessage,
            CliOutputFormatter.T3AlreadyRunningMessage,
            T3AppLauncher.ImportReminderMessage);
    }

    [Theory]
    [MemberData(nameof(ProjectTypes))]
    public async Task Scaffold_run_writes_exactly_the_manifest_files_rendered_without_bom_or_tokens(string type, int expectedFileCount)
    {
        var manifest = ManifestFor(type);

        await _harness.RunSuccessfullyAsync(type);

        var expectedPaths = manifest.Files.Select(file => PathUnder(_harness.RepositoryDirectory, file)).ToList();
        Directory.EnumerateFiles(_harness.RepositoryDirectory, "*", SearchOption.AllDirectories)
            .Should().BeEquivalentTo(expectedPaths)
            .And.HaveCount(expectedFileCount);
        ShouldBeRenderedWithoutBomOrTokens(expectedPaths);
    }

    [Theory]
    [MemberData(nameof(ProjectTypes))]
    public async Task Scaffold_run_renders_claude_md_with_the_repository_name_and_project_type_lists(string type, int expectedFileCount)
    {
        _ = expectedFileCount;
        var manifest = ManifestFor(type);
        var otherTypeOnlyFiles = ProjectType.All
            .Where(other => other != manifest.ProjectType)
            .SelectMany(other => TemplateManifest.For(other).Files)
            .Except(manifest.Files, StringComparer.Ordinal)
            .ToList();

        await _harness.RunSuccessfullyAsync(type);

        var claudeMd = (await File.ReadAllTextAsync(PathUnder(_harness.RepositoryDirectory, "CLAUDE.md"))).ReplaceLineEndings("\n");
        claudeMd.Should().StartWith($"# {TestRepositoryName} - Master AI Agent Directives");
        claudeMd.Should().Contain($"You are working on {TestRepositoryName}.");
        claudeMd.Should().Contain(string.Join("\n", manifest.ConstitutionFiles));
        claudeMd.Should().Contain(string.Join("\n", manifest.AgentFiles));
        otherTypeOnlyFiles.Should().NotBeEmpty();
        foreach (var foreignFile in otherTypeOnlyFiles)
        {
            claudeMd.Should().NotContain(foreignFile, "'{0}' belongs to another project type", foreignFile);
        }
    }

    [Theory]
    [MemberData(nameof(ProjectTypes))]
    public async Task Scaffold_run_invokes_the_twelve_pipeline_stages_in_order_on_the_warm_path(string type, int expectedFileCount)
    {
        _ = expectedFileCount;

        await _harness.RunSuccessfullyAsync(type);

        var cwd = _harness.Sandbox.WorkingDirectory;
        var repo = _harness.RepositoryDirectory;
        List<string> expected =
        [
            Describe(cwd, "gh", "api", "user", "--jq", ".login"),
            Describe(cwd, "gh", "api", $"repos/{ScriptedProcessRunner.RemoteOwner}/{TestRepositoryName}", "--jq", ".full_name"),
            Describe(cwd, "gh", "repo", "create", "--public", "--clone", "--", TestRepositoryName),
            Describe(repo, "git", "branch", "-M", "main"),
            Describe(repo, "git", "remote", "get-url", "origin"),
            .. FinalizationCalls(repo, committed: true),
            Describe(repo, "t3", "app"),
        ];

        _harness.DescribedCalls.Should().Equal(expected);
        _harness.ProcessRunner.CountCalls("gh", "label", "create").Should().Be(WorkflowLabelCatalog.All.Count);
        _harness.ProcessRunner.Invocations.Single(invocation => invocation.Request.Arguments.SequenceEqual(["diff", "--cached", "--quiet"]))
            .Result.ExitCode.Should().Be(1, "staged changes drive the commit and push");
        _harness.DetachedLauncher.DidNotReceiveWithAnyArgs().StartDetached(default!);
    }

    [Fact]
    public async Task Scaffold_run_cleans_up_its_sandbox_on_dispose()
    {
        await _harness.RunSuccessfullyAsync("webApp");
        Directory.Exists(_harness.RepositoryDirectory).Should().BeTrue();

        _harness.Dispose();

        Directory.Exists(_harness.Sandbox.Root).Should().BeFalse();
    }
}
