using CreateAiStructure.Application.Provisioning;
using CreateAiStructure.Application.Runtime;
using CreateAiStructure.Domain.Common;
using CreateAiStructure.Domain.Workflow;
using CreateAiStructure.Infrastructure.Provisioning;
using FluentAssertions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace CreateAiStructure.Infrastructure.Tests.Provisioning;

public class RepositoryFinalizerTests
{
    private const string CommitMessage = "chore: initialize AI workflow structure";

    private static readonly string RepositoryDirectory =
        Path.Combine(Path.GetTempPath(), "car-repository-finalizer-tests", "my-repo");

    private static readonly string[] DepvizArguments = ["init"];
    private static readonly string[] AddArguments = ["add", "--all"];
    private static readonly string[] DiffArguments = ["diff", "--cached", "--quiet"];
    private static readonly string[] CommitArguments = ["commit", "-m", CommitMessage];
    private static readonly string[] PushArguments = ["push", "-u", "origin", "main"];

    private static readonly ProcessExecutionResult Ok = new(0, string.Empty, string.Empty);
    private static readonly ProcessExecutionResult DiffNoChanges = new(0, string.Empty, string.Empty);
    private static readonly ProcessExecutionResult DiffHasChanges = new(1, string.Empty, string.Empty);

    private readonly IProcessRunner _runner = Substitute.For<IProcessRunner>();
    private readonly IFileSystem _fileSystem = Substitute.For<IFileSystem>();

    // ----- helpers -------------------------------------------------------------------------

    private RepositoryFinalizer CreateSut() => new(_runner, _fileSystem);

    private static IReadOnlyList<WorkflowLabelDefinition> Catalog => WorkflowLabelCatalog.All;

    private static string[] LabelArguments(WorkflowLabelDefinition label) =>
        ["label", "create", "--color", label.ColorHex, "--description", label.Description, "--force", "--", label.Name];

    private static bool Matches(ProcessExecutionRequest request, string fileName, string[] arguments) =>
        request.FileName == fileName
        && request.Arguments.SequenceEqual(arguments)
        && request.WorkingDirectory == RepositoryDirectory;

    private static ProcessExecutionRequest IsDepviz() =>
        Arg.Is<ProcessExecutionRequest>(r => Matches(r, "depviz", DepvizArguments));

    private static ProcessExecutionRequest IsLabel(WorkflowLabelDefinition label)
    {
        var arguments = LabelArguments(label);
        return Arg.Is<ProcessExecutionRequest>(r => Matches(r, "gh", arguments));
    }

    private static ProcessExecutionRequest IsAnyLabel() =>
        Arg.Is<ProcessExecutionRequest>(r => r.FileName == "gh");

    private static ProcessExecutionRequest IsAnyGit() =>
        Arg.Is<ProcessExecutionRequest>(r => r.FileName == "git");

    private static ProcessExecutionRequest IsAdd() =>
        Arg.Is<ProcessExecutionRequest>(r => Matches(r, "git", AddArguments));

    private static ProcessExecutionRequest IsDiff() =>
        Arg.Is<ProcessExecutionRequest>(r => Matches(r, "git", DiffArguments));

    private static ProcessExecutionRequest IsCommit() =>
        Arg.Is<ProcessExecutionRequest>(r => Matches(r, "git", CommitArguments));

    private static ProcessExecutionRequest IsAnyCommit() =>
        Arg.Is<ProcessExecutionRequest>(r => r.FileName == "git" && r.Arguments.Count > 0 && r.Arguments[0] == "commit");

    private static ProcessExecutionRequest IsPush() =>
        Arg.Is<ProcessExecutionRequest>(r => Matches(r, "git", PushArguments));

    private static ProcessExecutionRequest IsAnyPush() =>
        Arg.Is<ProcessExecutionRequest>(r => r.FileName == "git" && r.Arguments.Count > 0 && r.Arguments[0] == "push");

    private void GivenDirectoryExists() =>
        _fileSystem.DirectoryExists(RepositoryDirectory).Returns(true);

    private void GivenEverythingSucceeds(ProcessExecutionResult? diffOutcome = null)
    {
        GivenDirectoryExists();
        _runner.RunAsync(Arg.Any<ProcessExecutionRequest>(), Arg.Any<CancellationToken>()).Returns(Ok);
        _runner.RunAsync(IsDiff(), Arg.Any<CancellationToken>()).Returns(diffOutcome ?? DiffHasChanges);
    }

    private List<ProcessExecutionRequest> CaptureRequests()
    {
        var requests = new List<ProcessExecutionRequest>();
        _runner.When(r => r.RunAsync(Arg.Any<ProcessExecutionRequest>(), Arg.Any<CancellationToken>()))
            .Do(call => requests.Add(call.Arg<ProcessExecutionRequest>()));
        return requests;
    }

    private Task<Result<RepositoryFinalizationResult>> ActAsync(
        IReadOnlyList<WorkflowLabelDefinition>? labels = null,
        CancellationToken cancellationToken = default) =>
        CreateSut().FinalizeIdempotentlyAsync(RepositoryDirectory, labels ?? Catalog, cancellationToken);

    private void ShouldNotHaveRunAnything() =>
        _runner.DidNotReceiveWithAnyArgs().RunAsync(default!, default);

    private static void ShouldBeExactly(ProcessExecutionRequest request, string fileName, params string[] arguments)
    {
        request.FileName.Should().Be(fileName);
        request.Arguments.Should().Equal(arguments);
        request.WorkingDirectory.Should().Be(RepositoryDirectory);
    }

    // ----- contract ------------------------------------------------------------------------

    [Fact]
    public void Implements_IRepositoryFinalizer()
    {
        CreateSut().Should().BeAssignableTo<IRepositoryFinalizer>();
    }

    // ----- constructor guards --------------------------------------------------------------

    [Fact]
    public void Constructor_throws_when_process_runner_is_null()
    {
        var act = () => new RepositoryFinalizer(null!, _fileSystem);

        act.Should().Throw<ArgumentNullException>().WithParameterName("processRunner");
    }

    [Fact]
    public void Constructor_throws_when_file_system_is_null()
    {
        var act = () => new RepositoryFinalizer(_runner, null!);

        act.Should().Throw<ArgumentNullException>().WithParameterName("fileSystem");
    }

    // ----- argument guards -----------------------------------------------------------------

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Throws_when_repository_directory_is_null_empty_or_whitespace(string? repositoryDirectory)
    {
        var act = () => CreateSut().FinalizeIdempotentlyAsync(repositoryDirectory!, Catalog);

        await act.Should().ThrowAsync<ArgumentException>().WithParameterName("repositoryDirectory");
        _fileSystem.ReceivedCalls().Should().BeEmpty();
        ShouldNotHaveRunAnything();
    }

    [Fact]
    public async Task Throws_when_labels_is_null()
    {
        var act = () => CreateSut().FinalizeIdempotentlyAsync(RepositoryDirectory, null!);

        await act.Should().ThrowAsync<ArgumentNullException>().WithParameterName("labels");
        _fileSystem.ReceivedCalls().Should().BeEmpty();
        ShouldNotHaveRunAnything();
    }

    [Fact]
    public async Task Throws_when_labels_contains_a_null_element()
    {
        WorkflowLabelDefinition[] labels = [Catalog[0], null!, Catalog[1]];

        var act = () => CreateSut().FinalizeIdempotentlyAsync(RepositoryDirectory, labels);

        var assertion = await act.Should().ThrowAsync<ArgumentException>().WithParameterName("labels");
        assertion.Which.Should().NotBeOfType<ArgumentNullException>();
        assertion.Which.Message.Should().StartWith("The label list must not contain null elements.");
        _fileSystem.ReceivedCalls().Should().BeEmpty();
        ShouldNotHaveRunAnything();
    }

    [Fact]
    public async Task Throws_when_token_is_already_cancelled()
    {
        GivenEverythingSucceeds();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var act = () => ActAsync(cancellationToken: cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        _fileSystem.ReceivedCalls().Should().BeEmpty();
        ShouldNotHaveRunAnything();
    }

    // ----- pre-flight ----------------------------------------------------------------------

    [Fact]
    public async Task Fails_with_RepositoryDirectoryNotFound_when_repository_directory_is_missing()
    {
        _fileSystem.DirectoryExists(RepositoryDirectory).Returns(false);

        var result = await ActAsync();

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(ProvisioningErrorCodes.RepositoryDirectoryNotFound);
        result.Error.Code.Should().Be("Provisioning.RepositoryDirectoryNotFound");
        result.Error.Message.Should().Be($"The repository directory '{RepositoryDirectory}' does not exist.");
        _fileSystem.Received(1).DirectoryExists(RepositoryDirectory);
        ShouldNotHaveRunAnything();
    }

    // ----- ordering ------------------------------------------------------------------------

    [Fact]
    public async Task Empty_labels_with_nothing_staged_runs_exactly_depviz_add_and_diff()
    {
        GivenEverythingSucceeds(DiffNoChanges);
        var requests = CaptureRequests();
        using var cts = new CancellationTokenSource();
        var token = cts.Token;

        var result = await ActAsync(Array.Empty<WorkflowLabelDefinition>(), token);

        result.IsSuccess.Should().BeTrue();
        result.Value.CommittedChanges.Should().BeFalse();
        requests.Should().HaveCount(3);
        ShouldBeExactly(requests[0], "depviz", "init");
        ShouldBeExactly(requests[1], "git", "add", "--all");
        ShouldBeExactly(requests[2], "git", "diff", "--cached", "--quiet");
        Received.InOrder(() =>
        {
            _runner.RunAsync(IsDepviz(), token);
            _runner.RunAsync(IsAdd(), token);
            _runner.RunAsync(IsDiff(), token);
        });
        await _runner.DidNotReceive().RunAsync(IsAnyLabel(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Catalog_labels_with_staged_changes_run_every_exact_command_in_order()
    {
        GivenEverythingSucceeds(DiffHasChanges);
        var requests = CaptureRequests();
        using var cts = new CancellationTokenSource();
        var token = cts.Token;

        var result = await ActAsync(Catalog, token);

        result.IsSuccess.Should().BeTrue();
        result.Value.CommittedChanges.Should().BeTrue();
        requests.Should().HaveCount(13);
        ShouldBeExactly(requests[0], "depviz", "init");
        for (var i = 0; i < Catalog.Count; i++)
        {
            ShouldBeExactly(requests[1 + i], "gh", LabelArguments(Catalog[i]));
        }

        requests.Skip(1).Take(8).Select(r => r.Arguments[^1]).Should().Equal(
            "epic",
            "status:backlog",
            "status:in-progress",
            "stage:po-spec",
            "stage:ready-for-arch",
            "stage:implementing",
            "stage:qa",
            "stage:human-review");
        ShouldBeExactly(requests[9], "git", "add", "--all");
        ShouldBeExactly(requests[10], "git", "diff", "--cached", "--quiet");
        ShouldBeExactly(requests[11], "git", "commit", "-m", "chore: initialize AI workflow structure");
        ShouldBeExactly(requests[12], "git", "push", "-u", "origin", "main");
        requests.Should().OnlyContain(r => r.WorkingDirectory == RepositoryDirectory);
        await _runner.ReceivedWithAnyArgs(13).RunAsync(default!, default);
        await _runner.DidNotReceive().RunAsync(Arg.Any<ProcessExecutionRequest>(), Arg.Is<CancellationToken>(t => t != token));
        _fileSystem.Received(1).DirectoryExists(RepositoryDirectory);
    }

    [Fact]
    public async Task Passes_label_values_through_unchanged()
    {
        GivenEverythingSucceeds();
        var custom = WorkflowLabelDefinition.Create("custom label", "abcdef", "Some description with spaces").Value;

        var result = await ActAsync([custom]);

        result.IsSuccess.Should().BeTrue();
        await _runner.Received(1).RunAsync(
            Arg.Is<ProcessExecutionRequest>(r => Matches(
                r,
                "gh",
                new[] { "label", "create", "--color", "ABCDEF", "--description", "Some description with spaces", "--force", "--", "custom label" })),
            Arg.Any<CancellationToken>());
        await _runner.ReceivedWithAnyArgs(6).RunAsync(default!, default);
    }

    // ----- diff branching ------------------------------------------------------------------

    [Fact]
    public async Task Diff_exit_0_skips_commit_and_push_and_reports_no_committed_changes()
    {
        GivenEverythingSucceeds(DiffNoChanges);

        var result = await ActAsync();

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().Be(new RepositoryFinalizationResult(false));
        result.Value.CommittedChanges.Should().BeFalse();
        await _runner.Received(1).RunAsync(IsDiff(), Arg.Any<CancellationToken>());
        await _runner.DidNotReceive().RunAsync(IsAnyCommit(), Arg.Any<CancellationToken>());
        await _runner.DidNotReceive().RunAsync(IsAnyPush(), Arg.Any<CancellationToken>());
        await _runner.ReceivedWithAnyArgs(11).RunAsync(default!, default);
    }

    [Fact]
    public async Task Diff_exit_1_commits_with_single_argument_message_then_pushes_and_reports_committed_changes()
    {
        GivenEverythingSucceeds(DiffHasChanges);
        var requests = CaptureRequests();

        var result = await ActAsync();

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().Be(new RepositoryFinalizationResult(true));
        result.Value.CommittedChanges.Should().BeTrue();

        var commit = requests.Single(r => r.Arguments.Count > 0 && r.Arguments[0] == "commit");
        commit.Arguments.Should().HaveCount(3);
        commit.Arguments[1].Should().Be("-m");
        commit.Arguments[2].Should().Be("chore: initialize AI workflow structure");
        commit.Arguments[2].Should().NotContain("\"");

        Received.InOrder(() =>
        {
            _runner.RunAsync(IsAdd(), Arg.Any<CancellationToken>());
            _runner.RunAsync(IsDiff(), Arg.Any<CancellationToken>());
            _runner.RunAsync(IsCommit(), Arg.Any<CancellationToken>());
            _runner.RunAsync(IsPush(), Arg.Any<CancellationToken>());
        });
        await _runner.Received(1).RunAsync(IsCommit(), Arg.Any<CancellationToken>());
        await _runner.Received(1).RunAsync(IsPush(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(128)]
    [InlineData(2)]
    [InlineData(-1)]
    public async Task Diff_with_unexpected_exit_code_fails_with_GitDiffCheckFailed_without_commit_or_push(int exitCode)
    {
        var failure = new ProcessExecutionResult(exitCode, "diff stdout", "fatal: diff problem\n");
        GivenEverythingSucceeds(failure);

        var result = await ActAsync();

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(ProvisioningErrorCodes.GitDiffCheckFailed);
        result.Error.Code.Should().Be("Provisioning.GitDiffCheckFailed");
        result.Error.Message.Should().Be(SubprocessDiagnostics.Describe("git diff --cached --quiet", failure));
        result.Error.Message.Should().Contain($"git diff --cached --quiet failed with exit code {exitCode}: fatal: diff problem");
        await _runner.DidNotReceive().RunAsync(IsAnyCommit(), Arg.Any<CancellationToken>());
        await _runner.DidNotReceive().RunAsync(IsAnyPush(), Arg.Any<CancellationToken>());
        await _runner.ReceivedWithAnyArgs(11).RunAsync(default!, default);
    }

    // ----- fail-fast -----------------------------------------------------------------------

    public enum Step
    {
        Depviz,
        FirstLabel,
        MiddleLabel,
        Add,
        Diff,
        Commit,
        Push,
    }

    private const int MiddleLabelIndex = 3;

    private static ProcessExecutionRequest IsStep(Step step) => step switch
    {
        Step.Depviz => IsDepviz(),
        Step.FirstLabel => IsLabel(Catalog[0]),
        Step.MiddleLabel => IsLabel(Catalog[MiddleLabelIndex]),
        Step.Add => IsAdd(),
        Step.Diff => IsDiff(),
        Step.Commit => IsCommit(),
        Step.Push => IsPush(),
        _ => throw new ArgumentOutOfRangeException(nameof(step)),
    };

    /// <summary>The number of runner calls made up to and including <paramref name="step"/> with the full catalog.</summary>
    private static int CallsThrough(Step step) => step switch
    {
        Step.Depviz => 1,
        Step.FirstLabel => 2,
        Step.MiddleLabel => 2 + MiddleLabelIndex,
        Step.Add => 10,
        Step.Diff => 11,
        Step.Commit => 12,
        Step.Push => 13,
        _ => throw new ArgumentOutOfRangeException(nameof(step)),
    };

    /// <summary>The label indexes that must never run once <paramref name="step"/> stops the pipeline.</summary>
    private static IEnumerable<int> LabelsAfter(Step step) => step switch
    {
        Step.Depviz => Enumerable.Range(0, Catalog.Count),
        Step.FirstLabel => Enumerable.Range(1, Catalog.Count - 1),
        Step.MiddleLabel => Enumerable.Range(MiddleLabelIndex + 1, Catalog.Count - MiddleLabelIndex - 1),
        _ => [],
    };

    private static IEnumerable<Step> StepsAfter(Step step) => step switch
    {
        Step.Depviz or Step.FirstLabel or Step.MiddleLabel => [Step.Add, Step.Diff, Step.Commit, Step.Push],
        Step.Add => [Step.Diff, Step.Commit, Step.Push],
        Step.Diff => [Step.Commit, Step.Push],
        Step.Commit => [Step.Push],
        _ => [],
    };

    [Theory]
    [InlineData(Step.Depviz, "Provisioning.DepvizInitFailed", "depviz init")]
    [InlineData(Step.FirstLabel, "Provisioning.LabelCreateFailed", "gh label create for label 'epic'")]
    [InlineData(Step.MiddleLabel, "Provisioning.LabelCreateFailed", "gh label create for label 'stage:po-spec'")]
    [InlineData(Step.Add, "Provisioning.GitAddFailed", "git add --all")]
    [InlineData(Step.Commit, "Provisioning.GitCommitFailed", "git commit")]
    [InlineData(Step.Push, "Provisioning.GitPushFailed", "git push -u origin main")]
    public async Task Fails_fast_with_the_step_error_code_and_diagnostic_message(Step step, string expectedCode, string stepDescription)
    {
        GivenEverythingSucceeds(DiffHasChanges);
        var failure = new ProcessExecutionResult(7, "step stdout", "  step stderr detail  \n");
        _runner.RunAsync(IsStep(step), Arg.Any<CancellationToken>()).Returns(failure);

        var result = await ActAsync();

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(expectedCode);
        result.Error.Message.Should().Be(SubprocessDiagnostics.Describe(stepDescription, failure));
        result.Error.Message.Should().Contain($"{stepDescription} failed with exit code 7: step stderr detail");
        await _runner.ReceivedWithAnyArgs(CallsThrough(step)).RunAsync(default!, default);
        await _runner.Received(1).RunAsync(IsStep(step), Arg.Any<CancellationToken>());
        foreach (var index in LabelsAfter(step))
        {
            await _runner.DidNotReceive().RunAsync(IsLabel(Catalog[index]), Arg.Any<CancellationToken>());
        }

        foreach (var later in StepsAfter(step))
        {
            await _runner.DidNotReceive().RunAsync(IsStep(later), Arg.Any<CancellationToken>());
        }
    }

    [Fact]
    public async Task Middle_label_failure_reports_the_failing_label_name_after_earlier_labels_ran_in_order()
    {
        GivenEverythingSucceeds();
        var middle = Catalog[MiddleLabelIndex];
        var failure = new ProcessExecutionResult(4, string.Empty, string.Empty);
        _runner.RunAsync(IsLabel(middle), Arg.Any<CancellationToken>()).Returns(failure);

        var result = await ActAsync();

        result.Error.Code.Should().Be(ProvisioningErrorCodes.LabelCreateFailed);
        result.Error.Message.Should().Be(
            "gh label create for label 'stage:po-spec' failed with exit code 4: No diagnostic output was captured.");
        Received.InOrder(() =>
        {
            _runner.RunAsync(IsDepviz(), Arg.Any<CancellationToken>());
            for (var i = 0; i <= MiddleLabelIndex; i++)
            {
                _runner.RunAsync(IsLabel(Catalog[i]), Arg.Any<CancellationToken>());
            }
        });
        await _runner.DidNotReceive().RunAsync(IsAnyGit(), Arg.Any<CancellationToken>());
    }

    // ----- cancellation (AC-7) -------------------------------------------------------------

    [Theory]
    [InlineData(Step.Depviz)]
    [InlineData(Step.FirstLabel)]
    [InlineData(Step.MiddleLabel)]
    [InlineData(Step.Add)]
    [InlineData(Step.Diff)]
    [InlineData(Step.Commit)]
    [InlineData(Step.Push)]
    public async Task Propagates_OperationCanceledException_thrown_at_any_step(Step step)
    {
        GivenEverythingSucceeds(DiffHasChanges);
        _runner.RunAsync(IsStep(step), Arg.Any<CancellationToken>())
            .ThrowsAsync(new OperationCanceledException());

        var act = () => ActAsync();

        await act.Should().ThrowAsync<OperationCanceledException>();
        await _runner.ReceivedWithAnyArgs(CallsThrough(step)).RunAsync(default!, default);
        foreach (var index in LabelsAfter(step))
        {
            await _runner.DidNotReceive().RunAsync(IsLabel(Catalog[index]), Arg.Any<CancellationToken>());
        }

        foreach (var later in StepsAfter(step))
        {
            await _runner.DidNotReceive().RunAsync(IsStep(later), Arg.Any<CancellationToken>());
        }
    }
}
