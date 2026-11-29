using CreateAiStructure.Domain.Common;
using CreateAiStructure.Domain.Templates;

namespace CreateAiStructure.Application.Templates;

/// <summary>
/// Renders and writes only the manifest files that do not already exist in a target directory.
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
}
