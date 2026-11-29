namespace CreateAiStructure.Application.Provisioning;

/// <summary>
/// The outcome of idempotently finalizing a scaffolded repository.
/// </summary>
/// <param name="CommittedChanges">
/// <see langword="true"/> when staged changes were committed and pushed to <c>origin/main</c>;
/// <see langword="false"/> when the commit and push were skipped cleanly because nothing was staged.
/// </param>
public sealed record RepositoryFinalizationResult(bool CommittedChanges);
