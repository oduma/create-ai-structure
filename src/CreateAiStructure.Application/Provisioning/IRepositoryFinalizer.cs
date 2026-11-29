using CreateAiStructure.Domain.Common;
using CreateAiStructure.Domain.Workflow;

namespace CreateAiStructure.Application.Provisioning;

/// <summary>
/// Idempotently finalizes a scaffolded repository so it can be safely re-run.
/// </summary>
public interface IRepositoryFinalizer
{
    /// <summary>
    /// Ensures the workflow labels exist, then commits and pushes staged changes to <c>origin/main</c>,
    /// skipping the commit and push cleanly when nothing is staged.
    /// </summary>
    /// <param name="repositoryDirectory">The local clone directory.</param>
    /// <param name="labels">The workflow labels to ensure.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    /// <returns>
    /// A successful result indicating whether changes were committed, or a failure describing why.
    /// </returns>
    Task<Result<RepositoryFinalizationResult>> FinalizeIdempotentlyAsync(
        string repositoryDirectory,
        IReadOnlyList<WorkflowLabelDefinition> labels,
        CancellationToken cancellationToken = default);
}
