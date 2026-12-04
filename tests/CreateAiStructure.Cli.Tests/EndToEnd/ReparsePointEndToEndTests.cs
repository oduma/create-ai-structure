using CreateAiStructure.Cli.Tests.EndToEnd.TestSupport;
using FluentAssertions;
using static CreateAiStructure.Cli.Tests.EndToEnd.TestSupport.InProcessCliHarness;

namespace CreateAiStructure.Cli.Tests.EndToEnd;

/// <summary>
/// AC-8 scenario 7 / issue #81: an existing local clone whose <c>.claude</c> directory is an NTFS junction (a directory
/// symbolic link on other platforms) pointing outside the repository fails with
/// <c>TemplateMaterializer.ReparsePointNotAllowed</c> in both skip and force-overwrite modes, runs no downstream
/// command, and leaves the junction target and the pre-seeded files untouched. Runs unprivileged (<c>mklink /J</c>).
/// </summary>
public sealed class ReparsePointEndToEndTests : IDisposable
{
    private const string ProjectType = "webApp";

    private readonly InProcessCliHarness _harness = new();
    private readonly string _junctionPath;
    private readonly string _outsideDirectory;

    public ReparsePointEndToEndTests()
    {
        _harness.ScriptCleanExistingClone();
        _junctionPath = PathUnder(_harness.RepositoryDirectory, ".claude");
        _outsideDirectory = Path.Combine(_harness.Sandbox.Root, "outside-target");
    }

    public void Dispose()
    {
        // Remove the link itself first, never recursing into its target, then the sandbox tree.
        EndToEndDirectoryLink.Delete(_junctionPath);
        _harness.Dispose();
    }

    /// <summary>Skip mode (flag omitted) and force-overwrite mode.</summary>
    public static TheoryData<string[]> Modes => new()
    {
        { [] },
        { ["--force-overwrite", "true"] },
    };

    [Theory]
    [MemberData(nameof(Modes))]
    public async Task Claude_directory_junction_is_rejected_without_writing_or_running_downstream_commands(string[] arguments)
    {
        var repo = _harness.RepositoryDirectory;
        SeedFiles(repo, new Dictionary<string, string>
        {
            ["CLAUDE.md"] = "# My own CLAUDE.md\n",
            ["README.md"] = "# Existing project\n",
            ["src/App.cs"] = "namespace App;\n",
        });
        SeedFiles(_outsideDirectory, new Dictionary<string, string>
        {
            ["agents/TDD-Specialist.md"] = "# Outside file that must never be overwritten\n",
            ["notes.txt"] = "outside\n",
        });
        EndToEndDirectoryLink.Create(_junctionPath, _outsideDirectory);
        new DirectoryInfo(_junctionPath).LinkTarget.Should().NotBeNull("the planted .claude entry must be a reparse point");
        var repoBefore = SnapshotWithoutFollowingLinks(repo);
        var outsideBefore = Snapshot(_outsideDirectory);
        var firstClaudeFile = ManifestFor(ProjectType).Files.First(file => file.StartsWith(".claude/", StringComparison.Ordinal));

        var exitCode = await _harness.RunAsync(ProjectType, extraArguments: arguments);

        exitCode.Should().Be(CliExitCodes.ExecutionFailure);
        _harness.StandardOutput.Should().BeEmpty();
        _harness.StandardError.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n').Should().Equal(
            $"Error [TemplateMaterializer.ReparsePointNotAllowed]: Path '{_junctionPath}' for '{firstClaudeFile}' is a reparse point (symlink or junction); refusing to follow it.");

        _harness.DescribedCalls.Should().Equal(ExistingCloneValidationAndSync(repo));
        var runner = _harness.ProcessRunner;
        runner.CountCalls("depviz").Should().Be(0);
        runner.CountCalls("gh", "label").Should().Be(0);
        runner.CountCalls("git", "add").Should().Be(0);
        runner.CountCalls("git", "commit").Should().Be(0);
        runner.CountCalls("git", "push").Should().Be(0);
        runner.CountCalls("t3").Should().Be(0);

        outsideBefore.Should().HaveCount(2);
        ShouldBeByteForByteUnchanged(outsideBefore);
        Snapshot(_outsideDirectory).Keys.Should().BeEquivalentTo(outsideBefore.Keys, "nothing may be written through the junction");
        repoBefore.Should().HaveCount(3);
        ShouldBeByteForByteUnchanged(repoBefore);
        SnapshotWithoutFollowingLinks(repo).Keys.Should().BeEquivalentTo(repoBefore.Keys, "no template file may be written");
        new DirectoryInfo(_junctionPath).LinkTarget.Should().NotBeNull("the junction itself must be left in place");
    }

    /// <summary>Captures every file under <paramref name="directory"/> without descending into reparse points.</summary>
    private static Dictionary<string, byte[]> SnapshotWithoutFollowingLinks(string directory) =>
        new DirectoryInfo(directory)
            .EnumerateFiles("*", new EnumerationOptions
            {
                RecurseSubdirectories = true,
                AttributesToSkip = FileAttributes.ReparsePoint,
                IgnoreInaccessible = false,
            })
            .ToDictionary(file => file.FullName, file => File.ReadAllBytes(file.FullName), StringComparer.OrdinalIgnoreCase);
}
