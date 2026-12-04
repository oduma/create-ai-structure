namespace CreateAiStructure.Application.Runtime;

/// <summary>
/// Abstracts the file system operations the application needs.
/// </summary>
public interface IFileSystem
{
    /// <summary>Determines whether a directory exists.</summary>
    /// <param name="path">The directory path.</param>
    /// <returns><see langword="true"/> if the directory exists; otherwise <see langword="false"/>.</returns>
    bool DirectoryExists(string path);

    /// <summary>Determines whether a file exists.</summary>
    /// <param name="path">The file path.</param>
    /// <returns><see langword="true"/> if the file exists; otherwise <see langword="false"/>.</returns>
    bool FileExists(string path);

    /// <summary>Lists the files in a directory that match a search pattern.</summary>
    /// <param name="directoryPath">The directory to search.</param>
    /// <param name="searchPattern">The search pattern, for example <c>*.exe</c>.</param>
    /// <returns>The full paths of the matching files.</returns>
    IReadOnlyList<string> GetFiles(string directoryPath, string searchPattern);

    /// <summary>Determines whether a directory exists and contains at least one file or subdirectory, including hidden entries.</summary>
    /// <param name="directoryPath">The directory path.</param>
    /// <returns><see langword="true"/> if the directory exists and has at least one entry; otherwise <see langword="false"/>.</returns>
    /// <remarks>
    /// Implementations may throw I/O or access exceptions (for example <see cref="IOException"/> or
    /// <see cref="UnauthorizedAccessException"/>) when the directory cannot be enumerated; callers should translate them into a <c>DomainError</c>.
    /// </remarks>
    bool HasEntries(string directoryPath);

    /// <summary>Creates a directory and any missing parent directories.</summary>
    /// <param name="path">The directory path.</param>
    void CreateDirectory(string path);

    /// <summary>Determines whether a path is a reparse point (symbolic link, NTFS junction or mount point).</summary>
    /// <param name="path">The file or directory path.</param>
    /// <returns>
    /// <see langword="true"/> if the entry at <paramref name="path"/> is a reparse point, including a dangling link whose
    /// target no longer exists; <see langword="false"/> if the entry is a regular file or directory, or if it does not
    /// exist (including when a parent directory is missing).
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="path"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="path"/> is empty or whitespace.</exception>
    /// <remarks>
    /// Other <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/> failures propagate; callers should
    /// translate them into a <c>DomainError</c>.
    /// </remarks>
    bool IsReparsePoint(string path);

    /// <summary>
    /// Writes text to a file as UTF-8 without a byte order mark, replacing any existing content.
    /// Equivalent to calling <see cref="WriteAllTextUtf8NoBomAsync(string, string, bool, CancellationToken)"/> with <c>overwrite: true</c>.
    /// </summary>
    /// <param name="path">The file path.</param>
    /// <param name="content">The text to write.</param>
    /// <param name="cancellationToken">A token that cancels the write.</param>
    /// <returns>A task that completes when the file has been written.</returns>
    /// <exception cref="IOException"><paramref name="path"/> is a reparse point; the write is refused and nothing is written.</exception>
    Task WriteAllTextUtf8NoBomAsync(string path, string content, CancellationToken cancellationToken = default);

    /// <summary>Writes text to a file as UTF-8 without a byte order mark, optionally refusing to replace an existing entry.</summary>
    /// <param name="path">The file path.</param>
    /// <param name="content">The text to write.</param>
    /// <param name="overwrite">
    /// <see langword="false"/> to create the file exclusively (<see cref="FileMode.CreateNew"/>), failing with
    /// <see cref="IOException"/> if an entry already exists; <see langword="true"/> to create or truncate it
    /// (<see cref="FileMode.Create"/>).
    /// </param>
    /// <param name="cancellationToken">A token that cancels the write; it is observed before any file system inspection.</param>
    /// <returns>A task that completes when the file has been written.</returns>
    /// <exception cref="IOException">
    /// <paramref name="path"/> is a reparse point (in either mode), or <paramref name="overwrite"/> is
    /// <see langword="false"/> and an entry already exists at <paramref name="path"/>.
    /// </exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    Task WriteAllTextUtf8NoBomAsync(string path, string content, bool overwrite, CancellationToken cancellationToken = default);
}
