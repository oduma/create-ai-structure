using System.Text;
using CreateAiStructure.Application.Runtime;

namespace CreateAiStructure.Infrastructure.Tests.Templates;

/// <summary>
/// A test-local <see cref="IFileSystem"/> over <see cref="System.IO"/> used by the end-to-end disk tests.
/// Writes use UTF-8 without a byte order mark.
/// </summary>
internal sealed class TestUtf8NoBomFileSystem : IFileSystem
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public bool DirectoryExists(string path) => Directory.Exists(path);

    public bool FileExists(string path) => File.Exists(path);

    public IReadOnlyList<string> GetFiles(string directoryPath, string searchPattern) =>
        Directory.GetFiles(directoryPath, searchPattern);

    public bool HasEntries(string directoryPath) =>
        Directory.Exists(directoryPath) && Directory.EnumerateFileSystemEntries(directoryPath).Any();

    public void CreateDirectory(string path) => Directory.CreateDirectory(path);

    public bool IsReparsePoint(string path)
    {
        try
        {
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
    }

    public Task WriteAllTextUtf8NoBomAsync(string path, string content, CancellationToken cancellationToken = default) =>
        WriteAllTextUtf8NoBomAsync(path, content, overwrite: true, cancellationToken);

    public async Task WriteAllTextUtf8NoBomAsync(string path, string content, bool overwrite, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (IsReparsePoint(path))
        {
            throw new IOException($"Refusing to write to reparse point '{path}'.");
        }

        await using var stream = new FileStream(
            path, overwrite ? FileMode.Create : FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, useAsync: true);
        await stream.WriteAsync(Utf8NoBom.GetBytes(content), cancellationToken);
    }
}
