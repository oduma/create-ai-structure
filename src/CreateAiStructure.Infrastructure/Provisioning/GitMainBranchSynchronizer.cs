using CreateAiStructure.Application.Runtime;
using CreateAiStructure.Domain.Common;

namespace CreateAiStructure.Infrastructure.Provisioning;

/// <summary>
/// Synchronizes the local <c>main</c> branch of an existing Git repository with <c>origin/main</c> using only
/// non-destructive Git commands: it fetches <c>origin</c>, checks out (or creates a tracking) <c>main</c> and
/// fast-forwards it. When <c>origin/main</c> does not exist and the repository has no commits yet, the unborn
/// branch is renamed to <c>main</c> instead. Every step fails fast with a structured <see cref="DomainError"/>.
/// </summary>
internal sealed class GitMainBranchSynchronizer
{
    private const string GitTool = "git";
    private const string FetchStep = "git fetch origin";
    private const string CheckoutMainStep = "git checkout main";
    private const string CheckoutTrackStep = "git checkout -b main --track origin/main";
    private const string PullStep = "git pull --ff-only origin main";
    private const string BranchRenameStep = "git branch -M main";

    private readonly IProcessRunner _processRunner;

    /// <summary>Initializes a new instance of the <see cref="GitMainBranchSynchronizer"/> class.</summary>
    /// <param name="processRunner">Runs the external <c>git</c> processes.</param>
    /// <exception cref="ArgumentNullException"><paramref name="processRunner"/> is <see langword="null"/>.</exception>
    public GitMainBranchSynchronizer(IProcessRunner processRunner)
    {
        ArgumentNullException.ThrowIfNull(processRunner);

        _processRunner = processRunner;
    }

    /// <summary>
    /// Brings the local <c>main</c> branch of <paramref name="repositoryDirectory"/> in sync with <c>origin/main</c>.
    /// </summary>
    /// <param name="repositoryDirectory">The root directory of the Git repository to synchronize.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    /// <returns>
    /// A successful <see cref="Result"/> when <c>main</c> is checked out and up to date (or the unborn branch was
    /// renamed to <c>main</c>); otherwise a failure carrying a <see cref="ProvisioningErrorCodes"/> value.
    /// </returns>
    /// <exception cref="ArgumentException"><paramref name="repositoryDirectory"/> is null, empty or whitespace.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> is cancelled.</exception>
    public async Task<Result> SynchronizeAsync(string repositoryDirectory, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryDirectory);
        cancellationToken.ThrowIfCancellationRequested();

        var fetch = await RunAsync(["fetch", "origin"], repositoryDirectory, cancellationToken).ConfigureAwait(false);
        if (!fetch.Succeeded)
        {
            return Fail(ProvisioningErrorCodes.GitFetchFailed, FetchStep, fetch);
        }

        var originMain = await RunAsync(
            ["show-ref", "--verify", "--quiet", "refs/remotes/origin/main"],
            repositoryDirectory,
            cancellationToken).ConfigureAwait(false);

        return originMain.Succeeded
            ? await SyncWithOriginMainAsync(repositoryDirectory, cancellationToken).ConfigureAwait(false)
            : await InitializeUnbornMainAsync(repositoryDirectory, cancellationToken).ConfigureAwait(false);
    }

    private async Task<Result> SyncWithOriginMainAsync(string repositoryDirectory, CancellationToken cancellationToken)
    {
        var localMain = await RunAsync(
            ["show-ref", "--verify", "--quiet", "refs/heads/main"],
            repositoryDirectory,
            cancellationToken).ConfigureAwait(false);

        IReadOnlyList<string> checkoutArguments = localMain.Succeeded
            ? ["checkout", "main"]
            : ["checkout", "-b", "main", "--track", "origin/main"];
        var checkoutStep = localMain.Succeeded ? CheckoutMainStep : CheckoutTrackStep;

        var checkout = await RunAsync(checkoutArguments, repositoryDirectory, cancellationToken).ConfigureAwait(false);
        if (!checkout.Succeeded)
        {
            return Fail(ProvisioningErrorCodes.GitCheckoutFailed, checkoutStep, checkout);
        }

        var pull = await RunAsync(["pull", "--ff-only", "origin", "main"], repositoryDirectory, cancellationToken)
            .ConfigureAwait(false);
        return pull.Succeeded ? Result.Success() : Fail(ProvisioningErrorCodes.GitPullFailed, PullStep, pull);
    }

    private async Task<Result> InitializeUnbornMainAsync(string repositoryDirectory, CancellationToken cancellationToken)
    {
        var head = await RunAsync(["rev-parse", "--verify", "--quiet", "HEAD"], repositoryDirectory, cancellationToken)
            .ConfigureAwait(false);
        if (head.Succeeded)
        {
            return Result.Failure(new DomainError(
                ProvisioningErrorCodes.OriginMainNotFound,
                $"The remote 'origin' has no 'main' branch to sync for repository '{repositoryDirectory}'."));
        }

        var rename = await RunAsync(["branch", "-M", "main"], repositoryDirectory, cancellationToken).ConfigureAwait(false);
        return rename.Succeeded
            ? Result.Success()
            : Fail(ProvisioningErrorCodes.DefaultBranchSetupFailed, BranchRenameStep, rename);
    }

    private Task<ProcessExecutionResult> RunAsync(
        IReadOnlyList<string> arguments,
        string repositoryDirectory,
        CancellationToken cancellationToken) =>
        _processRunner.RunAsync(new ProcessExecutionRequest(GitTool, arguments, repositoryDirectory), cancellationToken);

    private static Result Fail(string code, string step, ProcessExecutionResult result) =>
        Result.Failure(new DomainError(code, SubprocessDiagnostics.Describe(step, result)));
}
