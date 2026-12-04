using System.Text;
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
/// Real-disk specification of reparse-point rejection (Epic #76 FR-1.3, AC-3; Sub-Issue #84): the real embedded
/// resources, the real renderer and the real <see cref="SystemFileSystem"/> materialize into a repository whose
/// <c>.claude</c> directory is a junction (Windows, <c>mklink /J</c>, no elevation needed) or directory symlink (other
/// platforms) pointing outside the repository. Every mode must fail with
/// <see cref="TemplateMaterializer.ReparsePointNotAllowed"/>, leave the outside directory byte-for-byte unchanged and
/// write nothing into the repository.
/// </summary>
public class TemplateMaterializerReparsePointIntegrationTests
{
    private const string RepoNameValue = "reparse-point-disk-repo";
    private const string StrictMode = "strict";
    private const string SkipMode = "incremental skip";
    private const string ForceMode = "incremental force-overwrite";
    private const string LinkedDirectory = ".claude";

    // A manifest file reached through the junction: strict mode would refuse it, skip mode would skip it and force mode
    // would overwrite it through the link if the junction were not rejected first.
    private const string TddAgentRelativeToLink = "agents/TDD-Specialist.md";
    private const string OutsideOnlyRelative = "outside-only.txt";

    private static readonly byte[] OutsideTddAgentBytes = Encoding.UTF8.GetBytes("# outside TDD agent - must never change\n");
    private static readonly byte[] OutsideOnlyBytes = Encoding.UTF8.GetBytes("outside sentinel\n");

    public static TheoryData<string, string> ModesAndProjectTypes()
    {
        var data = new TheoryData<string, string>();
        foreach (var mode in new[] { StrictMode, SkipMode, ForceMode })
        {
            foreach (var projectType in new[] { "webApp", "api", "console", "MAUI" })
            {
                data.Add(mode, projectType);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(ModesAndProjectTypes))]
    public async Task Materializing_into_a_repository_whose_dot_claude_directory_is_a_junction_fails_with_ReparsePointNotAllowed_and_touches_nothing(
        string mode, string projectTypeName)
    {
        var projectType = ProjectType.Parse(projectTypeName).Value;
        using var repository = new TempDirectory();
        using var outside = new TempDirectory();
        await SeedOutsideAsync(outside.Path);
        var outsideBefore = await SnapshotAsync(outside.Path);
        var link = Path.Combine(repository.Path, LinkedDirectory);
        DirectoryJunction.Create(link, outside.Path);
        try
        {
            new DirectoryInfo(link).Attributes.HasFlag(FileAttributes.ReparsePoint)
                .Should().BeTrue("the test fixture must be a real reparse point");

            var (isFailure, error) = await MaterializeAsync(mode, projectType, repository.Path);

            isFailure.Should().BeTrue($"{mode} must reject the junction");
            error!.Code.Should().Be(TemplateMaterializer.ReparsePointNotAllowed);
            error.Message.Should().Contain(".claude/");
            error.Message.Should().Contain(Path.GetFullPath(link));

            (await SnapshotAsync(outside.Path)).Should().BeEquivalentTo(outsideBefore, "the outside directory must be unchanged");
            FilesInRepositoryExcludingTheLink(repository.Path).Should().BeEmpty("nothing may be written into the repository");
            Directory.GetDirectories(repository.Path).Should().Equal(link);
            new DirectoryInfo(link).Attributes.HasFlag(FileAttributes.ReparsePoint)
                .Should().BeTrue("the junction itself must be left in place");
        }
        finally
        {
            // Remove only the link, never its target, before the repository directory is cleaned up.
            DirectoryJunction.Delete(link);
        }

        Directory.Exists(outside.Path).Should().BeTrue();
        File.Exists(Path.Combine(outside.Path, OutsideOnlyRelative)).Should().BeTrue();
    }

    // ---------------------------------------------------------------- helpers

    private static async Task<(bool IsFailure, DomainError? Error)> MaterializeAsync(
        string mode, ProjectType projectType, string targetDirectory)
    {
        var manifest = TemplateManifest.For(projectType);
        var context = new TemplateRenderContext(RepositoryName.Create(RepoNameValue).Value, manifest);
        var sut = new TemplateMaterializer(
            new EmbeddedTemplateResourceProvider(), new TemplateRenderer(), new SystemFileSystem());

        if (mode == StrictMode)
        {
            var strict = await ((ITemplateMaterializer)sut).MaterializeAsync(manifest, context, targetDirectory);
            return (strict.IsFailure, strict.IsFailure ? strict.Error : null);
        }

        var incremental = await ((IIncrementalTemplateMaterializer)sut).MaterializeMissingAsync(
            manifest, context, targetDirectory, forceOverwrite: mode == ForceMode);
        return (incremental.IsFailure, incremental.IsFailure ? incremental.Error : null);
    }

    private static async Task SeedOutsideAsync(string outsideRoot)
    {
        var tddAgent = Path.Combine(outsideRoot, TddAgentRelativeToLink.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(tddAgent)!);
        await File.WriteAllBytesAsync(tddAgent, OutsideTddAgentBytes);
        await File.WriteAllBytesAsync(Path.Combine(outsideRoot, OutsideOnlyRelative), OutsideOnlyBytes);
    }

    private static async Task<Dictionary<string, byte[]>> SnapshotAsync(string root)
    {
        var snapshot = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var entry in Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(root, entry);
            snapshot[relative] = File.Exists(entry) ? await File.ReadAllBytesAsync(entry) : [];
        }

        return snapshot;
    }

    /// <summary>Lists every file under <paramref name="root"/> without descending into reparse points.</summary>
    private static List<string> FilesInRepositoryExcludingTheLink(string root) =>
        Directory.EnumerateFiles(
                root,
                "*",
                new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    AttributesToSkip = FileAttributes.ReparsePoint,
                    IgnoreInaccessible = false,
                })
            .ToList();
}
