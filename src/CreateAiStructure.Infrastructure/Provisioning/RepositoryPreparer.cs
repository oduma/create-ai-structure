using CreateAiStructure.Application.Provisioning;
using CreateAiStructure.Application.Runtime;
using CreateAiStructure.Domain.Common;
using CreateAiStructure.Domain.Scaffolding;

namespace CreateAiStructure.Infrastructure.Provisioning;

/// <summary>
/// Prepares the target repository for scaffolding. It detects an existing local clone (the working directory itself
/// or a same-named child directory), validates it (Git work tree, parseable <c>origin</c>, clean working tree) and
/// synchronizes its <c>main</c> branch with <c>origin/main</c>; otherwise it provisions the repository from GitHub.
/// Every step fails fast with a structured <see cref="DomainError"/>.
/// </summary>
public sealed class RepositoryPreparer : IRepositoryPreparer
{
    private const string GitTool = "git";
    private const string RevParseStep = "git rev-parse --is-inside-work-tree";
    private const string RemoteOriginStep = "git remote get-url origin";
    private const string StatusStep = "git status --porcelain";
    private const string EmptyPlaceholder = "<empty>";

    private readonly IProcessRunner _processRunner;
    private readonly IFileSystem _fileSystem;
    private readonly GitMainBranchSynchronizer _synchronizer;

    /// <summary>Initializes a new instance of the <see cref="RepositoryPreparer"/> class.</summary>
    /// <param name="processRunner">Runs the external <c>git</c> and <c>gh</c> processes.</param>
    /// <param name="fileSystem">The file system abstraction used to detect an existing local repository.</param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public RepositoryPreparer(IProcessRunner processRunner, IFileSystem fileSystem)
    {
        ArgumentNullException.ThrowIfNull(processRunner);
        ArgumentNullException.ThrowIfNull(fileSystem);

        _processRunner = processRunner;
        _fileSystem = fileSystem;
        _synchronizer = new GitMainBranchSynchronizer(processRunner);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Detection precedence: when the working directory's own name matches <paramref name="repositoryName"/>
    /// (case-insensitively) it is used when non-empty; otherwise a non-empty child directory named after the
    /// repository is used; otherwise the repository is provisioned from GitHub.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="repositoryName"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="workingDirectory"/> is null, empty or whitespace.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> is cancelled.</exception>
    public async Task<Result<RepositoryPreparationResult>> PrepareRepositoryAsync(
        RepositoryName repositoryName,
        string workingDirectory,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(repositoryName);
        ArgumentException.ThrowIfNullOrWhiteSpace(workingDirectory);
        cancellationToken.ThrowIfCancellationRequested();

        if (!_fileSystem.DirectoryExists(workingDirectory))
        {
            return Fail(
                ProvisioningErrorCodes.WorkingDirectoryNotFound,
                $"The working directory '{workingDirectory}' does not exist.");
        }

        var leaf = Path.GetFileName(Path.TrimEndingDirectorySeparator(workingDirectory));
        return string.Equals(leaf, repositoryName.Value, StringComparison.OrdinalIgnoreCase)
            ? await PrepareMatchingWorkingDirectoryAsync(workingDirectory, cancellationToken).ConfigureAwait(false)
            : await PrepareFromParentDirectoryAsync(repositoryName, workingDirectory, cancellationToken).ConfigureAwait(false);
    }

    private async Task<Result<RepositoryPreparationResult>> PrepareMatchingWorkingDirectoryAsync(
        string workingDirectory,
        CancellationToken cancellationToken)
    {
        var hasEntries = HasEntries(workingDirectory);
        if (hasEntries.IsFailure)
        {
            return Result<RepositoryPreparationResult>.Failure(hasEntries.Error);
        }

        if (!hasEntries.Value)
        {
            return Fail(
                ProvisioningErrorCodes.EmptyMatchingWorkingDirectory,
                $"The working directory '{workingDirectory}' is named after the repository but is empty. "
                + "Run the command from its parent directory instead.");
        }

        return await UpdateExistingLocalAsync(workingDirectory, cancellationToken).ConfigureAwait(false);
    }

    private async Task<Result<RepositoryPreparationResult>> PrepareFromParentDirectoryAsync(
        RepositoryName repositoryName,
        string workingDirectory,
        CancellationToken cancellationToken)
    {
        var childDirectory = Path.Combine(workingDirectory, repositoryName.Value);
        if (_fileSystem.FileExists(childDirectory))
        {
            return Fail(
                ProvisioningErrorCodes.TargetDirectoryAlreadyExists,
                $"The target path '{childDirectory}' already exists as a file.");
        }

        if (_fileSystem.DirectoryExists(childDirectory))
        {
            var hasEntries = HasEntries(childDirectory);
            if (hasEntries.IsFailure)
            {
                return Result<RepositoryPreparationResult>.Failure(hasEntries.Error);
            }

            if (hasEntries.Value)
            {
                return await UpdateExistingLocalAsync(childDirectory, cancellationToken).ConfigureAwait(false);
            }
        }

        return await ProvisionFromGitHubAsync(repositoryName, workingDirectory, childDirectory, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Validates the existing local repository (FR-4) and synchronizes its <c>main</c> branch with <c>origin/main</c>.
    /// </summary>
    private async Task<Result<RepositoryPreparationResult>> UpdateExistingLocalAsync(
        string repositoryDirectory,
        CancellationToken cancellationToken)
    {
        var workTree = await RunGitAsync(["rev-parse", "--is-inside-work-tree"], repositoryDirectory, cancellationToken)
            .ConfigureAwait(false);
        if (!workTree.Succeeded)
        {
            return Fail(ProvisioningErrorCodes.NotAGitRepository, SubprocessDiagnostics.Describe(RevParseStep, workTree));
        }

        if (!string.Equals(workTree.StandardOutput.Trim(), "true", StringComparison.OrdinalIgnoreCase))
        {
            return Fail(
                ProvisioningErrorCodes.NotAGitRepository,
                $"The directory '{repositoryDirectory}' is not inside a Git work tree.");
        }

        var slug = await ResolveOriginSlugAsync(repositoryDirectory, cancellationToken).ConfigureAwait(false);
        if (slug.IsFailure)
        {
            return Result<RepositoryPreparationResult>.Failure(slug.Error);
        }

        var clean = await EnsureCleanWorkingTreeAsync(repositoryDirectory, cancellationToken).ConfigureAwait(false);
        if (clean.IsFailure)
        {
            return Result<RepositoryPreparationResult>.Failure(clean.Error);
        }

        var sync = await _synchronizer.SynchronizeAsync(repositoryDirectory, cancellationToken).ConfigureAwait(false);
        if (sync.IsFailure)
        {
            return Result<RepositoryPreparationResult>.Failure(sync.Error);
        }

        return Result<RepositoryPreparationResult>.Success(new RepositoryPreparationResult(
            repositoryDirectory,
            slug.Value,
            RepositoryProvisioningMode.UpdatedExistingLocal));
    }

    /// <summary>
    /// Reads the <c>origin</c> remote URL of <paramref name="repositoryDirectory"/> and parses it into an
    /// <c>owner/repo</c> slug; an unparseable URL is reported with credentials and control characters redacted.
    /// </summary>
    private async Task<Result<string>> ResolveOriginSlugAsync(string repositoryDirectory, CancellationToken cancellationToken)
    {
        var remote = await RunGitAsync(["remote", "get-url", "origin"], repositoryDirectory, cancellationToken)
            .ConfigureAwait(false);
        if (!remote.Succeeded)
        {
            return Result<string>.Failure(new DomainError(
                ProvisioningErrorCodes.RemoteOriginLookupFailed,
                SubprocessDiagnostics.Describe(RemoteOriginStep, remote)));
        }

        if (!RemoteOriginSlugParser.TryParse(remote.StandardOutput, out var slug))
        {
            var redacted = RemoteUrlRedactor.Redact(remote.StandardOutput).Trim();
            var displayValue = redacted.Length == 0 ? EmptyPlaceholder : redacted;
            return Result<string>.Failure(new DomainError(
                ProvisioningErrorCodes.RemoteOriginInvalid,
                $"The 'origin' remote URL '{displayValue}' could not be parsed into an owner/repo slug."));
        }

        return Result<string>.Success(slug);
    }

    private async Task<Result> EnsureCleanWorkingTreeAsync(string repositoryDirectory, CancellationToken cancellationToken)
    {
        var status = await RunGitAsync(["status", "--porcelain"], repositoryDirectory, cancellationToken)
            .ConfigureAwait(false);
        if (!status.Succeeded)
        {
            return Result.Failure(new DomainError(
                ProvisioningErrorCodes.GitStatusFailed,
                SubprocessDiagnostics.Describe(StatusStep, status)));
        }

        if (!string.IsNullOrWhiteSpace(status.StandardOutput))
        {
            return Result.Failure(new DomainError(
                ProvisioningErrorCodes.WorkingTreeDirty,
                $"The repository '{repositoryDirectory}' has uncommitted changes. "
                + "Commit, stash or discard them before running the command again."));
        }

        return Result.Success();
    }

    /// <summary>
    /// Provisions the repository from GitHub (clone an existing remote or create a new one).
    /// </summary>
    /// <remarks>Temporary stub: sub-issue #58 replaces it with the FR-5/FR-6 remote and create paths.</remarks>
    private static Task<Result<RepositoryPreparationResult>> ProvisionFromGitHubAsync(
        RepositoryName repositoryName,
        string workingDirectory,
        string childDirectory,
        CancellationToken cancellationToken)
    {
        _ = (repositoryName, workingDirectory, childDirectory, cancellationToken);
        return Task.FromResult(Fail(
            ProvisioningErrorCodes.RepositoryCreateFailed,
            "Remote repository provisioning is not yet implemented."));
    }

    /// <summary>
    /// Calls <see cref="IFileSystem.HasEntries"/>, translating I/O and access exceptions into a
    /// <see cref="ProvisioningErrorCodes.FileSystemAccessFailed"/> error. Other exceptions propagate.
    /// </summary>
    private Result<bool> HasEntries(string directoryPath)
    {
        try
        {
            return Result<bool>.Success(_fileSystem.HasEntries(directoryPath));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return Result<bool>.Failure(new DomainError(
                ProvisioningErrorCodes.FileSystemAccessFailed,
                $"The directory '{directoryPath}' could not be inspected: {exception.Message}"));
        }
    }

    private Task<ProcessExecutionResult> RunGitAsync(
        IReadOnlyList<string> arguments,
        string repositoryDirectory,
        CancellationToken cancellationToken) =>
        _processRunner.RunAsync(new ProcessExecutionRequest(GitTool, arguments, repositoryDirectory), cancellationToken);

    private static Result<RepositoryPreparationResult> Fail(string code, string message) =>
        Result<RepositoryPreparationResult>.Failure(new DomainError(code, message));
}
