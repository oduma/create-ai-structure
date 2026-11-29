using CreateAiStructure.Domain.Common;
using CreateAiStructure.Domain.Scaffolding;

namespace CreateAiStructure.Application.Provisioning;

/// <summary>
/// Prepares the target repository for scaffolding by creating, cloning or syncing it as appropriate.
/// </summary>
public interface IRepositoryPreparer
{
    /// <summary>
    /// Prepares the repository in the working directory and reports how it was provisioned.
    /// </summary>
    /// <param name="repositoryName">The validated repository name.</param>
    /// <param name="workingDirectory">The directory the repository is prepared in.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    /// <returns>
    /// A successful result with the repository directory, slug and provisioning mode, or a failure describing why.
    /// </returns>
    Task<Result<RepositoryPreparationResult>> PrepareRepositoryAsync(
        RepositoryName repositoryName,
        string workingDirectory,
        CancellationToken cancellationToken = default);
}
