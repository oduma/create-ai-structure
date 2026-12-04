using CreateAiStructure.Application.Orchestration;
using CreateAiStructure.Domain.Common;
using CreateAiStructure.Domain.Scaffolding;

namespace CreateAiStructure.Cli;

/// <summary>Builds the user-facing text lines written by <see cref="CliRunner"/>.</summary>
public static class CliOutputFormatter
{
    /// <summary>The message written to stderr when the operation is cancelled.</summary>
    public const string CancelledMessage = "Operation cancelled.";

    /// <summary>The T3 status line when the desktop app was started by this run.</summary>
    public const string T3StartedMessage = "Started the T3 Code desktop app.";

    /// <summary>The T3 status line when the desktop app was already running.</summary>
    public const string T3AlreadyRunningMessage = "T3 Code desktop app was already running.";

    /// <summary>The commit status line when this run committed and pushed scaffold changes.</summary>
    public const string ChangesCommittedMessage = "Committed and pushed scaffold changes to origin/main.";

    /// <summary>The commit status line when this run had no changes to commit.</summary>
    public const string NoChangesToCommitMessage = "No new changes to commit; repository is already up to date.";

    /// <summary>Formats the version line: <c>create-ai-structure &lt;version&gt;</c>.</summary>
    /// <param name="version">The version text.</param>
    /// <returns>The version line.</returns>
    public static string FormatVersion(string version) => $"create-ai-structure {version}";

    /// <summary>Formats an error line: <c>Error [&lt;Code&gt;]: &lt;Message&gt;</c>.</summary>
    /// <param name="error">The error to format.</param>
    /// <returns>The error line.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="error"/> is null.</exception>
    public static string FormatError(DomainError error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return $"Error [{error.Code}]: {error.Message}";
    }

    /// <summary>Formats the five success summary lines for a completed scaffold run.</summary>
    /// <param name="result">The scaffold outcome.</param>
    /// <returns>
    /// The provisioning, written/skipped file count, commit status, T3 status and import reminder lines, in that order.
    /// </returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="result"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown when <paramref name="result"/> carries an undefined <see cref="RepositoryProvisioningMode"/>.
    /// </exception>
    public static IReadOnlyList<string> FormatSuccess(ScaffoldResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        return
        [
            FormatProvisioning(result),
            FormatMaterialization(
                result.MaterializedFiles.Count, result.SkippedFiles.Count, result.OverwrittenFiles.Count),
            result.CommittedChanges ? ChangesCommittedMessage : NoChangesToCommitMessage,
            result.StartedT3DesktopApp ? T3StartedMessage : T3AlreadyRunningMessage,
            result.T3ImportReminder,
        ];
    }

    private static string FormatProvisioning(ScaffoldResult result) => result.ProvisioningMode switch
    {
        RepositoryProvisioningMode.Created => $"Repository created at {result.RepositoryDirectory}",
        RepositoryProvisioningMode.ClonedExistingRemote =>
            $"Cloned existing remote repository to {result.RepositoryDirectory} (synced with origin/main)",
        RepositoryProvisioningMode.UpdatedExistingLocal =>
            $"Reused existing local repository at {result.RepositoryDirectory} (synced with origin/main)",
        _ => throw new ArgumentOutOfRangeException(
            nameof(result), result.ProvisioningMode, "The repository provisioning mode is not defined."),
    };

    private static string FormatMaterialization(int written, int skipped, int overwritten)
    {
        if (written == 0)
        {
            return $"No missing template files to write ({Files(skipped, "existing ")} skipped).";
        }

        if (overwritten > 0)
        {
            return skipped == 0
                ? $"Materialized {Files(written)} ({overwritten} overwritten)."
                : $"Materialized {Files(written)} ({overwritten} overwritten, {Files(skipped, "existing ")} skipped).";
        }

        if (skipped == 0)
        {
            return $"Materialized {Files(written)}.";
        }

        return $"Materialized {Files(written, "missing ")} ({Files(skipped, "existing ")} skipped).";
    }

    private static string Files(int count, string qualifier = "") =>
        $"{count} {qualifier}{(count == 1 ? "file" : "files")}";
}
