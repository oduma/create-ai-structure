using System.Text;
using System.Text.RegularExpressions;
using CreateAiStructure.Application.Templates;
using CreateAiStructure.Domain.Common;
using CreateAiStructure.Domain.Scaffolding;
using CreateAiStructure.Domain.Templates;
using CreateAiStructure.Infrastructure.Runtime;
using CreateAiStructure.Infrastructure.Templates;
using CreateAiStructure.Tests.Shared;
using FluentAssertions;

namespace CreateAiStructure.Infrastructure.Tests.Templates;

/// <summary>
/// End-to-end specification of force-overwrite materialization (Epic #75 FR-5; AC-7, AC-9, AC-10; Sub-Issue #80):
/// the real embedded resources, the real renderer and the real <see cref="SystemFileSystem"/> drive
/// <see cref="IIncrementalTemplateMaterializer.MaterializeMissingAsync(TemplateManifest, TemplateRenderContext, string, bool, CancellationToken)"/>
/// into greenfield, partially populated and fully populated temp directories for every project type.
/// </summary>
public class TemplateMaterializerForceOverwriteDiskTests
{
    private const string RepoNameValue = "force-overwrite-disk-repo";
    private const string ClaudeTemplatePath = "CLAUDE.md";
    private const string PoAgentTemplatePath = ".agents/agents/po/agent.md";
    private const string GitIgnorePath = ".gitignore";
    private const string TddAgentPath = ".claude/agents/TDD-Specialist.md";
    private const string UnrelatedReadmePath = "README.md";
    private const string UnrelatedSourcePath = "src/App.cs";
    private const string StaleClaudeText = "# My stale custom CLAUDE.md";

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
    public async Task ForceOverwrite_into_an_empty_directory_writes_every_manifest_file_and_overwrites_and_skips_none(
        string projectTypeName, int expectedCount)
    {
        var projectType = Parse(projectTypeName);
        var manifest = TemplateManifest.For(projectType);
        using var target = new TempDirectory();

        var result = await MaterializeAsync(projectType, target.Path, forceOverwrite: true);

        result.IsSuccess.Should().BeTrue(result.IsFailure ? result.Error.Message : string.Empty);
        AssertInvariants(result.Value, manifest);
        result.Value.SkippedFiles.Should().BeEmpty();
        result.Value.OverwrittenFiles.Should().BeEmpty();
        result.Value.WrittenFiles.Should().HaveCount(expectedCount);
        result.Value.WrittenFiles.Should().Equal(ExpectedFullPaths(target.Path, manifest.Files));
        FilesOnDisk(target.Path).Should().Equal(manifest.Files.OrderBy(file => file, StringComparer.Ordinal));
        await AssertFreshRenderAsync(target.Path, manifest, expectedCount);
    }

    [Theory]
    [MemberData(nameof(ProjectTypesWithFileCounts))]
    public async Task ForceOverwrite_into_a_partial_repository_overwrites_seeded_files_writes_missing_ones_and_leaves_unrelated_files(
        string projectTypeName, int expectedCount)
    {
        var projectType = Parse(projectTypeName);
        var manifest = TemplateManifest.For(projectType);
        using var target = new TempDirectory();
        var seeded = PartialRepositorySeed();
        await SeedAsync(target.Path, seeded);
        var seededManifestFiles = manifest.Files.Where(seeded.ContainsKey).ToList();
        seededManifestFiles.Should().HaveCount(3);
        var tddSourceBytes = StripBom(await File.ReadAllBytesAsync(FullPathOf(TemplatesRoot, TddAgentPath)));
        seeded[TddAgentPath].Length.Should().NotBe(tddSourceBytes.Length, "the seeded TDD agent must differ in length");

        var result = await MaterializeAsync(projectType, target.Path, forceOverwrite: true);

        result.IsSuccess.Should().BeTrue(result.IsFailure ? result.Error.Message : string.Empty);
        AssertInvariants(result.Value, manifest);
        result.Value.SkippedFiles.Should().BeEmpty();
        result.Value.WrittenFiles.Should().HaveCount(expectedCount);
        result.Value.WrittenFiles.Should().Equal(ExpectedFullPaths(target.Path, manifest.Files));
        result.Value.OverwrittenFiles.Should().Equal(ExpectedFullPaths(target.Path, seededManifestFiles));
        result.Value.OverwrittenFiles.Should().BeSubsetOf(result.Value.WrittenFiles);

        await AssertUnrelatedFilesUntouchedAsync(target.Path, result.Value, seeded);

        var missingFiles = manifest.Files.Where(file => !seeded.ContainsKey(file)).ToList();
        missingFiles.Should().Contain(PoAgentTemplatePath);
        foreach (var file in missingFiles)
        {
            File.Exists(FullPathOf(target.Path, file)).Should().BeTrue($"missing file '{file}' must be created");
        }

        foreach (var file in seededManifestFiles)
        {
            (await File.ReadAllBytesAsync(FullPathOf(target.Path, file))).Should().NotEqual(seeded[file], file);
        }

        (await File.ReadAllTextAsync(FullPathOf(target.Path, ClaudeTemplatePath))).Should().NotContain(StaleClaudeText);
        (await File.ReadAllBytesAsync(FullPathOf(target.Path, TddAgentPath))).Should().Equal(tddSourceBytes);
        await AssertFreshRenderAsync(target.Path, manifest, expectedCount);
        FilesOnDisk(target.Path).Should().Equal(
            manifest.Files.Concat([UnrelatedReadmePath, UnrelatedSourcePath]).OrderBy(file => file, StringComparer.Ordinal));
    }

    [Theory]
    [MemberData(nameof(ProjectTypesWithFileCounts))]
    public async Task ForceOverwrite_into_a_fully_populated_repository_overwrites_every_edited_file_with_a_fresh_render(
        string projectTypeName, int expectedCount)
    {
        var projectType = Parse(projectTypeName);
        var manifest = TemplateManifest.For(projectType);
        using var target = new TempDirectory();

        var first = await MaterializeAsync(projectType, target.Path, forceOverwrite: false);
        first.IsSuccess.Should().BeTrue(first.IsFailure ? first.Error.Message : string.Empty);
        var freshSnapshot = await SnapshotAsync(target.Path);
        freshSnapshot.Should().HaveCount(expectedCount);

        var edits = manifest.Files.ToDictionary(
            file => file,
            file => (byte[])[.. Utf8Bom, .. Encoding.UTF8.GetBytes($"# locally edited {file}\r\n{{{{REPO_NAME}}}}\r\n")],
            StringComparer.Ordinal);
        var unrelated = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            [UnrelatedReadmePath] = Encoding.UTF8.GetBytes("# Existing project\n"),
            [UnrelatedSourcePath] = Encoding.UTF8.GetBytes("public static class App { }\n"),
        };
        await SeedAsync(target.Path, edits);
        await SeedAsync(target.Path, unrelated);

        var second = await MaterializeAsync(projectType, target.Path, forceOverwrite: true);

        second.IsSuccess.Should().BeTrue(second.IsFailure ? second.Error.Message : string.Empty);
        AssertInvariants(second.Value, manifest);
        var allPaths = ExpectedFullPaths(target.Path, manifest.Files);
        second.Value.SkippedFiles.Should().BeEmpty();
        second.Value.WrittenFiles.Should().HaveCount(expectedCount);
        second.Value.WrittenFiles.Should().Equal(allPaths);
        second.Value.OverwrittenFiles.Should().Equal(allPaths);

        await AssertUnrelatedFilesUntouchedAsync(target.Path, second.Value, unrelated);

        foreach (var (file, bytes) in freshSnapshot)
        {
            (await File.ReadAllBytesAsync(FullPathOf(target.Path, file))).Should().Equal(
                bytes, $"'{file}' must be replaced by a fresh render");
        }

        await AssertFreshRenderAsync(target.Path, manifest, expectedCount);
        FilesOnDisk(target.Path).Should().Equal(
            manifest.Files.Concat(unrelated.Keys).OrderBy(file => file, StringComparer.Ordinal));
    }

    [Theory]
    [MemberData(nameof(ProjectTypesWithFileCounts))]
    public async Task ForceOverwrite_false_on_a_partial_repository_matches_the_four_parameter_overload(
        string projectTypeName, int expectedCount)
    {
        var projectType = Parse(projectTypeName);
        var manifest = TemplateManifest.For(projectType);
        using var explicitTarget = new TempDirectory();
        using var defaultTarget = new TempDirectory();
        var seeded = PartialRepositorySeed();
        await SeedAsync(explicitTarget.Path, seeded);
        await SeedAsync(defaultTarget.Path, seeded);

        var explicitResult = await MaterializeAsync(projectType, explicitTarget.Path, forceOverwrite: false);
        var defaultResult = await MaterializeWithFourParameterOverloadAsync(projectType, defaultTarget.Path);

        explicitResult.IsSuccess.Should().BeTrue(explicitResult.IsFailure ? explicitResult.Error.Message : string.Empty);
        defaultResult.IsSuccess.Should().BeTrue(defaultResult.IsFailure ? defaultResult.Error.Message : string.Empty);
        AssertInvariants(explicitResult.Value, manifest);
        AssertInvariants(defaultResult.Value, manifest);

        var seededManifestFiles = manifest.Files.Where(seeded.ContainsKey).ToList();
        var missingFiles = manifest.Files.Where(file => !seeded.ContainsKey(file)).ToList();
        explicitResult.Value.OverwrittenFiles.Should().BeEmpty();
        defaultResult.Value.OverwrittenFiles.Should().BeEmpty();
        explicitResult.Value.WrittenFiles.Should().HaveCount(expectedCount - 3);
        explicitResult.Value.WrittenFiles.Should().Equal(ExpectedFullPaths(explicitTarget.Path, missingFiles));
        explicitResult.Value.SkippedFiles.Should().Equal(ExpectedFullPaths(explicitTarget.Path, seededManifestFiles));
        RelativeTo(explicitTarget.Path, explicitResult.Value.WrittenFiles)
            .Should().Equal(RelativeTo(defaultTarget.Path, defaultResult.Value.WrittenFiles));
        RelativeTo(explicitTarget.Path, explicitResult.Value.SkippedFiles)
            .Should().Equal(RelativeTo(defaultTarget.Path, defaultResult.Value.SkippedFiles));

        foreach (var (file, bytes) in seeded)
        {
            (await File.ReadAllBytesAsync(FullPathOf(explicitTarget.Path, file))).Should().Equal(bytes, $"'{file}' was pre-seeded");
        }

        var explicitSnapshot = await SnapshotAsync(explicitTarget.Path);
        var defaultSnapshot = await SnapshotAsync(defaultTarget.Path);
        explicitSnapshot.Keys.Should().Equal(defaultSnapshot.Keys);
        foreach (var (file, bytes) in explicitSnapshot)
        {
            bytes.Should().Equal(defaultSnapshot[file], file);
        }
    }

    // ---------------------------------------------------------------- helpers

    private static Dictionary<string, byte[]> PartialRepositorySeed() => new(StringComparer.Ordinal)
    {
        [ClaudeTemplatePath] = Encoding.UTF8.GetBytes($"{StaleClaudeText}\n{{{{REPO_NAME}}}} stays verbatim.\n"),
        [GitIgnorePath] = Encoding.UTF8.GetBytes("bin/\nobj/\n# customized\n"),
        [TddAgentPath] = [.. Utf8Bom, .. Encoding.UTF8.GetBytes("# Customized TDD specialist (with BOM)\r\n")],
        [UnrelatedReadmePath] = Encoding.UTF8.GetBytes("# Existing project\n"),
        [UnrelatedSourcePath] = Encoding.UTF8.GetBytes("public static class App { }\n"),
    };

    private static Task<Result<TemplateMaterializationResult>> MaterializeAsync(
        ProjectType projectType, string targetDirectory, bool forceOverwrite)
    {
        var (sut, manifest, context) = CreateSut(projectType);
        return sut.MaterializeMissingAsync(manifest, context, targetDirectory, forceOverwrite);
    }

    private static Task<Result<TemplateMaterializationResult>> MaterializeWithFourParameterOverloadAsync(
        ProjectType projectType, string targetDirectory)
    {
        var (sut, manifest, context) = CreateSut(projectType);
        return sut.MaterializeMissingAsync(manifest, context, targetDirectory);
    }

    private static (IIncrementalTemplateMaterializer Sut, TemplateManifest Manifest, TemplateRenderContext Context) CreateSut(
        ProjectType projectType)
    {
        var manifest = TemplateManifest.For(projectType);
        var context = new TemplateRenderContext(RepositoryName.Create(RepoNameValue).Value, manifest);
        IIncrementalTemplateMaterializer sut = new TemplateMaterializer(
            new EmbeddedTemplateResourceProvider(), new TemplateRenderer(), new SystemFileSystem());

        return (sut, manifest, context);
    }

    private static void AssertInvariants(TemplateMaterializationResult result, TemplateManifest manifest)
    {
        AssertReadOnly(result.WrittenFiles);
        AssertReadOnly(result.SkippedFiles);
        AssertReadOnly(result.OverwrittenFiles);
        result.WrittenFiles.Intersect(result.SkippedFiles, StringComparer.OrdinalIgnoreCase).Should().BeEmpty();
        (result.WrittenFiles.Count + result.SkippedFiles.Count).Should().Be(manifest.Files.Count);
        result.OverwrittenFiles.Should().BeSubsetOf(result.WrittenFiles);
    }

    private static void AssertReadOnly(IReadOnlyList<string> list)
    {
        var asList = (IList<string>)list;
        asList.IsReadOnly.Should().BeTrue();
        ((Action)(() => asList.Add("extra"))).Should().Throw<NotSupportedException>();
        ((Action)(() => asList.Clear())).Should().Throw<NotSupportedException>();
    }

    private static async Task AssertUnrelatedFilesUntouchedAsync(
        string root, TemplateMaterializationResult result, IReadOnlyDictionary<string, byte[]> expected)
    {
        foreach (var unrelated in new[] { UnrelatedReadmePath, UnrelatedSourcePath })
        {
            var fullPath = Path.GetFullPath(FullPathOf(root, unrelated));
            result.WrittenFiles.Should().NotContain(fullPath);
            result.SkippedFiles.Should().NotContain(fullPath);
            result.OverwrittenFiles.Should().NotContain(fullPath);
            (await File.ReadAllBytesAsync(fullPath)).Should().Equal(expected[unrelated], $"'{unrelated}' is outside the manifest");
        }
    }

    /// <summary>
    /// Asserts every manifest file is strict UTF-8 without a BOM, the tokenized files are fully rendered, and every
    /// non-tokenized file is byte-identical to its source under <c>templates/</c>.
    /// </summary>
    private static async Task AssertFreshRenderAsync(string root, TemplateManifest manifest, int expectedCount)
    {
        foreach (var file in manifest.Files)
        {
            await AssertUtf8WithoutBomAsync(root, file);
        }

        foreach (var file in new[] { ClaudeTemplatePath, PoAgentTemplatePath })
        {
            await AssertFullyRenderedAsync(root, file);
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
            var writtenBytes = await File.ReadAllBytesAsync(FullPathOf(root, file));
            writtenBytes.Should().Equal(sourceBytes, $"'{file}' has no tokens and must be byte-identical to its source");
        }

        nonTokenizedCount.Should().Be(expectedCount - 2, "only CLAUDE.md and the PO agent carry tokens");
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

    private static List<string> RelativeTo(string root, IEnumerable<string> fullPaths) =>
        fullPaths.Select(path => Path.GetRelativePath(Path.GetFullPath(root), path).Replace('\\', '/')).ToList();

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
