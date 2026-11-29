using CreateAiStructure.Domain.Scaffolding;

namespace CreateAiStructure.Application.Orchestration;

/// <summary>
/// The outcome of a complete scaffolding run.
/// </summary>
/// <param name="RepositoryDirectory">The local repository directory.</param>
/// <param name="MaterializedFiles">The paths of the files written into the repository.</param>
/// <param name="StartedT3DesktopApp">Whether the T3 Code desktop app was started.</param>
/// <param name="T3ImportReminder">The reminder shown to the user about importing the repository in T3 Code.</param>
/// <param name="ProvisioningMode">How the repository was provisioned; must be a defined <see cref="RepositoryProvisioningMode"/> value.</param>
/// <param name="SkippedFiles">The paths of the template files skipped because they already existed; must not be null.</param>
/// <param name="CommittedChanges">Whether the scaffolded changes were committed.</param>
/// <remarks>
/// Validation runs only in the constructor. A <see langword="with"/> expression bypasses it; this is accepted (KISS).
/// </remarks>
public sealed record ScaffoldResult(
    string RepositoryDirectory,
    IReadOnlyList<string> MaterializedFiles,
    bool StartedT3DesktopApp,
    string T3ImportReminder,
    RepositoryProvisioningMode ProvisioningMode,
    IReadOnlyList<string> SkippedFiles,
    bool CommittedChanges)
{
    /// <summary>
    /// Initializes a new <see cref="ScaffoldResult"/> for a newly created repository with no skipped files and committed changes.
    /// </summary>
    /// <param name="repositoryDirectory">The local repository directory.</param>
    /// <param name="materializedFiles">The paths of the files written into the repository.</param>
    /// <param name="startedT3DesktopApp">Whether the T3 Code desktop app was started.</param>
    /// <param name="t3ImportReminder">The reminder shown to the user about importing the repository in T3 Code.</param>
    public ScaffoldResult(
        string repositoryDirectory,
        IReadOnlyList<string> materializedFiles,
        bool startedT3DesktopApp,
        string t3ImportReminder)
        : this(
            repositoryDirectory,
            materializedFiles,
            startedT3DesktopApp,
            t3ImportReminder,
            RepositoryProvisioningMode.Created,
            Array.Empty<string>(),
            CommittedChanges: true)
    {
    }

    /// <summary>Gets how the repository was provisioned.</summary>
    public RepositoryProvisioningMode ProvisioningMode { get; init; } = RequireDefined(ProvisioningMode, nameof(ProvisioningMode));

    /// <summary>Gets the paths of the template files skipped because they already existed.</summary>
    public IReadOnlyList<string> SkippedFiles { get; init; } = RequireNotNull(SkippedFiles, nameof(SkippedFiles));

    private static RepositoryProvisioningMode RequireDefined(RepositoryProvisioningMode value, string paramName)
    {
        if (!Enum.IsDefined(value))
        {
            throw new ArgumentOutOfRangeException(paramName, value, "The repository provisioning mode is not defined.");
        }

        return value;
    }

    private static IReadOnlyList<string> RequireNotNull(IReadOnlyList<string> value, string paramName)
    {
        ArgumentNullException.ThrowIfNull(value, paramName);
        return value;
    }
}
