using System.Text;
using System.Text.RegularExpressions;
using CreateAiStructure.Application.Templates;
using CreateAiStructure.Domain.Common;
using CreateAiStructure.Domain.Scaffolding;
using CreateAiStructure.Domain.Templates;
using CreateAiStructure.Infrastructure.Templates;
using CreateAiStructure.Tests.Shared;
using FluentAssertions;

namespace CreateAiStructure.Infrastructure.Tests.Templates;

/// <summary>
/// End-to-end specification of incremental materialization (Epic #43 FR-4, FR-7; AC-7, AC-9, AC-10; Sub-Issue #54):
/// the real embedded resources, the real renderer and a real <see cref="System.IO"/> file system drive
/// <see cref="IIncrementalTemplateMaterializer.MaterializeMissingAsync"/> into greenfield, partially populated and
/// fully populated temp directories for every project type.
/// </summary>
public class TemplateMaterializerIncrementalDiskTests
{
    private const string RepoNameValue = "incremental-disk-repo";
    private const string ClaudeTemplatePath = "CLAUDE.md";
    private const string PoAgentTemplatePath = ".agents/agents/po/agent.md";
    private const string GitIgnorePath = ".gitignore";
    private const string TddAgentPath = ".claude/agents/TDD-Specialist.md";
    private const string UnrelatedReadmePath = "README.md";
    private const string UnrelatedSourcePath = "src/App.cs";

    private static readonly byte[] Utf8Bom = [0xEF, 0xBB, 0xBF];

    private static readonly Regex UnrenderedToken = new(@"\{\{[A-Za-z_-]+\}\}", RegexOptions.CultureInvariant);

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static readonly string[] AllTokens =
    [
        TemplateTokens.RepoNameLegacy,
        TemplateTokens.RepoName,
        TemplateTokens.RepoSlug,
        TemplateTokens.ConstitutionFilesList,
        TemplateTokens.AgentsList,
    ];

    private static string TemplatesRoot => Path.Combine(ProjectFile.RepositoryRoot, "templates");

    public static TheoryData<string, int> ProjectTypesWithFileCounts() => new()
    {
        { "webApp", 24 },
        { "api", 21 },
        { "console", 21 },
        { "MAUI", 23 },
    };

    [Theory]
    [MemberData(nameof(ProjectTypesWithFileCounts))]
    public async Task MaterializeMissing_into_an_empty_directory_writes_every_manifest_file_and_skips_none(
        string projectTypeName, int expectedCount)
    {
        var projectType = Parse(projectTypeName);
        var manifest = TemplateManifest.For(projectType);
        using var target = new TempDirectory();

        var result = await MaterializeMissingAsync(projectType, target.Path);

        result.IsSuccess.Should().BeTrue(result.IsFailure ? result.Error.Message : string.Empty);
        AssertInvariants(result.Value, manifest);
        result.Value.SkippedFiles.Should().BeEmpty();
        result.Value.WrittenFiles.Should().HaveCount(expectedCount);
        result.Value.WrittenFiles.Should().Equal(ExpectedFullPaths(target.Path, manifest.Files));
        FilesOnDisk(target.Path).Should().Equal(manifest.Files.OrderBy(file => file, StringComparer.Ordinal));

        foreach (var file in manifest.Files)
        {
            await AssertUtf8WithoutBomAsync(target.Path, file);
        }

        foreach (var file in new[] { ClaudeTemplatePath, PoAgentTemplatePath })
        {
            await AssertFullyRenderedAsync(target.Path, file);
        }

        var nonTokenizedCount = 0;
        foreach (var file in manifest.Files)
        {
            var sourceBytes = StripBom(await File.ReadAllBytesAsync(FullPathOf(TemplatesRoot, file)));
            if (IsTokenized(sourceBytes))
            {
                continue;
            }

            nonTokenizedCount++;
            var writtenBytes = await File.ReadAllBytesAsync(FullPathOf(target.Path, file));
            writtenBytes.Should().Equal(sourceBytes, $"'{file}' has no tokens and must be byte-identical to its source");
        }

        nonTokenizedCount.Should().Be(expectedCount - 2, "only CLAUDE.md and the PO agent carry tokens");
    }

    [Theory]
    [MemberData(nameof(ProjectTypesWithFileCounts))]
    public async Task MaterializeMissing_into_a_partial_repository_preserves_existing_files_and_writes_only_the_missing_ones(
        string projectTypeName, int expectedCount)
    {
        var projectType = Parse(projectTypeName);
        var manifest = TemplateManifest.For(projectType);
        manifest.Files.Should().Contain([ClaudeTemplatePath, GitIgnorePath, TddAgentPath]);
        using var target = new TempDirectory();
        var seeded = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            [ClaudeTemplatePath] = Encoding.UTF8.GetBytes("# My custom CLAUDE.md\n{{REPO_NAME}} stays verbatim.\n"),
            [GitIgnorePath] = Encoding.UTF8.GetBytes("bin/\nobj/\n# customized\n"),
            [TddAgentPath] = [.. Utf8Bom, .. Encoding.UTF8.GetBytes("# Customized TDD specialist (with BOM)\r\n")],
            [UnrelatedReadmePath] = Encoding.UTF8.GetBytes("# Existing project\n"),
            [UnrelatedSourcePath] = Encoding.UTF8.GetBytes("public static class App { }\n"),
        };
        await SeedAsync(target.Path, seeded);
        var seededManifestFiles = manifest.Files.Where(seeded.ContainsKey).ToList();
        seededManifestFiles.Should().HaveCount(3);

        var result = await MaterializeMissingAsync(projectType, target.Path);

        result.IsSuccess.Should().BeTrue(result.IsFailure ? result.Error.Message : string.Empty);
        AssertInvariants(result.Value, manifest);
        result.Value.SkippedFiles.Should().Equal(ExpectedFullPaths(target.Path, seededManifestFiles));
        var missingFiles = manifest.Files.Where(file => !seeded.ContainsKey(file)).ToList();
        result.Value.WrittenFiles.Should().HaveCount(expectedCount - 3);
        result.Value.WrittenFiles.Should().Equal(ExpectedFullPaths(target.Path, missingFiles));

        foreach (var unrelated in new[] { UnrelatedReadmePath, UnrelatedSourcePath })
        {
            var fullPath = Path.GetFullPath(FullPathOf(target.Path, unrelated));
            result.Value.WrittenFiles.Should().NotContain(fullPath);
            result.Value.SkippedFiles.Should().NotContain(fullPath);
        }

        foreach (var (file, bytes) in seeded)
        {
            (await File.ReadAllBytesAsync(FullPathOf(target.Path, file))).Should().Equal(bytes, $"'{file}' was pre-seeded");
        }

        missingFiles.Should().Contain(PoAgentTemplatePath);
        foreach (var file in missingFiles)
        {
            await AssertUtf8WithoutBomAsync(target.Path, file);
        }

        await AssertFullyRenderedAsync(target.Path, PoAgentTemplatePath);
        FilesOnDisk(target.Path).Should().Equal(
            manifest.Files.Concat([UnrelatedReadmePath, UnrelatedSourcePath]).OrderBy(file => file, StringComparer.Ordinal));
    }

    [Theory]
    [MemberData(nameof(ProjectTypesWithFileCounts))]
    public async Task MaterializeMissing_with_only_gitignore_seeded_writes_claude_md_fully_rendered(
        string projectTypeName, int expectedCount)
    {
        var projectType = Parse(projectTypeName);
        var manifest = TemplateManifest.For(projectType);
        using var target = new TempDirectory();
        var gitIgnoreBytes = Encoding.UTF8.GetBytes("# only the gitignore exists\nnode_modules/\n");
        await SeedAsync(target.Path, new Dictionary<string, byte[]> { [GitIgnorePath] = gitIgnoreBytes });

        var result = await MaterializeMissingAsync(projectType, target.Path);

        result.IsSuccess.Should().BeTrue(result.IsFailure ? result.Error.Message : string.Empty);
        AssertInvariants(result.Value, manifest);
        result.Value.SkippedFiles.Should().Equal(ExpectedFullPaths(target.Path, [GitIgnorePath]));
        result.Value.WrittenFiles.Should().HaveCount(expectedCount - 1);
        result.Value.WrittenFiles.Should().Equal(
            ExpectedFullPaths(target.Path, manifest.Files.Where(file => file != GitIgnorePath).ToList()));
        (await File.ReadAllBytesAsync(FullPathOf(target.Path, GitIgnorePath))).Should().Equal(gitIgnoreBytes);

        foreach (var file in new[] { ClaudeTemplatePath, PoAgentTemplatePath })
        {
            await AssertUtf8WithoutBomAsync(target.Path, file);
            await AssertFullyRenderedAsync(target.Path, file);
        }
    }

    [Theory]
    [MemberData(nameof(ProjectTypesWithFileCounts))]
    public async Task MaterializeMissing_a_second_time_succeeds_skips_every_file_and_leaves_every_byte_unchanged(
        string projectTypeName, int expectedCount)
    {
        var projectType = Parse(projectTypeName);
        var manifest = TemplateManifest.For(projectType);
        using var target = new TempDirectory();

        var first = await MaterializeMissingAsync(projectType, target.Path);
        first.IsSuccess.Should().BeTrue(first.IsFailure ? first.Error.Message : string.Empty);
        AssertInvariants(first.Value, manifest);
        var snapshot = await SnapshotAsync(target.Path);
        snapshot.Should().HaveCount(expectedCount);

        var second = await MaterializeMissingAsync(projectType, target.Path);

        second.IsSuccess.Should().BeTrue(second.IsFailure ? second.Error.Message : string.Empty);
        AssertInvariants(second.Value, manifest);
        second.Value.WrittenFiles.Should().BeEmpty();
        second.Value.SkippedFiles.Should().Equal(ExpectedFullPaths(target.Path, manifest.Files));
        var afterSecond = await SnapshotAsync(target.Path);
        afterSecond.Keys.Should().Equal(snapshot.Keys);
        foreach (var (file, bytes) in snapshot)
        {
            afterSecond[file].Should().Equal(bytes, file);
        }
    }

    // ---------------------------------------------------------------- helpers

    private static Task<Result<TemplateMaterializationResult>> MaterializeMissingAsync(
        ProjectType projectType, string targetDirectory)
    {
        var manifest = TemplateManifest.For(projectType);
        var context = new TemplateRenderContext(RepositoryName.Create(RepoNameValue).Value, manifest);
        IIncrementalTemplateMaterializer sut = new TemplateMaterializer(
            new EmbeddedTemplateResourceProvider(), new TemplateRenderer(), new TestUtf8NoBomFileSystem());

        return sut.MaterializeMissingAsync(manifest, context, targetDirectory);
    }

    private static void AssertInvariants(TemplateMaterializationResult result, TemplateManifest manifest)
    {
        AssertReadOnly(result.WrittenFiles);
        AssertReadOnly(result.SkippedFiles);
        result.WrittenFiles.Intersect(result.SkippedFiles, StringComparer.OrdinalIgnoreCase).Should().BeEmpty();
        (result.WrittenFiles.Count + result.SkippedFiles.Count).Should().Be(manifest.Files.Count);
    }

    private static void AssertReadOnly(IReadOnlyList<string> list)
    {
        var asList = (IList<string>)list;
        asList.IsReadOnly.Should().BeTrue();
        ((Action)(() => asList.Add("extra"))).Should().Throw<NotSupportedException>();
        ((Action)(() => asList.Clear())).Should().Throw<NotSupportedException>();
    }

    private static async Task AssertUtf8WithoutBomAsync(string root, string file)
    {
        var bytes = await File.ReadAllBytesAsync(FullPathOf(root, file));
        bytes.AsSpan().StartsWith(Utf8Bom).Should().BeFalse($"'{file}' must not start with a UTF-8 BOM");
        var decode = () => StrictUtf8.GetString(bytes);
        decode.Should().NotThrow($"'{file}' must be valid UTF-8");
    }

    private static async Task AssertFullyRenderedAsync(string root, string file)
    {
        var content = await File.ReadAllTextAsync(FullPathOf(root, file));
        UnrenderedToken.Matches(content).Select(match => match.Value).Should().BeEmpty(file);
        content.Should().Contain(RepoNameValue, file);
    }

    private static bool IsTokenized(byte[] sourceBytes)
    {
        var sourceText = Encoding.UTF8.GetString(sourceBytes);
        return AllTokens.Any(token => sourceText.Contains(token, StringComparison.Ordinal));
    }

    private static async Task SeedAsync(string root, IReadOnlyDictionary<string, byte[]> files)
    {
        foreach (var (file, bytes) in files)
        {
            var fullPath = FullPathOf(root, file);
            Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
            await File.WriteAllBytesAsync(fullPath, bytes);
        }
    }

    private static async Task<SortedDictionary<string, byte[]>> SnapshotAsync(string root)
    {
        var snapshot = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var file in FilesOnDisk(root))
        {
            snapshot[file] = await File.ReadAllBytesAsync(FullPathOf(root, file));
        }

        return snapshot;
    }

    private static List<string> ExpectedFullPaths(string root, IEnumerable<string> relativePaths) =>
        relativePaths.Select(file => Path.GetFullPath(FullPathOf(Path.GetFullPath(root), file))).ToList();

    private static List<string> FilesOnDisk(string root) =>
        Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'))
            .OrderBy(file => file, StringComparer.Ordinal)
            .ToList();

    private static string FullPathOf(string root, string relativePath) =>
        Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar));

    private static byte[] StripBom(byte[] bytes) =>
        bytes.AsSpan().StartsWith(Utf8Bom) ? bytes[Utf8Bom.Length..] : bytes;

    private static ProjectType Parse(string projectTypeName) => ProjectType.Parse(projectTypeName).Value;
}
