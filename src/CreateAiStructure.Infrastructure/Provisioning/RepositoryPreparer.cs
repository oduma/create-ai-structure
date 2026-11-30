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
    private const string ShowPrefixStep = "git rev-parse --show-prefix";
    private const string RemoteOriginStep = "git remote get-url origin";
    private const string StatusStep = "git status --porcelain";
    private const string EmptyPlaceholder = "<empty>";
    private const string GhTool = "gh";
    private const string GhApiUserStep = "gh api user";
    private const string RepositoryCloneStep = "gh repo clone";
    private const string RepositoryCreateStep = "gh repo create";
    private const string DefaultBranchStep = "git branch -M main";
    private const string NotFoundMarker = "HTTP 404";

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

        // A non-empty prefix means the directory is a subdirectory of an enclosing repository (e.g. a monorepo);
        // syncing, committing or pushing there would target the wrong repository.
        var prefix = await RunGitAsync(["rev-parse", "--show-prefix"], repositoryDirectory, cancellationToken)
            .ConfigureAwait(false);
        if (!prefix.Succeeded)
        {
            return Fail(ProvisioningErrorCodes.NotAGitRepository, SubprocessDiagnostics.Describe(ShowPrefixStep, prefix));
        }

        if (!string.IsNullOrWhiteSpace(prefix.StandardOutput))
        {
            return Fail(
                ProvisioningErrorCodes.NotAGitRepository,
                $"The directory '{repositoryDirectory}' is inside an enclosing Git repository but is not its root.");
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
            return Result<string>.Failure(new DomainError(
                ProvisioningErrorCodes.RemoteOriginInvalid,
                $"The 'origin' remote URL '{ToDisplayValue(remote.StandardOutput)}' could not be parsed into an owner/repo slug."));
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
    /// Provisions the repository from GitHub: clones the authenticated user's existing repository (FR-5), or creates
    /// it when the lookup reports <c>HTTP 404</c> (FR-6). Any other lookup failure is reported and never falls through
    /// to creation.
    /// </summary>
    private async Task<Result<RepositoryPreparationResult>> ProvisionFromGitHubAsync(
        RepositoryName repositoryName,
        string workingDirectory,
        string childDirectory,
        CancellationToken cancellationToken)
    {
        var owner = await ResolveAuthenticatedOwnerAsync(workingDirectory, cancellationToken).ConfigureAwait(false);
        if (owner.IsFailure)
        {
            return Result<RepositoryPreparationResult>.Failure(owner.Error);
        }

        var reposPath = $"repos/{owner.Value}/{repositoryName.Value}";
        var lookup = await RunGhAsync(["api", reposPath, "--jq", ".full_name"], workingDirectory, cancellationToken)
            .ConfigureAwait(false);
        if (lookup.Succeeded)
        {
            return await CloneExistingRemoteAsync(
                repositoryName,
                owner.Value,
                lookup.StandardOutput,
                workingDirectory,
                childDirectory,
                cancellationToken).ConfigureAwait(false);
        }

        if (lookup.StandardError.Contains(NotFoundMarker, StringComparison.OrdinalIgnoreCase))
        {
            return await CreateRemoteAsync(repositoryName, workingDirectory, childDirectory, cancellationToken)
                .ConfigureAwait(false);
        }

        return Fail(
            ProvisioningErrorCodes.RemoteRepositoryLookupFailed,
            SubprocessDiagnostics.Describe($"gh api {reposPath}", lookup));
    }

    /// <summary>
    /// Resolves the authenticated GitHub login via <c>gh api user</c> and validates it as a safe owner segment.
    /// </summary>
    private async Task<Result<string>> ResolveAuthenticatedOwnerAsync(
        string workingDirectory,
        CancellationToken cancellationToken)
    {
        var user = await RunGhAsync(["api", "user", "--jq", ".login"], workingDirectory, cancellationToken)
            .ConfigureAwait(false);
        if (!user.Succeeded)
        {
            return Result<string>.Failure(new DomainError(
                ProvisioningErrorCodes.GitHubUserLookupFailed,
                SubprocessDiagnostics.Describe(GhApiUserStep, user)));
        }

        var owner = user.StandardOutput.Trim();
        if (!RemoteOriginSlugParser.IsValidSegment(owner))
        {
            return Result<string>.Failure(new DomainError(
                ProvisioningErrorCodes.GitHubUserLookupFailed,
                $"The GitHub login '{ToDisplayValue(user.StandardOutput)}' returned by '{GhApiUserStep}' is not a valid owner name."));
        }

        return Result<string>.Success(owner);
    }

    /// <summary>
    /// FR-5: clones the existing remote named by <paramref name="fullName"/> (which must match
    /// <c>{owner}/{repositoryName}</c> case-insensitively), validates its <c>origin</c> and synchronizes its
    /// <c>main</c> branch.
    /// </summary>
    private async Task<Result<RepositoryPreparationResult>> CloneExistingRemoteAsync(
        RepositoryName repositoryName,
        string owner,
        string fullName,
        string workingDirectory,
        string childDirectory,
        CancellationToken cancellationToken)
    {
        if (!RemoteOriginSlugParser.TryParseSlug(fullName, out var remoteSlug))
        {
            return Fail(
                ProvisioningErrorCodes.RemoteRepositoryLookupFailed,
                $"The repository full name '{ToDisplayValue(fullName)}' returned by GitHub is not a valid owner/repo slug.");
        }

        // A redirect (renamed or transferred repository) must never clone a repository other than the one requested.
        var requestedSlug = $"{owner}/{repositoryName.Value}";
        if (!string.Equals(remoteSlug, requestedSlug, StringComparison.OrdinalIgnoreCase))
        {
            return Fail(
                ProvisioningErrorCodes.RemoteRepositoryLookupFailed,
                $"GitHub resolved '{requestedSlug}' to a different repository '{remoteSlug}'; refusing to clone it.");
        }

        var clone = await RunGhAsync(["repo", "clone", remoteSlug, repositoryName.Value], workingDirectory, cancellationToken)
            .ConfigureAwait(false);
        if (!clone.Succeeded)
        {
            return Fail(ProvisioningErrorCodes.RepositoryCloneFailed, SubprocessDiagnostics.Describe(RepositoryCloneStep, clone));
        }

        if (!_fileSystem.DirectoryExists(childDirectory))
        {
            return CloneDirectoryMissing(childDirectory, RepositoryCloneStep);
        }

        var slug = await ResolveOriginSlugAsync(childDirectory, cancellationToken).ConfigureAwait(false);
        if (slug.IsFailure)
        {
            return Result<RepositoryPreparationResult>.Failure(slug.Error);
        }

        var sync = await _synchronizer.SynchronizeAsync(childDirectory, cancellationToken).ConfigureAwait(false);
        if (sync.IsFailure)
        {
            return Result<RepositoryPreparationResult>.Failure(sync.Error);
        }

        return Result<RepositoryPreparationResult>.Success(new RepositoryPreparationResult(
            childDirectory,
            slug.Value,
            RepositoryProvisioningMode.ClonedExistingRemote));
    }

    /// <summary>
    /// FR-6: creates and clones a new public repository, renames its default branch to <c>main</c> and validates
    /// its <c>origin</c>.
    /// </summary>
    private async Task<Result<RepositoryPreparationResult>> CreateRemoteAsync(
        RepositoryName repositoryName,
        string workingDirectory,
        string childDirectory,
        CancellationToken cancellationToken)
    {
        var create = await RunGhAsync(
            ["repo", "create", "--public", "--clone", "--", repositoryName.Value],
            workingDirectory,
            cancellationToken).ConfigureAwait(false);
        if (!create.Succeeded)
        {
            return Fail(ProvisioningErrorCodes.RepositoryCreateFailed, SubprocessDiagnostics.Describe(RepositoryCreateStep, create));
        }

        if (!_fileSystem.DirectoryExists(childDirectory))
        {
            return CloneDirectoryMissing(childDirectory, RepositoryCreateStep);
        }

        var branch = await RunGitAsync(["branch", "-M", "main"], childDirectory, cancellationToken).ConfigureAwait(false);
        if (!branch.Succeeded)
        {
            return Fail(ProvisioningErrorCodes.DefaultBranchSetupFailed, SubprocessDiagnostics.Describe(DefaultBranchStep, branch));
        }

        var slug = await ResolveOriginSlugAsync(childDirectory, cancellationToken).ConfigureAwait(false);
        if (slug.IsFailure)
        {
            return Result<RepositoryPreparationResult>.Failure(slug.Error);
        }

        return Result<RepositoryPreparationResult>.Success(new RepositoryPreparationResult(
            childDirectory,
            slug.Value,
            RepositoryProvisioningMode.Created));
    }

    private static Result<RepositoryPreparationResult> CloneDirectoryMissing(string childDirectory, string step) =>
        Fail(
            ProvisioningErrorCodes.CloneDirectoryNotFound,
            $"The clone directory '{childDirectory}' was not found after '{step}' succeeded.");

    /// <summary>
    /// Makes raw process output safe to echo in a diagnostic: credentials and control characters (including CR/LF)
    /// are redacted, surrounding whitespace is trimmed, and a blank value is shown as <c>&lt;empty&gt;</c>.
    /// </summary>
    private static string ToDisplayValue(string rawValue)
    {
        var redacted = RemoteUrlRedactor.Redact(rawValue).Trim();
        return redacted.Length == 0 ? EmptyPlaceholder : redacted;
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

    private Task<ProcessExecutionResult> RunGhAsync(
        IReadOnlyList<string> arguments,
        string workingDirectory,
        CancellationToken cancellationToken) =>
        _processRunner.RunAsync(new ProcessExecutionRequest(GhTool, arguments, workingDirectory), cancellationToken);

    private static Result<RepositoryPreparationResult> Fail(string code, string message) =>
        Result<RepositoryPreparationResult>.Failure(new DomainError(code, message));
}
