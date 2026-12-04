namespace CreateAiStructure.Application.Templates;

/// <summary>
/// The outcome of incrementally materializing a template manifest into a target directory.
/// </summary>
/// <param name="WrittenFiles">
/// The paths of the files that were written, including any pre-existing files that were overwritten; must not be null.
/// </param>
/// <param name="SkippedFiles">The paths of the files that already existed and were skipped; must not be null.</param>
/// <param name="OverwrittenFiles">
/// The paths of the pre-existing files that were overwritten; a subset of <paramref name="WrittenFiles"/> in the same
/// input order, and empty when not force-overwriting; must not be null.
/// </param>
/// <remarks>
/// Validation runs only in the constructor. A <see langword="with"/> expression bypasses it; this is accepted (KISS).
/// The subset relationship between <see cref="OverwrittenFiles"/> and <see cref="WrittenFiles"/> is a producer
/// contract and is not validated here.
/// </remarks>
public sealed record TemplateMaterializationResult(
    IReadOnlyList<string> WrittenFiles,
    IReadOnlyList<string> SkippedFiles,
    IReadOnlyList<string> OverwrittenFiles)
{
    /// <summary>
    /// Initializes a new <see cref="TemplateMaterializationResult"/> for a run that overwrote no files.
    /// </summary>
    /// <param name="writtenFiles">The paths of the files that were written; must not be null.</param>
    /// <param name="skippedFiles">The paths of the files that already existed and were skipped; must not be null.</param>
    /// <remarks>
    /// <see cref="OverwrittenFiles"/> is set to the shared <see cref="Array.Empty{T}"/> instance so that equal
    /// instances created through this constructor also compare equal and share a hash code.
    /// </remarks>
    public TemplateMaterializationResult(IReadOnlyList<string> writtenFiles, IReadOnlyList<string> skippedFiles)
        : this(writtenFiles, skippedFiles, Array.Empty<string>())
    {
    }

    /// <summary>Gets the paths of the files that were written, including any overwritten files.</summary>
    public IReadOnlyList<string> WrittenFiles { get; init; } = RequireNotNull(WrittenFiles, nameof(WrittenFiles));

    /// <summary>Gets the paths of the files that already existed and were skipped.</summary>
    public IReadOnlyList<string> SkippedFiles { get; init; } = RequireNotNull(SkippedFiles, nameof(SkippedFiles));

    /// <summary>
    /// Gets the paths of the pre-existing files that were overwritten; a subset of <see cref="WrittenFiles"/> in input
    /// order, and empty when not force-overwriting.
    /// </summary>
    public IReadOnlyList<string> OverwrittenFiles { get; init; } = RequireNotNull(OverwrittenFiles, nameof(OverwrittenFiles));

    private static IReadOnlyList<string> RequireNotNull(IReadOnlyList<string> value, string paramName)
    {
        ArgumentNullException.ThrowIfNull(value, paramName);
        return value;
    }
}
