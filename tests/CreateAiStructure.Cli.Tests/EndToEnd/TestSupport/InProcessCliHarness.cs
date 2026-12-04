using CreateAiStructure.Application.Runtime;
using CreateAiStructure.Cli.Composition;
using CreateAiStructure.Cli.ConsoleIo;
using CreateAiStructure.Domain.Scaffolding;
using CreateAiStructure.Domain.Templates;
using CreateAiStructure.Domain.Workflow;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NSubstitute;

namespace CreateAiStructure.Cli.Tests.EndToEnd.TestSupport;

/// <summary>
/// Runs the real CLI composition root in-process inside an <see cref="EndToEndSandbox"/>, substituting only
/// <see cref="IProcessRunner"/> (a <see cref="ScriptedProcessRunner"/>), <see cref="IDetachedProcessLauncher"/> and
/// <see cref="IEnvironmentProvider"/>. Also offers the disk seeding, snapshot and rendering assertions shared by the
/// end-to-end scenarios.
/// </summary>
internal sealed class InProcessCliHarness : IDisposable
{
    /// <summary>The repository name passed to <c>--repo</c>.</summary>
    public const string TestRepositoryName = "e2e-sample-repo";

    private static readonly byte[] Utf8Bom = [0xEF, 0xBB, 0xBF];

    private readonly StringWriter _out = new();
    private readonly StringWriter _error = new();

    public EndToEndSandbox Sandbox { get; } = new();

    public ScriptedProcessRunner ProcessRunner { get; } = new();

    public IDetachedProcessLauncher DetachedLauncher { get; } = Substitute.For<IDetachedProcessLauncher>();

    /// <summary>Gets <c>&lt;work&gt;/&lt;repo&gt;</c>, the repository directory under the sandbox working directory.</summary>
    public string RepositoryDirectory => Path.Combine(Sandbox.WorkingDirectory, TestRepositoryName);

    public string StandardOutput => _out.ToString();

    public string StandardError => _error.ToString();

    /// <summary>Gets the standard output split into lines (line endings normalized, trailing newline removed).</summary>
    public string[] OutputLines => StandardOutput.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');

    public void Dispose()
    {
        _out.Dispose();
        _error.Dispose();
        Sandbox.Dispose();
    }

    /// <summary>
    /// Runs <c>--type &lt;type&gt; --repo e2e-sample-repo</c>, followed by <paramref name="extraArguments"/> (if any),
    /// from <paramref name="currentDirectory"/> (default: the sandbox working directory).
    /// </summary>
    public async Task<int> RunAsync(string type, string? currentDirectory = null, IReadOnlyList<string>? extraArguments = null)
    {
        var services = new ServiceCollection().AddCreateAiStructureServices(new ConsoleStreams(_out, _error));
        services.Replace(ServiceDescriptor.Singleton<IProcessRunner>(ProcessRunner));
        services.Replace(ServiceDescriptor.Singleton(DetachedLauncher));
        services.Replace(ServiceDescriptor.Singleton<IEnvironmentProvider>(new SandboxEnvironmentProvider(Sandbox, currentDirectory)));

        await using var provider = CliServiceProviderFactory.Build(services);
        var runner = provider.GetRequiredService<CliRunner>();

        return await runner.RunAsync(["--type", type, "--repo", TestRepositoryName, .. extraArguments ?? []], CancellationToken.None);
    }

    /// <summary>Runs the CLI (see <see cref="RunAsync"/>) and asserts exit code 0 with an empty standard error.</summary>
    public async Task RunSuccessfullyAsync(string type, string? currentDirectory = null, IReadOnlyList<string>? extraArguments = null)
    {
        var exitCode = await RunAsync(type, currentDirectory, extraArguments);

        StandardError.Should().BeEmpty();
        exitCode.Should().Be(CliExitCodes.Success);
    }

    /// <summary>
    /// Scripts the responses of a clean, valid existing local clone: <c>rev-parse --is-inside-work-tree</c> prints
    /// <c>true</c>, <c>--show-prefix</c> prints nothing, <c>status --porcelain</c> is clean, and <c>fetch</c>,
    /// <c>show-ref</c> (both <c>origin/main</c> and local <c>main</c> exist), <c>checkout main</c> and
    /// <c>pull --ff-only</c> succeed. <c>remote get-url origin</c> uses the runner default (a GitHub URL).
    /// </summary>
    public void ScriptCleanExistingClone() =>
        ProcessRunner
            .On("git", ["rev-parse", "--is-inside-work-tree"], ScriptedProcessRunner.Success("true\n"))
            .On("git", ["rev-parse", "--show-prefix"], ScriptedProcessRunner.Success())
            .On("git", ["status", "--porcelain"], ScriptedProcessRunner.Success())
            .On("git", ["fetch", "origin"], ScriptedProcessRunner.Success())
            .On("git", ["show-ref", "--verify", "--quiet"], ScriptedProcessRunner.Success())
            .On("git", ["checkout", "main"], ScriptedProcessRunner.Success())
            .On("git", ["pull", "--ff-only", "origin", "main"], ScriptedProcessRunner.Success());

    /// <summary>The git validation + <c>origin/main</c> sync commands run against an existing clone, in order.</summary>
    public static IReadOnlyList<string> ExistingCloneValidationAndSync(string repositoryDirectory) =>
    [
        Describe(repositoryDirectory, "git", "rev-parse", "--is-inside-work-tree"),
        Describe(repositoryDirectory, "git", "rev-parse", "--show-prefix"),
        Describe(repositoryDirectory, "git", "remote", "get-url", "origin"),
        Describe(repositoryDirectory, "git", "status", "--porcelain"),
        .. OriginMainSync(repositoryDirectory),
    ];

    /// <summary>The <c>origin/main</c> sync commands, in order, when both <c>origin/main</c> and local <c>main</c> exist.</summary>
    public static IReadOnlyList<string> OriginMainSync(string repositoryDirectory) =>
    [
        Describe(repositoryDirectory, "git", "fetch", "origin"),
        Describe(repositoryDirectory, "git", "show-ref", "--verify", "--quiet", "refs/remotes/origin/main"),
        Describe(repositoryDirectory, "git", "show-ref", "--verify", "--quiet", "refs/heads/main"),
        Describe(repositoryDirectory, "git", "checkout", "main"),
        Describe(repositoryDirectory, "git", "pull", "--ff-only", "origin", "main"),
    ];

    /// <summary>
    /// The finalizer commands, in order: <c>depviz init</c>, one <c>gh label create --force</c> per
    /// <see cref="WorkflowLabelCatalog.All"/> entry, <c>git add --all</c>, <c>git diff --cached --quiet</c> and, when
    /// <paramref name="committed"/>, <c>git commit</c> + <c>git push</c>.
    /// </summary>
    public static IReadOnlyList<string> FinalizationCalls(string repositoryDirectory, bool committed)
    {
        List<string> calls = [Describe(repositoryDirectory, "depviz", "init")];
        foreach (var label in WorkflowLabelCatalog.All)
        {
            calls.Add(Describe(
                repositoryDirectory,
                "gh", "label", "create", "--color", label.ColorHex, "--description", label.Description, "--force", "--", label.Name));
        }

        calls.Add(Describe(repositoryDirectory, "git", "add", "--all"));
        calls.Add(Describe(repositoryDirectory, "git", "diff", "--cached", "--quiet"));
        if (committed)
        {
            calls.Add(Describe(repositoryDirectory, "git", "commit", "-m", "chore: initialize AI workflow structure"));
            calls.Add(Describe(repositoryDirectory, "git", "push", "-u", "origin", "main"));
        }

        return calls;
    }

    /// <summary>Gets the recorded calls formatted with <see cref="Describe"/>.</summary>
    public IReadOnlyList<string> DescribedCalls =>
        [.. ProcessRunner.Calls.Select(call => Describe(call.WorkingDirectory, call.FileName, [.. call.Arguments]))];

    /// <summary>Formats one invocation as <c>[cwd] file arg1 | arg2 | …</c>.</summary>
    public static string Describe(string? workingDirectory, string fileName, params string[] arguments) =>
        $"[{workingDirectory}] {fileName} {string.Join(" | ", arguments)}";

    public static TemplateManifest ManifestFor(string type) => TemplateManifest.For(ProjectType.Parse(type).Value);

    /// <summary>Resolves a forward-slash relative path under <paramref name="directory"/> to a full path.</summary>
    public static string PathUnder(string directory, string relativePath) =>
        Path.GetFullPath(Path.Combine(directory, relativePath.Replace('/', Path.DirectorySeparatorChar)));

    /// <summary>Writes <paramref name="content"/> (UTF-8, no BOM) to <paramref name="relativePath"/> under <paramref name="directory"/>.</summary>
    public static void SeedFile(string directory, string relativePath, string content)
    {
        var path = PathUnder(directory, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    /// <summary>Seeds every relative path → content pair of <paramref name="files"/> under <paramref name="directory"/>.</summary>
    public static void SeedFiles(string directory, IReadOnlyDictionary<string, string> files)
    {
        foreach (var (relativePath, content) in files)
        {
            SeedFile(directory, relativePath, content);
        }
    }

    /// <summary>Captures every file under <paramref name="directory"/> as full path → bytes.</summary>
    public static Dictionary<string, byte[]> Snapshot(string directory) =>
        Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
            .ToDictionary(path => path, File.ReadAllBytes, StringComparer.OrdinalIgnoreCase);

    /// <summary>Asserts every file in <paramref name="before"/> still exists with identical bytes.</summary>
    public static void ShouldBeByteForByteUnchanged(IReadOnlyDictionary<string, byte[]> before)
    {
        foreach (var (path, bytes) in before)
        {
            File.ReadAllBytes(path).Should().Equal(bytes, "'{0}' must be left byte-for-byte untouched", path);
        }
    }

    /// <summary>Asserts each file exists, is non-empty, has no UTF-8 BOM and contains no unresolved <c>{{</c> token.</summary>
    public static void ShouldBeRenderedWithoutBomOrTokens(IEnumerable<string> paths)
    {
        foreach (var path in paths)
        {
            var bytes = File.ReadAllBytes(path);
            bytes.Should().NotBeEmpty("'{0}' is a rendered template", path);
            bytes.Take(Utf8Bom.Length).Should().NotEqual(Utf8Bom, "'{0}' must be written as UTF-8 without a BOM", path);
            File.ReadAllText(path).Should().NotContain("{{", "'{0}' must have every token resolved", path);
        }
    }
}
