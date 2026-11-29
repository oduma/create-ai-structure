using CreateAiStructure.Domain.Scaffolding;

namespace CreateAiStructure.Application.Provisioning;

/// <summary>
/// The local directory, GitHub slug and provisioning mode of a repository prepared for scaffolding.
/// </summary>
/// <param name="RepositoryDirectory">The local clone directory; must not be null, empty or whitespace.</param>
/// <param name="RepositorySlug">The GitHub <c>owner/name</c> slug; must not be null, empty or whitespace.</param>
/// <param name="Mode">How the repository was provisioned; must be a defined <see cref="RepositoryProvisioningMode"/> value.</param>
/// <remarks>
/// Validation runs only in the constructor. A <see langword="with"/> expression bypasses it; this is accepted (KISS).
/// </remarks>
public sealed record RepositoryPreparationResult(
    string RepositoryDirectory,
    string RepositorySlug,
    RepositoryProvisioningMode Mode)
{
    /// <summary>Gets the local clone directory.</summary>
    public string RepositoryDirectory { get; init; } = RequireText(RepositoryDirectory, nameof(RepositoryDirectory));

    /// <summary>Gets the GitHub <c>owner/name</c> slug.</summary>
    public string RepositorySlug { get; init; } = RequireText(RepositorySlug, nameof(RepositorySlug));

    /// <summary>Gets how the repository was provisioned.</summary>
    public RepositoryProvisioningMode Mode { get; init; } = RequireDefined(Mode, nameof(Mode));

    private static string RequireText(string value, string paramName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, paramName);
        return value;
    }

    private static RepositoryProvisioningMode RequireDefined(RepositoryProvisioningMode value, string paramName)
    {
        if (!Enum.IsDefined(value))
        {
            throw new ArgumentOutOfRangeException(paramName, value, "The repository provisioning mode is not defined.");
        }

        return value;
    }
}
