namespace CreateAiStructure.Domain.Scaffolding;

/// <summary>
/// Describes how the target repository was provisioned before scaffolding was applied.
/// </summary>
public enum RepositoryProvisioningMode
{
    /// <summary>A brand-new GitHub repository was created and cloned locally.</summary>
    Created = 0,

    /// <summary>An existing remote repository was cloned and synced to <c>origin/main</c>.</summary>
    ClonedExistingRemote = 1,

    /// <summary>An existing local repository was validated and synced to <c>origin/main</c>.</summary>
    UpdatedExistingLocal = 2,
}
