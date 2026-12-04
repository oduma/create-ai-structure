using System.Text;
using CreateAiStructure.Application.Runtime;

namespace CreateAiStructure.Infrastructure.Runtime;

/// <summary>
/// Implements <see cref="IFileSystem"/> over the real file system via <see cref="File"/> and <see cref="Directory"/>.
/// </summary>
public sealed class SystemFileSystem : IFileSystem
{
    /// <summary>UTF-8 encoding that never emits a byte order mark.</summary>
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    /// <inheritdoc />
    public bool DirectoryExists(string path) => Directory.Exists(path);

    /// <inheritdoc />
    public bool FileExists(string path) => File.Exists(path);

    /// <inheritdoc />
    /// <exception cref="ArgumentNullException"><paramref name="directoryPath"/> or <paramref name="searchPattern"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="directoryPath"/> or <paramref name="searchPattern"/> is empty or whitespace.</exception>
    public IReadOnlyList<string> GetFiles(string directoryPath, string searchPattern)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directoryPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(searchPattern);

        return Directory.GetFiles(directoryPath, searchPattern);
    }

    /// <inheritdoc />
    /// <exception cref="ArgumentNullException"><paramref name="directoryPath"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="directoryPath"/> is empty or whitespace.</exception>
    /// <exception cref="UnauthorizedAccessException">The directory exists but the caller does not have permission to list its entries.</exception>
    /// <exception cref="IOException">The directory was removed between the existence check and enumeration, or another I/O error occurred (including <see cref="PathTooLongException"/>).</exception>
    public bool HasEntries(string directoryPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directoryPath);

        return Directory.Exists(directoryPath) && Directory.EnumerateFileSystemEntries(directoryPath).Any();
    }

    /// <inheritdoc />
    /// <exception cref="ArgumentNullException"><paramref name="path"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="path"/> is empty or whitespace.</exception>
    public void CreateDirectory(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        Directory.CreateDirectory(path);
    }

    /// <inheritdoc />
    /// <exception cref="ArgumentNullException"><paramref name="path"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="path"/> is empty or whitespace.</exception>
    public bool IsReparsePoint(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        try
        {
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
    }

    /// <inheritdoc />
    /// <exception cref="ArgumentNullException"><paramref name="path"/> or <paramref name="content"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="path"/> is empty or whitespace.</exception>
    public Task WriteAllTextUtf8NoBomAsync(string path, string content, CancellationToken cancellationToken = default) =>
        WriteAllTextUtf8NoBomAsync(path, content, overwrite: true, cancellationToken);

    /// <inheritdoc />
    /// <exception cref="ArgumentNullException"><paramref name="path"/> or <paramref name="content"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="path"/> is empty or whitespace.</exception>
    public async Task WriteAllTextUtf8NoBomAsync(string path, string content, bool overwrite, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(content);
        cancellationToken.ThrowIfCancellationRequested();

        if (IsReparsePoint(path))
        {
            throw new IOException($"Refusing to write to reparse point '{path}'.");
        }

        var bytes = Utf8NoBom.GetBytes(content);
        await using var stream = new FileStream(
            path,
            overwrite ? FileMode.Create : FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            bufferSize: 4096,
            useAsync: true);
        await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
    }
}
