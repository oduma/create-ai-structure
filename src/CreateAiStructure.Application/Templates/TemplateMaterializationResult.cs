namespace CreateAiStructure.Application.Templates;

/// <summary>
/// The outcome of incrementally materializing a template manifest into a target directory.
/// </summary>
/// <param name="WrittenFiles">The paths of the files that were written; must not be null.</param>
/// <param name="SkippedFiles">The paths of the files that already existed and were skipped; must not be null.</param>
/// <remarks>
/// Validation runs only in the constructor. A <see langword="with"/> expression bypasses it; this is accepted (KISS).
/// </remarks>
public sealed record TemplateMaterializationResult(IReadOnlyList<string> WrittenFiles, IReadOnlyList<string> SkippedFiles)
{
    /// <summary>Gets the paths of the files that were written.</summary>
    public IReadOnlyList<string> WrittenFiles { get; init; } = RequireNotNull(WrittenFiles, nameof(WrittenFiles));

    /// <summary>Gets the paths of the files that already existed and were skipped.</summary>
    public IReadOnlyList<string> SkippedFiles { get; init; } = RequireNotNull(SkippedFiles, nameof(SkippedFiles));

    private static IReadOnlyList<string> RequireNotNull(IReadOnlyList<string> value, string paramName)
    {
        ArgumentNullException.ThrowIfNull(value, paramName);
        return value;
    }
}
