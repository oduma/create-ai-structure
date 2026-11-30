using System.Text;

namespace CreateAiStructure.Cli.Tests.Publishing;

/// <summary>
/// An isolated temp tree for one real run of the published executable: a <c>shims</c> directory of offline
/// <c>.cmd</c> stand-ins for <c>git</c>, <c>gh</c>, <c>depviz</c> and <c>t3</c>, an empty <c>work</c> directory used as
/// the current directory, and empty sandbox directories used for the install-location and <c>gh</c> config variables.
/// </summary>
/// <remarks>
/// The shims make zero network calls and never evaluate their arguments; they only compare them against fixed literals:
/// <list type="bullet">
/// <item><c>gh api user</c> echoes <see cref="RemoteOwner"/>; <c>gh api repos/...</c> writes <c>HTTP 404</c> to stderr
/// and exits 1 (greenfield); <c>gh repo create --public --clone -- &lt;name&gt;</c> creates <c>&lt;cwd&gt;/&lt;name&gt;</c>;
/// every other <c>gh</c> call (e.g. <c>gh label create</c>) exits 0.</item>
/// <item><c>git rev-parse --is-inside-work-tree</c> prints <c>true</c>; <c>git rev-parse --show-prefix</c> prints an
/// empty line (repository root); <c>git remote get-url origin</c> echoes <see cref="RemoteOriginUrl"/>;
/// <c>git status --porcelain</c> prints nothing, or <c> M CLAUDE.md</c> when <see cref="WorkingTreeDirty"/> is set;
/// <c>git diff --cached --quiet</c> exits 1 when <see cref="HasStagedChanges"/> is set (the default), else 0; every
/// other <c>git</c> call (<c>show-ref</c>, <c>fetch</c>, <c>checkout</c>, <c>pull</c>, <c>add</c>, <c>commit</c>,
/// <c>push</c>, <c>branch</c>) exits 0.</item>
/// <item><c>depviz</c> and <c>t3</c> always exit 0.</item>
/// </list>
/// The per-run behaviour is passed to the shims through the sandbox-scoped <see cref="GitStatusDirtyVariable"/> and
/// <see cref="GitDiffExitVariable"/> variables of <see cref="Environment"/>, which are always set explicitly so that
/// nothing leaks in from the developer's environment.
/// </remarks>
internal sealed class StubToolSandbox : IDisposable
{
    /// <summary>The <c>origin</c> URL reported by the <c>git</c> shim.</summary>
    public const string RemoteOriginUrl = "https://github.com/test-owner/standalone-demo.git";

    /// <summary>The GitHub login reported by the <c>gh api user</c> shim.</summary>
    public const string RemoteOwner = "test-owner";

    /// <summary>The <c>git status --porcelain</c> line printed by the <c>git</c> shim for a dirty working tree.</summary>
    public const string DirtyStatusLine = " M CLAUDE.md";

    /// <summary>Set to <c>1</c> to make <c>git status --porcelain</c> report <see cref="DirtyStatusLine"/>.</summary>
    public const string GitStatusDirtyVariable = "STUB_GIT_STATUS_DIRTY";

    /// <summary>Set to <c>0</c> to make <c>git diff --cached --quiet</c> report nothing staged; any other value means staged.</summary>
    public const string GitDiffExitVariable = "STUB_GIT_DIFF_EXIT";

    // gh api user --jq .login: echoes the owner.
    // gh api repos/<owner>/<name> --jq .full_name: reports HTTP 404 on stderr and exits 1 (greenfield).
    // gh repo create --public --clone -- <name>: the repository name is the sixth argument.
    private const string GhShim = $"""
        @echo off
        if /I "%~1"=="api" if /I "%~2"=="user" goto user
        if /I "%~1"=="api" goto notfound
        if /I "%~1"=="repo" if /I "%~2"=="create" mkdir "%~6" || exit /b 1
        exit /b 0
        :user
        echo {RemoteOwner}
        exit /b 0
        :notfound
        echo HTTP 404 1>&2
        exit /b 1
        """;

    // Arguments are only ever compared against literals; the scenario switches are read from sandbox variables.
    // "echo(" prints an empty line; "echo  M" keeps the leading space of the porcelain status line.
    private const string GitShim = $"""
        @echo off
        if /I "%~1"=="rev-parse" if /I "%~2"=="--is-inside-work-tree" goto worktree
        if /I "%~1"=="rev-parse" if /I "%~2"=="--show-prefix" goto prefix
        if /I "%~1"=="remote" if /I "%~2"=="get-url" if /I "%~3"=="origin" goto remote
        if /I "%~1"=="status" if /I "%~2"=="--porcelain" goto status
        if /I "%~1"=="diff" if /I "%~2"=="--cached" goto diff
        exit /b 0
        :worktree
        echo true
        exit /b 0
        :prefix
        echo(
        exit /b 0
        :remote
        echo {RemoteOriginUrl}
        exit /b 0
        :status
        if "%{GitStatusDirtyVariable}%"=="1" echo {DirtyStatusLine}
        exit /b 0
        :diff
        if "%{GitDiffExitVariable}%"=="0" exit /b 0
        exit /b 1
        """;

    private const string SucceedingShim = """
        @echo off
        exit /b 0
        """;

    private readonly TemporaryDirectory _root = new("stub-run");

    public StubToolSandbox()
    {
        ShimDirectory = _root.CreateSubdirectory("shims");
        WorkingDirectory = _root.CreateSubdirectory("work");
        LocalApplicationDataDirectory = _root.CreateSubdirectory("localappdata");
        ProgramFilesDirectory = _root.CreateSubdirectory("programfiles");
        ProgramFilesX86Directory = _root.CreateSubdirectory("programfiles-x86");
        GhConfigDirectory = _root.CreateSubdirectory("gh-config");
        MissingT3DesktopExecutable = Path.Combine(_root.FullPath, "missing", "T3 Code.exe");

        WriteShim("gh", GhShim);
        WriteShim("git", GitShim);
        WriteShim("depviz", SucceedingShim);
        WriteShim("t3", SucceedingShim);
    }

    /// <summary>Gets the directory holding the <c>.cmd</c> shims.</summary>
    public string ShimDirectory { get; }

    /// <summary>Gets the empty directory used as the current directory of the run.</summary>
    public string WorkingDirectory { get; }

    /// <summary>Gets the empty directory used as <c>LOCALAPPDATA</c>.</summary>
    public string LocalApplicationDataDirectory { get; }

    /// <summary>Gets the empty directory used as <c>ProgramFiles</c>.</summary>
    public string ProgramFilesDirectory { get; }

    /// <summary>Gets the empty directory used as <c>ProgramFiles(x86)</c>.</summary>
    public string ProgramFilesX86Directory { get; }

    /// <summary>Gets the empty directory used as <c>GH_CONFIG_DIR</c>, so no real <c>gh</c> login is ever read.</summary>
    public string GhConfigDirectory { get; }

    /// <summary>Gets a non-existent sandbox path used as <c>T3CODE_DESKTOP_EXE</c>.</summary>
    public string MissingT3DesktopExecutable { get; }

    /// <summary>
    /// Gets or sets a value indicating whether the <c>git status --porcelain</c> shim reports a dirty working tree
    /// (<see cref="DirtyStatusLine"/>). Defaults to <see langword="false"/> (clean).
    /// </summary>
    public bool WorkingTreeDirty { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the <c>git diff --cached --quiet</c> shim reports staged changes (exit 1,
    /// so the commit and push follow) rather than nothing staged (exit 0). Defaults to <see langword="true"/>.
    /// </summary>
    public bool HasStagedChanges { get; set; } = true;

    /// <summary>
    /// Gets the environment overrides for the run: <c>PATH</c> limited to the shims and <c>%SystemRoot%\System32</c>
    /// (for <c>cmd.exe</c>), Windows <c>PATHEXT</c>, every GitHub credential/host variable removed, <c>GH_CONFIG_DIR</c>
    /// pointing at an empty sandbox directory, <c>T3CODE_DESKTOP_EXE</c> pointing at a non-existent sandbox file (the
    /// locator honours an existing override first, so this neutralises any real one), and empty sandbox directories as
    /// <c>LOCALAPPDATA</c>, <c>ProgramFiles</c> and <c>ProgramFiles(x86)</c>, plus the scenario switches
    /// <see cref="GitStatusDirtyVariable"/> and <see cref="GitDiffExitVariable"/> reflecting <see cref="WorkingTreeDirty"/>
    /// and <see cref="HasStagedChanges"/> at the time it is read.
    /// </summary>
    /// <remarks>
    /// The desktop locator reads <c>ProgramFiles</c>/<c>ProgramFiles(x86)</c> from the environment, so those overrides are
    /// effective; it resolves the per-user folder through the Windows known-folder API, which ignores the
    /// <c>LOCALAPPDATA</c> variable, so that override is defense-in-depth only. The real guarantee that no T3 GUI is
    /// started is the <c>t3</c> shim exiting 0, which keeps the launcher off its cold-start path (asserted by the test).
    /// </remarks>
    public IReadOnlyDictionary<string, string?> Environment => new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
    {
        ["PATH"] = $"{ShimDirectory};{System.Environment.GetFolderPath(System.Environment.SpecialFolder.System)}",
        ["PATHEXT"] = ".COM;.EXE;.BAT;.CMD",
        ["LOCALAPPDATA"] = LocalApplicationDataDirectory,
        ["ProgramFiles"] = ProgramFilesDirectory,
        ["ProgramFiles(x86)"] = ProgramFilesX86Directory,
        ["T3CODE_DESKTOP_EXE"] = MissingT3DesktopExecutable,
        ["GH_CONFIG_DIR"] = GhConfigDirectory,
        ["GH_TOKEN"] = null,
        ["GITHUB_TOKEN"] = null,
        ["GH_ENTERPRISE_TOKEN"] = null,
        ["GITHUB_ENTERPRISE_TOKEN"] = null,
        ["GH_HOST"] = null,
        [GitStatusDirtyVariable] = WorkingTreeDirty ? "1" : "0",
        [GitDiffExitVariable] = HasStagedChanges ? "1" : "0",
    };

    public void Dispose() => _root.Dispose();

    private void WriteShim(string toolName, string script) =>
        File.WriteAllText(
            Path.Combine(ShimDirectory, toolName + ".cmd"),
            script.ReplaceLineEndings("\r\n") + "\r\n",
            Encoding.ASCII);
}
