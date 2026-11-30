using CreateAiStructure.Application.Provisioning;
using CreateAiStructure.Application.Runtime;
using CreateAiStructure.Domain.Common;
using CreateAiStructure.Domain.Scaffolding;
using CreateAiStructure.Domain.Workflow;

namespace CreateAiStructure.Infrastructure.Provisioning;

/// <summary>
/// Idempotently finalizes a scaffolded repository: initializes depviz, ensures the workflow labels exist and, only
/// when changes are staged, commits and pushes them to <c>origin/main</c>. Every step fails fast with a structured
/// <see cref="DomainError"/>, so the finalization can safely be re-run against an already-finalized repository.
/// </summary>
public sealed class RepositoryFinalizer : IRepositoryFinalizer
{
    private const string GhTool = "gh";
    private const string GitTool = "git";
    private const string DepvizTool = "depviz";
    private const string DepvizInitStep = "depviz init";
    private const string GitAddStep = "git add --all";
    private const string GitDiffStep = "git diff --cached --quiet";
    private const string GitCommitStep = "git commit";
    private const string GitPushStep = "git push -u origin main";
    private const string InitialCommitMessage = "chore: initialize AI workflow structure";
    private const int DiffNoChangesExitCode = 0;
    private const int DiffHasChangesExitCode = 1;

    private static readonly FinalizeStep[] CommitAndPushSteps =
    [
        new(GitTool, ["commit", "-m", InitialCommitMessage], ProvisioningErrorCodes.GitCommitFailed, GitCommitStep),
        new(GitTool, ["push", "-u", "origin", "main"], ProvisioningErrorCodes.GitPushFailed, GitPushStep),
    ];

    private readonly IProcessRunner _processRunner;
    private readonly IFileSystem _fileSystem;

    /// <summary>Initializes a new instance of the <see cref="RepositoryFinalizer"/> class.</summary>
    /// <param name="processRunner">Runs the external <c>depviz</c>, <c>gh</c> and <c>git</c> processes.</param>
    /// <param name="fileSystem">The file system abstraction used for the pre-flight directory check.</param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public RepositoryFinalizer(IProcessRunner processRunner, IFileSystem fileSystem)
    {
        ArgumentNullException.ThrowIfNull(processRunner);
        ArgumentNullException.ThrowIfNull(fileSystem);

        _processRunner = processRunner;
        _fileSystem = fileSystem;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Runs, in order and fail-fast, inside <paramref name="repositoryDirectory"/>: <c>depviz init</c>, one
    /// <c>gh label create --force</c> per label (input order), <c>git add --all</c> and
    /// <c>git diff --cached --quiet</c>. Exit code 0 from the diff means nothing is staged and finalization ends
    /// without committing; exit code 1 means changes are staged, so the initial <c>git commit</c> and
    /// <c>git push -u origin main</c> follow; any other exit code is reported as a failure.
    /// </remarks>
    /// <exception cref="ArgumentException">
    /// <paramref name="repositoryDirectory"/> is null, empty or whitespace, or <paramref name="labels"/> contains a
    /// <see langword="null"/> element.
    /// </exception>
    /// <exception cref="ArgumentNullException"><paramref name="labels"/> is <see langword="null"/>.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> is cancelled.</exception>
    public async Task<Result<RepositoryFinalizationResult>> FinalizeIdempotentlyAsync(
        string repositoryDirectory,
        IReadOnlyList<WorkflowLabelDefinition> labels,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryDirectory);
        ArgumentNullException.ThrowIfNull(labels);
        foreach (var label in labels)
        {
            if (label is null)
            {
                throw new ArgumentException("The label list must not contain null elements.", nameof(labels));
            }
        }

        cancellationToken.ThrowIfCancellationRequested();

        if (!_fileSystem.DirectoryExists(repositoryDirectory))
        {
            return Fail(
                ProvisioningErrorCodes.RepositoryDirectoryNotFound,
                $"The repository directory '{repositoryDirectory}' does not exist.");
        }

        var preparation = await RunStepsAsync(BuildPreparationSteps(labels), repositoryDirectory, cancellationToken)
            .ConfigureAwait(false);
        if (preparation is not null)
        {
            return Result<RepositoryFinalizationResult>.Failure(preparation);
        }

        return await CommitStagedChangesAsync(repositoryDirectory, cancellationToken).ConfigureAwait(false);
    }

    private async Task<Result<RepositoryFinalizationResult>> CommitStagedChangesAsync(
        string repositoryDirectory,
        CancellationToken cancellationToken)
    {
        var diff = await RunAsync(GitTool, ["diff", "--cached", "--quiet"], repositoryDirectory, cancellationToken)
            .ConfigureAwait(false);
        switch (diff.ExitCode)
        {
            case DiffNoChangesExitCode:
                return Result<RepositoryFinalizationResult>.Success(new RepositoryFinalizationResult(false));
            case DiffHasChangesExitCode:
                break;
            default:
                return Fail(ProvisioningErrorCodes.GitDiffCheckFailed, SubprocessDiagnostics.Describe(GitDiffStep, diff));
        }

        var commit = await RunStepsAsync(CommitAndPushSteps, repositoryDirectory, cancellationToken).ConfigureAwait(false);
        return commit is null
            ? Result<RepositoryFinalizationResult>.Success(new RepositoryFinalizationResult(true))
            : Result<RepositoryFinalizationResult>.Failure(commit);
    }

    /// <summary>Runs <paramref name="steps"/> in order and returns the error of the first failing step, if any.</summary>
    private async Task<DomainError?> RunStepsAsync(
        IEnumerable<FinalizeStep> steps,
        string repositoryDirectory,
        CancellationToken cancellationToken)
    {
        foreach (var step in steps)
        {
            var outcome = await RunAsync(step.FileName, step.Arguments, repositoryDirectory, cancellationToken)
                .ConfigureAwait(false);
            if (!outcome.Succeeded)
            {
                return new DomainError(step.ErrorCode, SubprocessDiagnostics.Describe(step.Description, outcome));
            }
        }

        return null;
    }

    private Task<ProcessExecutionResult> RunAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        string repositoryDirectory,
        CancellationToken cancellationToken) =>
        _processRunner.RunAsync(new ProcessExecutionRequest(fileName, arguments, repositoryDirectory), cancellationToken);

    private static List<FinalizeStep> BuildPreparationSteps(IReadOnlyList<WorkflowLabelDefinition> labels)
    {
        List<FinalizeStep> steps = [new(DepvizTool, ["init"], ProvisioningErrorCodes.DepvizInitFailed, DepvizInitStep)];
        foreach (var label in labels)
        {
            steps.Add(new FinalizeStep(
                GhTool,
                ["label", "create", "--color", label.ColorHex, "--description", label.Description, "--force", "--", label.Name],
                ProvisioningErrorCodes.LabelCreateFailed,
                $"gh label create for label '{label.Name}'"));
        }

        steps.Add(new FinalizeStep(GitTool, ["add", "--all"], ProvisioningErrorCodes.GitAddFailed, GitAddStep));
        return steps;
    }

    private static Result<RepositoryFinalizationResult> Fail(string code, string message) =>
        Result<RepositoryFinalizationResult>.Failure(new DomainError(code, message));

    /// <summary>One external command of the finalization pipeline and how its failure is reported.</summary>
    /// <param name="FileName">The executable to run.</param>
    /// <param name="Arguments">The argument list passed verbatim to the executable.</param>
    /// <param name="ErrorCode">The <see cref="ProvisioningErrorCodes"/> value reported when the command fails.</param>
    /// <param name="Description">The human-readable step name used in the FR-6 diagnostic message.</param>
    private sealed record FinalizeStep(string FileName, IReadOnlyList<string> Arguments, string ErrorCode, string Description);
}
