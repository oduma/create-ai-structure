using CreateAiStructure.Domain.Common;
using CreateAiStructure.Domain.Templates;

namespace CreateAiStructure.Application.Templates;

/// <summary>
/// Renders and writes the manifest files that do not already exist in a target directory, optionally overwriting the
/// manifest files that do.
/// </summary>
public interface IIncrementalTemplateMaterializer
{
    /// <summary>
    /// Renders and writes every manifest file that does not already exist; existing files are reported as skipped
    /// and are never overwritten.
    /// </summary>
    /// <param name="manifest">The files to materialize.</param>
    /// <param name="context">The values used to replace the template tokens.</param>
    /// <param name="targetDirectory">The directory the files are written into.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    /// <returns>
    /// A successful result with the paths of the written and skipped files, or a failure describing why.
    /// </returns>
    Task<Result<TemplateMaterializationResult>> MaterializeMissingAsync(
        TemplateManifest manifest,
        TemplateRenderContext context,
        string targetDirectory,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Renders and writes every manifest file that does not already exist and, when
    /// <paramref name="forceOverwrite"/> is <see langword="true"/>, also re-renders and overwrites every manifest file
    /// that already exists. Files outside the manifest are never touched.
    /// </summary>
    /// <param name="manifest">The files to materialize.</param>
    /// <param name="context">The values used to replace the template tokens.</param>
    /// <param name="targetDirectory">The directory the files are written into.</param>
    /// <param name="forceOverwrite">
    /// <see langword="false"/> to skip existing manifest files untouched (identical to the overload without this
    /// parameter); <see langword="true"/> to overwrite them with freshly rendered content.
    /// </param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    /// <returns>
    /// A successful result whose <see cref="TemplateMaterializationResult.WrittenFiles"/> lists every written file
    /// (created or overwritten), whose <see cref="TemplateMaterializationResult.SkippedFiles"/> lists the existing
    /// files left untouched (always empty when <paramref name="forceOverwrite"/> is <see langword="true"/>), and whose
    /// <see cref="TemplateMaterializationResult.OverwrittenFiles"/> lists the subset of written files that already
    /// existed (always empty when <paramref name="forceOverwrite"/> is <see langword="false"/>), each in manifest
    /// order; or a failure describing why.
    /// </returns>
    Task<Result<TemplateMaterializationResult>> MaterializeMissingAsync(
        TemplateManifest manifest,
        TemplateRenderContext context,
        string targetDirectory,
        bool forceOverwrite,
        CancellationToken cancellationToken = default);
}
