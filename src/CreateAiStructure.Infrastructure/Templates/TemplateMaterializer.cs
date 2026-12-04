using CreateAiStructure.Application.Runtime;
using CreateAiStructure.Application.Templates;
using CreateAiStructure.Domain.Common;
using CreateAiStructure.Domain.Templates;

namespace CreateAiStructure.Infrastructure.Templates;

/// <summary>
/// Materializes a <see cref="TemplateManifest"/> into a target directory in two phases (Epic #2 FR-4, Epic #43,
/// Epic #75): a pre-flight phase that validates and renders every file in memory with zero writes, then a write phase.
/// </summary>
/// <remarks>
/// <para>
/// Three modes share the same pre-flight and write phases:
/// <list type="bullet">
/// <item><description>
/// <see cref="MaterializeAsync(TemplateManifest, TemplateRenderContext, string, CancellationToken)"/> (strict) fails
/// with <c>TemplateMaterializer.TargetFileAlreadyExists</c> when any destination already exists.
/// </description></item>
/// <item><description>
/// <see cref="MaterializeMissingAsync(TemplateManifest, TemplateRenderContext, string, CancellationToken)"/>, or
/// <see cref="MaterializeMissingAsync(TemplateManifest, TemplateRenderContext, string, bool, CancellationToken)"/>
/// with <c>forceOverwrite: false</c> (incremental skip), reports existing destinations as skipped without reading,
/// rendering or overwriting them, writes only the missing files, and creates no directory and writes nothing when
/// every file already exists. <c>OverwrittenFiles</c> is always empty.
/// </description></item>
/// <item><description>
/// <see cref="MaterializeMissingAsync(TemplateManifest, TemplateRenderContext, string, bool, CancellationToken)"/>
/// with <c>forceOverwrite: true</c> (incremental overwrite) reads, renders and overwrites existing manifest destinations
/// in place alongside the missing ones, reporting every written file in <c>WrittenFiles</c> and the pre-existing subset
/// in <c>OverwrittenFiles</c>; <c>SkippedFiles</c> is always empty. Files outside the manifest are never touched, and
/// a failure anywhere in the pre-flight phase leaves every existing file untouched.
/// </description></item>
/// </list>
/// </para>
/// <para>
/// Both incremental modes reject a target root that is an existing file with
/// <c>TemplateMaterializer.InvalidTargetDirectory</c>. Before reading a missing file they reject a destination that is
/// an existing directory (<c>TemplateMaterializer.TargetPathIsDirectory</c>) and a destination whose ancestor beneath
/// the target root is an existing file (<c>TemplateMaterializer.AncestorPathIsFile</c>, nearest ancestor first); an
/// existing destination is an existing file (per IFileSystem.FileExists) and needs neither probe. They map an
/// <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/> thrown by any existence probe to
/// <c>TemplateMaterializer.FileSystemAccessFailed</c> naming the inspected path.
/// </para>
/// <para>
/// The pre-flight phase rejects unsafe template paths, two template paths that resolve to the same destination
/// (compared case-insensitively on every OS, <c>TemplateMaterializer.DuplicateDestination</c>; checked before any
/// existence probe), and, in strict mode, destinations that already exist, before any directory is created or any
/// file is written or overwritten. Cancellation is never mapped to a failure result: an
/// <see cref="OperationCanceledException"/> always propagates to the caller.
/// </para>
/// <para>
/// Frozen <see cref="IFileSystem"/> boundary: all filesystem access goes through <see cref="IFileSystem"/>; this class
/// makes no direct <c>System.IO.File</c> or <c>System.IO.Directory</c> calls. Path-string guarantees (normalization,
/// containment, duplicate detection) and <see cref="IFileSystem"/>-level guarantees (existence probes, skip/refuse
/// decisions, write-failure mapping) are enforced here.
/// </para>
/// <para>
/// Reparse-point protection (issue #81, Epic #76): in all three modes, immediately after a destination is resolved and
/// before any existence probe, read or render, the destination and then each ancestor strictly beneath the target
/// root (nearest first) are probed with <see cref="IFileSystem.IsReparsePoint"/>. A symlink or junction at any of
/// those paths fails with <see cref="ReparsePointNotAllowed"/> naming the offending path and template path, before any
/// directory is created or any file is written; an existing destination that is a reparse point is therefore rejected
/// rather than skipped or overwritten. The target root itself and the paths above it are never probed. Probe failures
/// map to <c>TemplateMaterializer.FileSystemAccessFailed</c>.
/// </para>
/// <para>
/// Safe write mode (issue #81): every missing destination is written with <c>overwrite: false</c>, so the
/// <see cref="IFileSystem"/> implementation creates it exclusively (<c>FileMode.CreateNew</c>) and a file or link that
/// appears between the pre-flight check and the write fails the write instead of being followed. Only a destination
/// that already existed during the pre-flight phase of force-overwrite mode is written with <c>overwrite: true</c>,
/// for which the <see cref="IFileSystem"/> implementation refuses to write through a reparse point.
/// </para>
/// </remarks>
public sealed class TemplateMaterializer : ITemplateMaterializer, IIncrementalTemplateMaterializer
{
    private const string TargetDirectoryRequiredCode = "TemplateMaterializer.TargetDirectoryRequired";
    private const string InvalidTargetDirectoryCode = "TemplateMaterializer.InvalidTargetDirectory";
    private const string DuplicateDestinationCode = "TemplateMaterializer.DuplicateDestination";
    private const string TargetFileAlreadyExistsCode = "TemplateMaterializer.TargetFileAlreadyExists";
    private const string WriteFailedCode = "TemplateMaterializer.WriteFailed";
    private const string TargetPathIsDirectoryCode = "TemplateMaterializer.TargetPathIsDirectory";
    private const string AncestorPathIsFileCode = "TemplateMaterializer.AncestorPathIsFile";
    private const string FileSystemAccessFailedCode = "TemplateMaterializer.FileSystemAccessFailed";

    /// <summary>
    /// The error code returned when a destination, or an ancestor of it strictly beneath the target root, is a reparse
    /// point (symlink or junction).
    /// </summary>
    public const string ReparsePointNotAllowed = "TemplateMaterializer.ReparsePointNotAllowed";

    /// <summary>
    /// The exception types <see cref="Path.GetFullPath(string)"/> raises for a target directory it cannot normalize.
    /// A type table keeps the catch filter free of per-type conditional branches.
    /// </summary>
    private static readonly Type[] InvalidTargetDirectoryExceptionTypes =
    [
        typeof(ArgumentException),
        typeof(NotSupportedException),
        typeof(PathTooLongException),
    ];

    private readonly ITemplateResourceProvider _resourceProvider;
    private readonly ITemplateRenderer _renderer;
    private readonly IFileSystem _fileSystem;

    /// <summary>Creates a materializer over the given ports.</summary>
    /// <param name="resourceProvider">Reads raw template content.</param>
    /// <param name="renderer">Renders template tokens.</param>
    /// <param name="fileSystem">Performs every filesystem check and write.</param>
    /// <exception cref="ArgumentNullException">Thrown when any argument is null.</exception>
    public TemplateMaterializer(ITemplateResourceProvider resourceProvider, ITemplateRenderer renderer, IFileSystem fileSystem)
    {
        ArgumentNullException.ThrowIfNull(resourceProvider);
        ArgumentNullException.ThrowIfNull(renderer);
        ArgumentNullException.ThrowIfNull(fileSystem);

        _resourceProvider = resourceProvider;
        _renderer = renderer;
        _fileSystem = fileSystem;
    }

    /// <inheritdoc />
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="manifest"/> or <paramref name="context"/> is null.</exception>
    /// <exception cref="OperationCanceledException">Thrown when <paramref name="cancellationToken"/> is cancelled.</exception>
    public Task<Result<IReadOnlyList<string>>> MaterializeAsync(
        TemplateManifest manifest,
        TemplateRenderContext context,
        string targetDirectory,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(manifest);

        return MaterializeAsync(manifest.Files, context, targetDirectory, cancellationToken);
    }

    /// <inheritdoc />
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="manifest"/> or <paramref name="context"/> is null.</exception>
    /// <exception cref="OperationCanceledException">Thrown when <paramref name="cancellationToken"/> is cancelled.</exception>
    public Task<Result<TemplateMaterializationResult>> MaterializeMissingAsync(
        TemplateManifest manifest,
        TemplateRenderContext context,
        string targetDirectory,
        CancellationToken cancellationToken = default) =>
        MaterializeMissingAsync(manifest, context, targetDirectory, forceOverwrite: false, cancellationToken);

    /// <inheritdoc />
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="manifest"/> or <paramref name="context"/> is null.</exception>
    /// <exception cref="OperationCanceledException">Thrown when <paramref name="cancellationToken"/> is cancelled.</exception>
    public Task<Result<TemplateMaterializationResult>> MaterializeMissingAsync(
        TemplateManifest manifest,
        TemplateRenderContext context,
        string targetDirectory,
        bool forceOverwrite,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(manifest);

        return MaterializeMissingAsync(manifest.Files, context, targetDirectory, forceOverwrite, cancellationToken);
    }

    /// <summary>
    /// Materializes <paramref name="relativePaths"/> into <paramref name="targetDirectory"/>. The public overload
    /// delegates here with <see cref="TemplateManifest.Files"/>; tests use this seam to supply unsafe paths.
    /// </summary>
    /// <param name="relativePaths">The forward-slash relative template paths, in write order.</param>
    /// <param name="context">The values used to replace the template tokens.</param>
    /// <param name="targetDirectory">The directory the files are written into.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    /// <returns>
    /// The full paths of the written files in input order, or the first failure encountered. Two paths that resolve to
    /// the same destination (ignoring case) fail with <c>TemplateMaterializer.DuplicateDestination</c> before any write.
    /// </returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="context"/> is null.</exception>
    /// <exception cref="OperationCanceledException">Thrown when <paramref name="cancellationToken"/> is cancelled.</exception>
    internal async Task<Result<IReadOnlyList<string>>> MaterializeAsync(
        IReadOnlyList<string> relativePaths,
        TemplateRenderContext context,
        string targetDirectory,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();

        var root = NormalizeTargetDirectory(targetDirectory);
        if (root.IsFailure)
        {
            return Result<IReadOnlyList<string>>.Failure(root.Error);
        }

        // Phase A: validate, read and render every file in memory. No directory is created and nothing is written.
        // Destinations are compared case-insensitively on every OS so that two paths differing only by case can never
        // both be written (they would collide on case-insensitive filesystems).
        var pendingWrites = new List<PendingWrite>(relativePaths.Count);
        var destinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var relativePath in relativePaths)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var destination = ResolveUniqueDestination(root.Value, relativePath, destinations);
            if (destination.IsFailure)
            {
                return Result<IReadOnlyList<string>>.Failure(destination.Error);
            }

            var noReparsePoint = EnsureNoReparsePoint(root.Value, destination.Value, relativePath);
            if (noReparsePoint.IsFailure)
            {
                return Result<IReadOnlyList<string>>.Failure(noReparsePoint.Error);
            }

            if (_fileSystem.FileExists(destination.Value))
            {
                return Fail<IReadOnlyList<string>>(
                    TargetFileAlreadyExistsCode,
                    $"Target file '{destination.Value}' already exists; refusing to overwrite '{relativePath}'.");
            }

            var content = await _resourceProvider.ReadTemplateAsync(relativePath, cancellationToken);
            if (content.IsFailure)
            {
                return Result<IReadOnlyList<string>>.Failure(content.Error);
            }

            pendingWrites.Add(new PendingWrite(destination.Value, _renderer.Render(content.Value, context), Overwrite: false));
        }

        // Phase B: create parent directories and write the rendered files in order.
        var written = await WritePendingAsync(pendingWrites, cancellationToken);
        return written.IsSuccess
            ? Result<IReadOnlyList<string>>.Success(Array.AsReadOnly(written.Value))
            : Result<IReadOnlyList<string>>.Failure(written.Error);
    }

    /// <summary>
    /// Incrementally materializes <paramref name="relativePaths"/> into <paramref name="targetDirectory"/>: existing
    /// destinations are skipped without being read, rendered or overwritten, and only missing files are written.
    /// Equivalent to the force-overwrite seam with <c>forceOverwrite: false</c>; tests use this seam to supply unsafe
    /// paths.
    /// </summary>
    /// <param name="relativePaths">The forward-slash relative template paths, in write order.</param>
    /// <param name="context">The values used to replace the template tokens.</param>
    /// <param name="targetDirectory">The directory the missing files are written into.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    /// <returns>
    /// The normalized full paths of the written and skipped files, each in input order, disjoint, and together
    /// covering every input path; or the first failure encountered, in which case nothing has been written unless the
    /// failure is <c>TemplateMaterializer.WriteFailed</c> (no rollback).
    /// </returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="context"/> is null.</exception>
    /// <exception cref="OperationCanceledException">Thrown when <paramref name="cancellationToken"/> is cancelled.</exception>
    internal Task<Result<TemplateMaterializationResult>> MaterializeMissingAsync(
        IReadOnlyList<string> relativePaths,
        TemplateRenderContext context,
        string targetDirectory,
        CancellationToken cancellationToken) =>
        MaterializeMissingAsync(relativePaths, context, targetDirectory, forceOverwrite: false, cancellationToken);

    /// <summary>
    /// Incrementally materializes <paramref name="relativePaths"/> into <paramref name="targetDirectory"/>. Missing
    /// destinations are always written. Existing destinations are skipped without being read, rendered or overwritten
    /// when <paramref name="forceOverwrite"/> is <see langword="false"/>, and are read, rendered and overwritten when it
    /// is <see langword="true"/>. The public overloads delegate here with <see cref="TemplateManifest.Files"/>; tests
    /// use this seam to supply unsafe paths.
    /// </summary>
    /// <param name="relativePaths">The forward-slash relative template paths, in write order.</param>
    /// <param name="context">The values used to replace the template tokens.</param>
    /// <param name="targetDirectory">The directory the files are written into.</param>
    /// <param name="forceOverwrite">Whether existing destinations are overwritten instead of skipped.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    /// <returns>
    /// The normalized full paths of the written, skipped and overwritten files, each in input order: written and
    /// skipped are disjoint and together cover every input path, and overwritten is the subset of written files that
    /// already existed. Or the first failure encountered, in which case nothing has been written or overwritten unless
    /// the failure is <c>TemplateMaterializer.WriteFailed</c> (no rollback). Phase A failures specific to this mode are
    /// <c>TemplateMaterializer.TargetPathIsDirectory</c>, <c>TemplateMaterializer.AncestorPathIsFile</c> and
    /// <c>TemplateMaterializer.FileSystemAccessFailed</c>.
    /// </returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="context"/> is null.</exception>
    /// <exception cref="OperationCanceledException">Thrown when <paramref name="cancellationToken"/> is cancelled.</exception>
    internal async Task<Result<TemplateMaterializationResult>> MaterializeMissingAsync(
        IReadOnlyList<string> relativePaths,
        TemplateRenderContext context,
        string targetDirectory,
        bool forceOverwrite,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();

        var root = NormalizeTargetDirectory(targetDirectory);
        if (root.IsFailure)
        {
            return Result<TemplateMaterializationResult>.Failure(root.Error);
        }

        var rootIsFile = Probe(_fileSystem.FileExists, root.Value);
        if (rootIsFile.IsFailure)
        {
            return Result<TemplateMaterializationResult>.Failure(rootIsFile.Error);
        }

        if (rootIsFile.Value)
        {
            return Fail<TemplateMaterializationResult>(
                InvalidTargetDirectoryCode,
                $"Target directory '{root.Value}' is an existing file.");
        }

        // Phase A: validate every path, skip (or, when forcing, queue for overwrite) existing destinations, and read and
        // render every file to be written in memory. No directory is created and nothing is written or overwritten.
        // Duplicates are rejected before the existence probe.
        var pendingWrites = new List<PendingWrite>(relativePaths.Count);
        var skippedPaths = new List<string>();
        var overwrittenPaths = new List<string>();
        var destinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var relativePath in relativePaths)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var destination = ResolveUniqueDestination(root.Value, relativePath, destinations);
            if (destination.IsFailure)
            {
                return Result<TemplateMaterializationResult>.Failure(destination.Error);
            }

            var noReparsePoint = EnsureNoReparsePoint(root.Value, destination.Value, relativePath);
            if (noReparsePoint.IsFailure)
            {
                return Result<TemplateMaterializationResult>.Failure(noReparsePoint.Error);
            }

            var exists = Probe(_fileSystem.FileExists, destination.Value);
            if (exists.IsFailure)
            {
                return Result<TemplateMaterializationResult>.Failure(exists.Error);
            }

            if (exists.Value)
            {
                if (!forceOverwrite)
                {
                    skippedPaths.Add(destination.Value);
                    continue;
                }

                // The destination already exists as a file (per IFileSystem.FileExists) and was verified above not to
                // be a reparse point, so no directory or ancestor probe is needed before overwriting it.
                overwrittenPaths.Add(destination.Value);
            }
            else
            {
                var writable = EnsureMissingDestinationIsWritable(root.Value, destination.Value, relativePath);
                if (writable.IsFailure)
                {
                    return Result<TemplateMaterializationResult>.Failure(writable.Error);
                }
            }

            var content = await _resourceProvider.ReadTemplateAsync(relativePath, cancellationToken);
            if (content.IsFailure)
            {
                return Result<TemplateMaterializationResult>.Failure(content.Error);
            }

            pendingWrites.Add(new PendingWrite(destination.Value, _renderer.Render(content.Value, context), exists.Value));
        }

        var skipped = Array.AsReadOnly(skippedPaths.ToArray());
        var overwritten = Array.AsReadOnly(overwrittenPaths.ToArray());
        if (pendingWrites.Count == 0)
        {
            return Result<TemplateMaterializationResult>.Success(
                new TemplateMaterializationResult(Array.AsReadOnly(Array.Empty<string>()), skipped, overwritten));
        }

        // Phase B: create parent directories and write (or overwrite) the rendered files in order.
        var written = await WritePendingAsync(pendingWrites, cancellationToken);
        return written.IsSuccess
            ? Result<TemplateMaterializationResult>.Success(
                new TemplateMaterializationResult(Array.AsReadOnly(written.Value), skipped, overwritten))
            : Result<TemplateMaterializationResult>.Failure(written.Error);
    }

    /// <summary>
    /// Normalizes <paramref name="targetDirectory"/> to a full path, failing with
    /// <c>TemplateMaterializer.TargetDirectoryRequired</c> when it is blank and
    /// <c>TemplateMaterializer.InvalidTargetDirectory</c> when it cannot be normalized.
    /// </summary>
    private static Result<string> NormalizeTargetDirectory(string targetDirectory)
    {
        if (string.IsNullOrWhiteSpace(targetDirectory))
        {
            return Fail<string>(TargetDirectoryRequiredCode, "A target directory is required.");
        }

        try
        {
            return Result<string>.Success(Path.GetFullPath(targetDirectory));
        }
        catch (Exception ex) when (IsInvalidTargetDirectoryException(ex))
        {
            return Fail<string>(InvalidTargetDirectoryCode, $"Target directory '{targetDirectory}' is invalid: {ex.Message}");
        }
    }

    /// <summary>
    /// Resolves <paramref name="relativePath"/> under <paramref name="normalizedRoot"/> and records it in
    /// <paramref name="destinations"/>, failing with the path guard's error for an unsafe path or with
    /// <c>TemplateMaterializer.DuplicateDestination</c> when another path already targets the same destination.
    /// </summary>
    private static Result<string> ResolveUniqueDestination(
        string normalizedRoot,
        string relativePath,
        HashSet<string> destinations)
    {
        var destination = TemplatePathGuard.ResolveDestinationPath(normalizedRoot, relativePath);
        if (destination.IsFailure || destinations.Add(destination.Value))
        {
            return destination;
        }

        return Fail<string>(
            DuplicateDestinationCode,
            $"Template path '{relativePath}' resolves to destination '{destination.Value}', which another template path already targets.");
    }

    /// <summary>
    /// Verifies that neither <paramref name="destination"/> nor any ancestor strictly beneath
    /// <paramref name="normalizedRoot"/> is a reparse point, probing the destination and then the nearest ancestor
    /// first, failing with <see cref="ReparsePointNotAllowed"/>. The root and the paths above it are never probed. Probe
    /// failures map to <c>TemplateMaterializer.FileSystemAccessFailed</c>.
    /// </summary>
    private Result EnsureNoReparsePoint(string normalizedRoot, string destination, string relativePath)
    {
        foreach (var path in AncestorsBeneathRoot(normalizedRoot, destination).Prepend(destination))
        {
            var isReparsePoint = Probe(_fileSystem.IsReparsePoint, path);
            if (isReparsePoint.IsFailure)
            {
                return Result.Failure(isReparsePoint.Error);
            }

            if (isReparsePoint.Value)
            {
                return Result.Failure(new DomainError(
                    ReparsePointNotAllowed,
                    $"Path '{path}' for '{relativePath}' is a reparse point (symlink or junction); refusing to follow it."));
            }
        }

        return Result.Success();
    }

    /// <summary>
    /// Verifies that a missing <paramref name="destination"/> can be created: it must not be an existing directory
    /// (<c>TemplateMaterializer.TargetPathIsDirectory</c>) and no ancestor strictly beneath
    /// <paramref name="normalizedRoot"/> may be an existing file (<c>TemplateMaterializer.AncestorPathIsFile</c>),
    /// probing the nearest ancestor first. Probe failures map to <c>TemplateMaterializer.FileSystemAccessFailed</c>.
    /// </summary>
    private Result EnsureMissingDestinationIsWritable(string normalizedRoot, string destination, string relativePath)
    {
        var isDirectory = Probe(_fileSystem.DirectoryExists, destination);
        if (isDirectory.IsFailure)
        {
            return Result.Failure(isDirectory.Error);
        }

        if (isDirectory.Value)
        {
            return Result.Failure(new DomainError(
                TargetPathIsDirectoryCode,
                $"Target path '{destination}' for '{relativePath}' is an existing directory."));
        }

        foreach (var ancestor in AncestorsBeneathRoot(normalizedRoot, destination))
        {
            var ancestorIsFile = Probe(_fileSystem.FileExists, ancestor);
            if (ancestorIsFile.IsFailure)
            {
                return Result.Failure(ancestorIsFile.Error);
            }

            if (ancestorIsFile.Value)
            {
                return Result.Failure(new DomainError(
                    AncestorPathIsFileCode,
                    $"Ancestor path '{ancestor}' of '{relativePath}' is an existing file."));
            }
        }

        return Result.Success();
    }

    /// <summary>
    /// Yields the ancestors of <paramref name="destination"/> strictly beneath <paramref name="normalizedRoot"/>,
    /// nearest first. The root itself and the paths above it are never yielded.
    /// </summary>
    private static IEnumerable<string> AncestorsBeneathRoot(string normalizedRoot, string destination)
    {
        for (var ancestor = Path.GetDirectoryName(destination)!;
             TemplatePathGuard.IsContained(normalizedRoot, ancestor);
             ancestor = Path.GetDirectoryName(ancestor)!)
        {
            yield return ancestor;
        }
    }

    /// <summary>
    /// Runs an existence <paramref name="probe"/> against <paramref name="path"/>, mapping <see cref="IOException"/> and
    /// <see cref="UnauthorizedAccessException"/> to <c>TemplateMaterializer.FileSystemAccessFailed</c>. Cancellation
    /// always propagates.
    /// </summary>
    private static Result<bool> Probe(Func<string, bool> probe, string path)
    {
        try
        {
            return Result<bool>.Success(probe(path));
        }
        catch (IOException ex)
        {
            return ProbeFailed(path, ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            return ProbeFailed(path, ex);
        }
    }

    /// <summary>
    /// Creates each parent directory and writes each rendered file in order (exclusively unless
    /// <see cref="PendingWrite.Overwrite"/> is set), mapping <see cref="IOException"/> and
    /// <see cref="UnauthorizedAccessException"/> to <c>TemplateMaterializer.WriteFailed</c> and stopping at the first
    /// failure without rollback. Cancellation always propagates.
    /// </summary>
    private async Task<Result<string[]>> WritePendingAsync(
        List<PendingWrite> pendingWrites,
        CancellationToken cancellationToken)
    {
        var writtenPaths = new string[pendingWrites.Count];
        for (var index = 0; index < pendingWrites.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var pending = pendingWrites[index];
            try
            {
                _fileSystem.CreateDirectory(Path.GetDirectoryName(pending.Destination)!);
                await _fileSystem.WriteAllTextUtf8NoBomAsync(
                    pending.Destination, pending.Content, pending.Overwrite, cancellationToken);
            }
            catch (IOException ex)
            {
                return WriteFailed(pending.Destination, ex);
            }
            catch (UnauthorizedAccessException ex)
            {
                return WriteFailed(pending.Destination, ex);
            }

            writtenPaths[index] = pending.Destination;
        }

        return Result<string[]>.Success(writtenPaths);
    }

    private static bool IsInvalidTargetDirectoryException(Exception exception) =>
        Array.Exists(InvalidTargetDirectoryExceptionTypes, type => type.IsInstanceOfType(exception));

    private static Result<string[]> WriteFailed(string destination, Exception exception) =>
        Fail<string[]>(WriteFailedCode, $"Failed to write '{destination}': {exception.Message}");

    private static Result<bool> ProbeFailed(string path, Exception exception) =>
        Fail<bool>(FileSystemAccessFailedCode, $"Failed to inspect '{path}': {exception.Message}");

    private static Result<T> Fail<T>(string code, string message) =>
        Result<T>.Failure(new DomainError(code, message));

    /// <summary>A rendered file queued by the pre-flight phase for the write phase.</summary>
    /// <param name="Destination">The normalized full destination path.</param>
    /// <param name="Content">The rendered content.</param>
    /// <param name="Overwrite">
    /// Whether the destination existed during the pre-flight phase and may be overwritten; otherwise it is created
    /// exclusively.
    /// </param>
    private readonly record struct PendingWrite(string Destination, string Content, bool Overwrite);
}
