using System.Text;
using CreateAiStructure.Infrastructure.Runtime;
using CreateAiStructure.Tests.Shared;
using FluentAssertions;

namespace CreateAiStructure.Infrastructure.Tests.Runtime;

/// <summary>
/// Specification of <see cref="SystemFileSystem"/> against the real file system (Sub-Issue #35, AC-1).
/// Every test works inside its own <see cref="RuntimeTempDirectory"/>.
/// </summary>
public sealed class SystemFileSystemTests : IDisposable
{
    private const string KeepFileName = "keep.txt";
    private const string KeepFileContent = "sentinel";

    private static readonly byte[] Utf8Bom = [0xEF, 0xBB, 0xBF];

    private readonly RuntimeTempDirectory _temp = new();
    private readonly SystemFileSystem _sut = new();

    public void Dispose() => _temp.Dispose();

    public static TheoryData<string?> NullOrWhiteSpace => new() { null, string.Empty, " " };

    public static TheoryData<string?> NullOrWhiteSpaceIncludingTab => new() { null, string.Empty, " ", "\t" };

    [Fact]
    public void DirectoryExists_ReturnsTrue_ForExistingDirectory()
    {
        _sut.DirectoryExists(_temp.Path).Should().BeTrue();
    }

    [Fact]
    public void DirectoryExists_ReturnsFalse_ForMissingDirectory()
    {
        _sut.DirectoryExists(_temp.Combine("missing")).Should().BeFalse();
    }

    [Fact]
    public void DirectoryExists_ReturnsFalse_ForFilePath()
    {
        var file = _temp.Combine("a.txt");
        File.WriteAllText(file, "x");

        _sut.DirectoryExists(file).Should().BeFalse();
    }

    [Fact]
    public void FileExists_ReturnsTrue_ForExistingFile()
    {
        var file = _temp.Combine("a.txt");
        File.WriteAllText(file, "x");

        _sut.FileExists(file).Should().BeTrue();
    }

    [Fact]
    public void FileExists_ReturnsFalse_ForMissingFile()
    {
        _sut.FileExists(_temp.Combine("missing.txt")).Should().BeFalse();
    }

    [Fact]
    public void FileExists_ReturnsFalse_ForDirectoryPath()
    {
        _sut.FileExists(_temp.Path).Should().BeFalse();
    }

    [Theory]
    [MemberData(nameof(NullOrWhiteSpace))]
    public void ExistenceChecks_ReturnFalse_ForNullOrBlankPath(string? path)
    {
        _sut.DirectoryExists(path!).Should().BeFalse();
        _sut.FileExists(path!).Should().BeFalse();
    }

    [Fact]
    public void GetFiles_ReturnsOnlyMatchingFullPaths()
    {
        var exe1 = _temp.Combine("one.exe");
        var exe2 = _temp.Combine("two.exe");
        var txt = _temp.Combine("notes.txt");
        File.WriteAllText(exe1, "1");
        File.WriteAllText(exe2, "2");
        File.WriteAllText(txt, "t");
        Directory.CreateDirectory(_temp.Combine("sub"));
        File.WriteAllText(_temp.Combine("sub", "nested.exe"), "n");

        var exes = _sut.GetFiles(_temp.Path, "*.exe");
        var txts = _sut.GetFiles(_temp.Path, "*.txt");

        exes.Should().BeEquivalentTo([exe1, exe2]);
        exes.Should().OnlyContain(p => Path.IsPathFullyQualified(p));
        txts.Should().ContainSingle().Which.Should().Be(txt);
    }

    [Fact]
    public void GetFiles_ReturnsEmpty_WhenNothingMatches()
    {
        File.WriteAllText(_temp.Combine("notes.txt"), "t");

        _sut.GetFiles(_temp.Path, "*.exe").Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(NullOrWhiteSpace))]
    public void GetFiles_Throws_ForNullOrBlankDirectoryPath(string? directoryPath)
    {
        Action act = () => _sut.GetFiles(directoryPath!, "*.exe");

        AssertGuard(act, directoryPath, "directoryPath");
    }

    [Theory]
    [MemberData(nameof(NullOrWhiteSpace))]
    public void GetFiles_Throws_ForNullOrBlankSearchPattern(string? searchPattern)
    {
        Action act = () => _sut.GetFiles(_temp.Path, searchPattern!);

        AssertGuard(act, searchPattern, "searchPattern");
    }

    [Fact]
    public void CreateDirectory_CreatesNestedDirectories()
    {
        var nested = _temp.Combine("a", "b", "c");

        _sut.CreateDirectory(nested);

        Directory.Exists(nested).Should().BeTrue();
    }

    [Fact]
    public void CreateDirectory_IsIdempotent_ForExistingDirectory()
    {
        var act = () => _sut.CreateDirectory(_temp.Path);

        act.Should().NotThrow();
        Directory.Exists(_temp.Path).Should().BeTrue();
    }

    [Theory]
    [MemberData(nameof(NullOrWhiteSpace))]
    public void CreateDirectory_Throws_ForNullOrBlankPath(string? path)
    {
        var act = () => _sut.CreateDirectory(path!);

        AssertGuard(act, path, "path");
    }

    [Fact]
    public async Task WriteAllTextUtf8NoBomAsync_RoundTripsNonAsciiContent_WithoutBom()
    {
        var file = _temp.Combine("out.md");
        const string content = "café üß 中文 ☃\nline2";

        await _sut.WriteAllTextUtf8NoBomAsync(file, content);

        var bytes = await File.ReadAllBytesAsync(file);
        bytes.Should().Equal(new UTF8Encoding(false).GetBytes(content));
        bytes.Take(Utf8Bom.Length).Should().NotEqual(Utf8Bom);
        (await File.ReadAllTextAsync(file, Encoding.UTF8)).Should().Be(content);
    }

    [Fact]
    public async Task WriteAllTextUtf8NoBomAsync_OverwritesExistingContent()
    {
        var file = _temp.Combine("out.txt");
        await File.WriteAllTextAsync(file, "a much longer original content that must disappear entirely");

        await _sut.WriteAllTextUtf8NoBomAsync(file, "short");

        (await File.ReadAllTextAsync(file)).Should().Be("short");
    }

    [Fact]
    public async Task WriteAllTextUtf8NoBomAsync_WritesEmptyFile_ForEmptyContent()
    {
        var file = _temp.Combine("empty.txt");

        await _sut.WriteAllTextUtf8NoBomAsync(file, string.Empty);

        (await File.ReadAllBytesAsync(file)).Should().BeEmpty();
    }

    [Fact]
    public async Task WriteAllTextUtf8NoBomAsync_Throws_ForPreCancelledToken()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var act = () => _sut.WriteAllTextUtf8NoBomAsync(_temp.Combine("cancelled.txt"), "content", cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Theory]
    [MemberData(nameof(NullOrWhiteSpace))]
    public async Task WriteAllTextUtf8NoBomAsync_Throws_ForNullOrBlankPath(string? path)
    {
        var act = () => _sut.WriteAllTextUtf8NoBomAsync(path!, "content");

        if (path is null)
        {
            (await act.Should().ThrowExactlyAsync<ArgumentNullException>()).Which.ParamName.Should().Be("path");
        }
        else
        {
            (await act.Should().ThrowExactlyAsync<ArgumentException>()).Which.ParamName.Should().Be("path");
        }
    }

    [Fact]
    public async Task WriteAllTextUtf8NoBomAsync_Throws_ForNullContent()
    {
        var file = _temp.Combine("null.txt");

        var act = () => _sut.WriteAllTextUtf8NoBomAsync(file, null!);

        (await act.Should().ThrowExactlyAsync<ArgumentNullException>()).Which.ParamName.Should().Be("content");
        File.Exists(file).Should().BeFalse();
    }

    [Fact]
    public void HasEntries_ReturnsFalse_ForEmptyDirectory()
    {
        _sut.HasEntries(_temp.Path).Should().BeFalse();
    }

    [Fact]
    public void HasEntries_ReturnsTrue_ForDirectoryWithRegularFile()
    {
        File.WriteAllText(_temp.Combine("readme.txt"), "x");

        _sut.HasEntries(_temp.Path).Should().BeTrue();
    }

    [Fact]
    public void HasEntries_ReturnsTrue_ForDirectoryWithOnlyGitignore()
    {
        File.WriteAllText(_temp.Combine(".gitignore"), "bin/");

        _sut.HasEntries(_temp.Path).Should().BeTrue();
    }

    [Fact]
    public void HasEntries_ReturnsTrue_ForDirectoryWithOnlyEmptyGitSubdirectory()
    {
        Directory.CreateDirectory(_temp.Combine(".git"));

        _sut.HasEntries(_temp.Path).Should().BeTrue();
    }

    [Fact]
    public void HasEntries_ReturnsFalse_ForNonExistentPath()
    {
        _sut.HasEntries(_temp.Combine("missing")).Should().BeFalse();
    }

    [Fact]
    public void HasEntries_ReturnsFalse_ForExistingFilePath()
    {
        var file = _temp.Combine("a.txt");
        File.WriteAllText(file, "x");

        _sut.HasEntries(file).Should().BeFalse();
    }

    [Theory]
    [MemberData(nameof(NullOrWhiteSpaceIncludingTab))]
    public void HasEntries_Throws_ForNullOrBlankDirectoryPath(string? directoryPath)
    {
        Action act = () => _sut.HasEntries(directoryPath!);

        AssertGuard(act, directoryPath, "directoryPath");
    }

    // ---- IsReparsePoint (Sub-Issue #83, AC-1) ----

    [Fact]
    public void IsReparsePoint_ReturnsFalse_ForRegularFile()
    {
        var file = _temp.Combine("regular.txt");
        File.WriteAllText(file, "x");

        _sut.IsReparsePoint(file).Should().BeFalse();
    }

    [Fact]
    public void IsReparsePoint_ReturnsFalse_ForRegularDirectory()
    {
        var directory = _temp.Combine("regular-dir");
        Directory.CreateDirectory(directory);

        _sut.IsReparsePoint(directory).Should().BeFalse();
    }

    [Fact]
    public void IsReparsePoint_ReturnsFalse_ForMissingFile()
    {
        _sut.IsReparsePoint(_temp.Combine("missing.txt")).Should().BeFalse();
    }

    [Fact]
    public void IsReparsePoint_ReturnsFalse_ForPathUnderMissingParent()
    {
        _sut.IsReparsePoint(_temp.Combine("missing-parent", "child.txt")).Should().BeFalse();
    }

    [Fact]
    public void IsReparsePoint_ReturnsTrue_ForLiveDirectoryJunction()
    {
        var (link, _) = CreateJunctionWithTarget();
        try
        {
            _sut.IsReparsePoint(link).Should().BeTrue();
        }
        finally
        {
            DirectoryJunction.Delete(link);
        }
    }

    [Fact]
    public void IsReparsePoint_ReturnsTrue_ForDanglingDirectoryJunction()
    {
        var (link, target) = CreateJunctionWithTarget();
        try
        {
            Directory.Delete(target, recursive: true);
            Directory.Exists(target).Should().BeFalse("the junction must be dangling for this test");

            _sut.IsReparsePoint(link).Should().BeTrue();
        }
        finally
        {
            DirectoryJunction.Delete(link);
        }
    }

    [Theory]
    [MemberData(nameof(NullOrWhiteSpace))]
    public void IsReparsePoint_Throws_ForNullOrBlankPath(string? path)
    {
        Action act = () => _sut.IsReparsePoint(path!);

        AssertGuard(act, path, "path");
    }

    // ---- WriteAllTextUtf8NoBomAsync with overwrite (Sub-Issue #83, AC-2) ----

    [Fact]
    public async Task WriteAllTextUtf8NoBomAsync_OverwriteFalse_CreatesNewFileWithoutBom()
    {
        var file = _temp.Combine("new.md");
        const string content = "café üß 中文 ☃\nline2";

        await _sut.WriteAllTextUtf8NoBomAsync(file, content, overwrite: false);

        var bytes = await File.ReadAllBytesAsync(file);
        bytes.Should().Equal(new UTF8Encoding(false).GetBytes(content));
        bytes.Take(Utf8Bom.Length).Should().NotEqual(Utf8Bom);
        (await File.ReadAllTextAsync(file, Encoding.UTF8)).Should().Be(content);
    }

    [Fact]
    public async Task WriteAllTextUtf8NoBomAsync_OverwriteFalse_Throws_AndKeepsContent_WhenFileExists()
    {
        var file = _temp.Combine("existing.txt");
        await File.WriteAllTextAsync(file, "original");

        var act = () => _sut.WriteAllTextUtf8NoBomAsync(file, "replacement", overwrite: false);

        await act.Should().ThrowAsync<IOException>();
        (await File.ReadAllTextAsync(file)).Should().Be("original");
    }

    [Fact]
    public async Task WriteAllTextUtf8NoBomAsync_OverwriteTrue_OverwritesExistingContent()
    {
        var file = _temp.Combine("existing.txt");
        await File.WriteAllTextAsync(file, "a much longer original content that must disappear entirely");

        await _sut.WriteAllTextUtf8NoBomAsync(file, "short", overwrite: true);

        (await File.ReadAllBytesAsync(file)).Should().Equal(Encoding.UTF8.GetBytes("short"));
    }

    [Fact]
    public async Task WriteAllTextUtf8NoBomAsync_OverwriteTrue_CreatesNewFileWithoutBom()
    {
        var file = _temp.Combine("new-overwrite.md");
        const string content = "naïve ✓";

        await _sut.WriteAllTextUtf8NoBomAsync(file, content, overwrite: true);

        (await File.ReadAllBytesAsync(file)).Should().Equal(new UTF8Encoding(false).GetBytes(content));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WriteAllTextUtf8NoBomAsync_WithOverwrite_WritesEmptyFile_ForEmptyContent(bool overwrite)
    {
        var file = _temp.Combine($"empty-{overwrite}.txt");

        await _sut.WriteAllTextUtf8NoBomAsync(file, string.Empty, overwrite);

        File.Exists(file).Should().BeTrue();
        (await File.ReadAllBytesAsync(file)).Should().BeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WriteAllTextUtf8NoBomAsync_WithOverwrite_Throws_AndLeavesTargetUntouched_WhenPathIsJunction(bool overwrite)
    {
        var (link, target) = CreateJunctionWithTarget();
        try
        {
            var act = () => _sut.WriteAllTextUtf8NoBomAsync(link, "malicious", overwrite);

            await act.Should().ThrowExactlyAsync<IOException>();
            AssertJunctionTargetUntouched(link, target);
        }
        finally
        {
            DirectoryJunction.Delete(link);
        }
    }

    [Fact]
    public async Task WriteAllTextUtf8NoBomAsync_Throws_AndLeavesTargetUntouched_WhenPathIsJunction()
    {
        var (link, target) = CreateJunctionWithTarget();
        try
        {
            var act = () => _sut.WriteAllTextUtf8NoBomAsync(link, "malicious");

            await act.Should().ThrowExactlyAsync<IOException>();
            AssertJunctionTargetUntouched(link, target);
        }
        finally
        {
            DirectoryJunction.Delete(link);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WriteAllTextUtf8NoBomAsync_WithOverwrite_Throws_AndLeavesTargetUntouched_WhenPathIsDanglingJunction(bool overwrite)
    {
        var (link, target) = CreateJunctionWithTarget();
        try
        {
            Directory.Delete(target, recursive: true);

            var act = () => _sut.WriteAllTextUtf8NoBomAsync(link, "malicious", overwrite);

            await act.Should().ThrowExactlyAsync<IOException>();
            Directory.Exists(target).Should().BeFalse("a refused write must not materialize the junction target");
            File.Exists(target).Should().BeFalse();
        }
        finally
        {
            DirectoryJunction.Delete(link);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WriteAllTextUtf8NoBomAsync_WithOverwrite_Throws_AndCreatesNoFile_ForPreCancelledToken(bool overwrite)
    {
        var file = _temp.Combine($"cancelled-{overwrite}.txt");
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var act = () => _sut.WriteAllTextUtf8NoBomAsync(file, "content", overwrite, cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        File.Exists(file).Should().BeFalse();
    }

    [Fact]
    public async Task WriteAllTextUtf8NoBomAsync_Throws_AndCreatesNoFile_ForPreCancelledToken()
    {
        var file = _temp.Combine("cancelled-3arg.txt");
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var act = () => _sut.WriteAllTextUtf8NoBomAsync(file, "content", cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        File.Exists(file).Should().BeFalse();
    }

    [Fact]
    public async Task WriteAllTextUtf8NoBomAsync_OverwriteTrue_KeepsExistingContent_ForPreCancelledToken()
    {
        var file = _temp.Combine("existing-cancelled.txt");
        await File.WriteAllTextAsync(file, "original");
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var act = () => _sut.WriteAllTextUtf8NoBomAsync(file, "replacement", overwrite: true, cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        (await File.ReadAllTextAsync(file)).Should().Be("original");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WriteAllTextUtf8NoBomAsync_WithOverwrite_ChecksCancellation_BeforeReparsePointInspection(bool overwrite)
    {
        var (link, target) = CreateJunctionWithTarget();
        try
        {
            using var cts = new CancellationTokenSource();
            await cts.CancelAsync();

            var act = () => _sut.WriteAllTextUtf8NoBomAsync(link, "malicious", overwrite, cts.Token);

            await act.Should().ThrowAsync<OperationCanceledException>();
            AssertJunctionTargetUntouched(link, target);
        }
        finally
        {
            DirectoryJunction.Delete(link);
        }
    }

    [Theory]
    [MemberData(nameof(NullOrWhiteSpace))]
    public async Task WriteAllTextUtf8NoBomAsync_OverwriteFalse_Throws_ForNullOrBlankPath(string? path)
    {
        var act = () => _sut.WriteAllTextUtf8NoBomAsync(path!, "content", overwrite: false);

        await AssertGuardAsync(act, path, "path");
    }

    [Theory]
    [MemberData(nameof(NullOrWhiteSpace))]
    public async Task WriteAllTextUtf8NoBomAsync_OverwriteTrue_Throws_ForNullOrBlankPath(string? path)
    {
        var act = () => _sut.WriteAllTextUtf8NoBomAsync(path!, "content", overwrite: true);

        await AssertGuardAsync(act, path, "path");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WriteAllTextUtf8NoBomAsync_WithOverwrite_Throws_ForNullContent(bool overwrite)
    {
        var file = _temp.Combine($"null-{overwrite}.txt");

        var act = () => _sut.WriteAllTextUtf8NoBomAsync(file, null!, overwrite);

        (await act.Should().ThrowExactlyAsync<ArgumentNullException>()).Which.ParamName.Should().Be("content");
        File.Exists(file).Should().BeFalse();
    }

    /// <summary>
    /// Creates <c>target/</c> holding <c>keep.txt</c> and a directory junction <c>link</c> pointing at it.
    /// Callers must remove the link with <see cref="DirectoryJunction.Delete"/> (never recursively).
    /// </summary>
    private (string Link, string Target) CreateJunctionWithTarget()
    {
        var target = _temp.Combine("junction-target");
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(target, KeepFileName), KeepFileContent);
        var link = _temp.Combine("junction-link");

        DirectoryJunction.Create(link, target);

        return (link, target);
    }

    private static void AssertJunctionTargetUntouched(string link, string target)
    {
        Directory.GetFileSystemEntries(target).Should().ContainSingle()
            .Which.Should().Be(Path.Combine(target, KeepFileName));
        File.ReadAllText(Path.Combine(target, KeepFileName)).Should().Be(KeepFileContent);
        new DirectoryInfo(link).Attributes.HasFlag(FileAttributes.ReparsePoint)
            .Should().BeTrue("the junction itself must not be replaced by a regular file");
    }

    private static async Task AssertGuardAsync(Func<Task> act, string? value, string paramName)
    {
        if (value is null)
        {
            (await act.Should().ThrowExactlyAsync<ArgumentNullException>()).Which.ParamName.Should().Be(paramName);
        }
        else
        {
            (await act.Should().ThrowExactlyAsync<ArgumentException>()).Which.ParamName.Should().Be(paramName);
        }
    }

    private static void AssertGuard(Action act, string? value, string paramName)
    {
        if (value is null)
        {
            act.Should().ThrowExactly<ArgumentNullException>().Which.ParamName.Should().Be(paramName);
        }
        else
        {
            act.Should().ThrowExactly<ArgumentException>().Which.ParamName.Should().Be(paramName);
        }
    }
}
