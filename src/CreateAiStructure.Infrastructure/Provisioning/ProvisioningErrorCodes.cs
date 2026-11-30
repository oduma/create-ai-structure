namespace CreateAiStructure.Infrastructure.Provisioning;

/// <summary>
/// Stable, machine-readable <see cref="Domain.Common.DomainError"/> codes produced by repository provisioning:
/// workspace preparation for new, existing-local and remote repositories, and idempotent finalization.
/// </summary>
internal static class ProvisioningErrorCodes
{
    /// <summary>The working directory the repository should be cloned into does not exist.</summary>
    public const string WorkingDirectoryNotFound = "Provisioning.WorkingDirectoryNotFound";

    /// <summary>A directory or file already exists at the target clone path.</summary>
    public const string TargetDirectoryAlreadyExists = "Provisioning.TargetDirectoryAlreadyExists";

    /// <summary><c>gh repo create</c> exited with a non-zero code.</summary>
    public const string RepositoryCreateFailed = "Provisioning.RepositoryCreateFailed";

    /// <summary>The clone directory is missing after <c>gh repo create --clone</c> reported success.</summary>
    public const string CloneDirectoryNotFound = "Provisioning.CloneDirectoryNotFound";

    /// <summary><c>git branch -M main</c> exited with a non-zero code.</summary>
    public const string DefaultBranchSetupFailed = "Provisioning.DefaultBranchSetupFailed";

    /// <summary><c>git remote get-url origin</c> exited with a non-zero code.</summary>
    public const string RemoteOriginLookupFailed = "Provisioning.RemoteOriginLookupFailed";

    /// <summary>The <c>origin</c> remote URL could not be parsed into an <c>owner/repo</c> slug.</summary>
    public const string RemoteOriginInvalid = "Provisioning.RemoteOriginInvalid";

    /// <summary>The repository directory to finalize does not exist.</summary>
    public const string RepositoryDirectoryNotFound = "Provisioning.RepositoryDirectoryNotFound";

    /// <summary><c>depviz init</c> exited with a non-zero code.</summary>
    public const string DepvizInitFailed = "Provisioning.DepvizInitFailed";

    /// <summary><c>gh label create</c> exited with a non-zero code.</summary>
    public const string LabelCreateFailed = "Provisioning.LabelCreateFailed";

    /// <summary><c>git add --all</c> exited with a non-zero code.</summary>
    public const string GitAddFailed = "Provisioning.GitAddFailed";

    /// <summary><c>git commit</c> exited with a non-zero code.</summary>
    public const string GitCommitFailed = "Provisioning.GitCommitFailed";

    /// <summary><c>git push -u origin main</c> exited with a non-zero code.</summary>
    public const string GitPushFailed = "Provisioning.GitPushFailed";

    /// <summary>A file-system operation (enumerating or inspecting a directory) threw an I/O or access exception.</summary>
    public const string FileSystemAccessFailed = "Provisioning.FileSystemAccessFailed";

    /// <summary>A directory matching the repository name exists in the working directory but is empty.</summary>
    public const string EmptyMatchingWorkingDirectory = "Provisioning.EmptyMatchingWorkingDirectory";

    /// <summary><c>git rev-parse --is-inside-work-tree</c> reported that the directory is not a Git repository.</summary>
    public const string NotAGitRepository = "Provisioning.NotAGitRepository";

    /// <summary><c>git status --porcelain</c> exited with a non-zero code.</summary>
    public const string GitStatusFailed = "Provisioning.GitStatusFailed";

    /// <summary><c>git status --porcelain</c> reported uncommitted changes in the working tree.</summary>
    public const string WorkingTreeDirty = "Provisioning.WorkingTreeDirty";

    /// <summary><c>git fetch origin</c> exited with a non-zero code.</summary>
    public const string GitFetchFailed = "Provisioning.GitFetchFailed";

    /// <summary>The <c>origin/main</c> remote branch does not exist after fetching.</summary>
    public const string OriginMainNotFound = "Provisioning.OriginMainNotFound";

    /// <summary><c>git checkout main</c> exited with a non-zero code.</summary>
    public const string GitCheckoutFailed = "Provisioning.GitCheckoutFailed";

    /// <summary><c>git pull --ff-only origin main</c> exited with a non-zero code.</summary>
    public const string GitPullFailed = "Provisioning.GitPullFailed";

    /// <summary><c>gh api user</c> exited with a non-zero code or returned no login.</summary>
    public const string GitHubUserLookupFailed = "Provisioning.GitHubUserLookupFailed";

    /// <summary><c>gh api repos/{owner}/{repo}</c> exited with a non-zero code or returned an invalid <c>full_name</c>.</summary>
    public const string RemoteRepositoryLookupFailed = "Provisioning.RemoteRepositoryLookupFailed";

    /// <summary><c>gh repo clone</c> exited with a non-zero code.</summary>
    public const string RepositoryCloneFailed = "Provisioning.RepositoryCloneFailed";

    /// <summary><c>git diff --cached --quiet</c> exited with a code other than 0 (no changes) or 1 (changes staged).</summary>
    public const string GitDiffCheckFailed = "Provisioning.GitDiffCheckFailed";
}
