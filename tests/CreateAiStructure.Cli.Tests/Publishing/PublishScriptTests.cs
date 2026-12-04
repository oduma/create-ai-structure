using System.Text;
using System.Text.RegularExpressions;
using CreateAiStructure.Tests.Shared;
using FluentAssertions;

namespace CreateAiStructure.Cli.Tests.Publishing;

/// <summary>
/// AC-1/AC-2: <c>scripts/publish.ps1</c> is a pure-ASCII, Windows PowerShell 5.1 compatible script that parses cleanly,
/// rejects invalid parameters before any <c>dotnet</c> invocation and fails fast when the <c>dotnet</c> CLI is missing.
/// </summary>
/// <remarks>
/// The script is only ever run against a logging <c>dotnet.cmd</c> shim (or with no <c>dotnet</c> on <c>PATH</c> at all);
/// the real <c>dotnet build</c>/<c>dotnet publish</c> of the script is never invoked from tests (FR-7.1).
/// </remarks>
public sealed class PublishScriptTests
{
    private const string WindowsExecutableName = "create-ai-structure.exe";

    private const string UnixExecutableName = "create-ai-structure";

    private static readonly TimeSpan RunTimeout = TimeSpan.FromMinutes(2);

    private static readonly string ScriptPath = Path.Combine(ProjectFile.RepositoryRoot, "scripts", "publish.ps1");

    private static readonly Regex DriveLetterAbsolutePath = new(@"[A-Za-z]:\\", RegexOptions.CultureInvariant);

    [Fact]
    public void Script_exists() => File.Exists(ScriptPath).Should().BeTrue("{0} must exist", ScriptPath);

    [Fact]
    public void Script_is_pure_ascii()
    {
        var bytes = File.ReadAllBytes(ScriptPath);

        bytes.Should().NotBeEmpty();
        bytes.Select((value, index) => (value, index))
            .Where(entry => entry.value > 0x7F)
            .Select(entry => $"byte 0x{entry.value:X2} at offset {entry.index}")
            .Should().BeEmpty("the script must be pure ASCII so Windows PowerShell 5.1 reads it without a BOM");
    }

    [Theory]
    [InlineData("[CmdletBinding()]")]
    [InlineData("$ErrorActionPreference = \"Stop\"")]
    [InlineData("$PSScriptRoot")]
    public void Script_contains_the_required_construct(string required) =>
        ReadScript().Should().Contain(required);

    [Theory]
    [InlineData("??")]
    [InlineData(" && ")]
    [InlineData(" || ")]
    [InlineData("-AdditionalChildPath")]
    [InlineData("2>&1")]
    [InlineData("--no-build")]
    [InlineData("PublishSingleFile")]
    [InlineData("PublishTrimmed")]
    [InlineData("PublishAot")]
    public void Script_does_not_contain_the_forbidden_construct(string forbidden) =>
        ReadScript().Should().NotContain(forbidden);

    [Fact]
    public void Script_contains_no_drive_letter_absolute_path() =>
        DriveLetterAbsolutePath.Matches(ReadScript()).Select(match => match.Value)
            .Should().BeEmpty("the script must resolve every path from $PSScriptRoot");

    [WindowsOnlyFact]
    public async Task Script_parses_without_errors_under_windows_powershell() =>
        await AssertParsesWithoutErrorsAsync(ShimSandbox.WindowsPowerShellExecutable);

    [Fact]
    public async Task Script_parses_without_errors_under_powershell_core_when_available()
    {
        var pwsh = FindOnPath(OperatingSystem.IsWindows() ? "pwsh.exe" : "pwsh");
        if (pwsh is null)
        {
            // PowerShell 7+ is optional; Windows PowerShell 5.1 parsing is asserted separately.
            return;
        }

        await AssertParsesWithoutErrorsAsync(pwsh);
    }

    [WindowsOnlyFact]
    public Task Empty_runtime_is_rejected_before_dotnet_runs() =>
        AssertRejectedBeforeDotnetRunsAsync("-Runtime", ["-Runtime", ""]);

    [WindowsOnlyFact]
    public Task Whitespace_runtime_is_rejected_before_dotnet_runs() =>
        AssertRejectedBeforeDotnetRunsAsync("-Runtime", ["-Runtime", "   "]);

    [WindowsOnlyFact]
    public Task Runtime_containing_whitespace_is_rejected_before_dotnet_runs() =>
        AssertRejectedBeforeDotnetRunsAsync("-Runtime", ["-Runtime", "win x64"]);

    [WindowsOnlyFact]
    public Task Runtime_containing_a_double_quote_is_rejected_before_dotnet_runs() =>
        AssertRejectedBeforeDotnetRunsAsync("-Runtime", ["-Runtime", "win\"x64"]);

    [WindowsOnlyFact]
    public Task Runtime_starting_with_a_dash_is_rejected_before_dotnet_runs() =>
        AssertRejectedBeforeDotnetRunsAsync("-Runtime", ["-Runtime", "--foo"]);

    [WindowsOnlyFact]
    public Task Runtime_containing_a_parent_directory_segment_is_rejected_before_dotnet_runs() =>
        AssertRejectedBeforeDotnetRunsAsync("-Runtime", ["-Runtime", @"..\x"]);

    [WindowsOnlyFact]
    public Task Output_directory_containing_a_double_quote_is_rejected_before_dotnet_runs() =>
        AssertRejectedBeforeDotnetRunsAsync("-OutputDir", ["-OutputDir", "a\"b"]);

    [WindowsOnlyFact]
    public Task Empty_output_directory_is_rejected_before_dotnet_runs() =>
        AssertRejectedBeforeDotnetRunsAsync("-OutputDir", ["-OutputDir", ""]);

    [WindowsOnlyFact]
    public Task Whitespace_output_directory_is_rejected_before_dotnet_runs() =>
        AssertRejectedBeforeDotnetRunsAsync("-OutputDir", ["-OutputDir", "   "]);

    [WindowsOnlyFact]
    public Task Unknown_parameter_is_rejected_before_dotnet_runs() =>
        AssertRejectedBeforeDotnetRunsAsync("UnknownFlag", ["-UnknownFlag"]);

    [WindowsOnlyFact]
    public async Task Missing_dotnet_fails_the_pre_flight_check()
    {
        using var sandbox = new ShimSandbox();

        var result = await sandbox.RunScriptAsync([], includeDotnetShim: false);

        result.ExitCode.Should().Be(1, "{0}", result.Describe());
        result.StandardError.Should().Contain("dotnet", "{0}", result.Describe());
        sandbox.ReadInvocations().Should().BeEmpty();
    }

    [WindowsOnlyFact]
    public async Task Successful_run_invokes_release_build_then_self_contained_publish_exactly()
    {
        using var sandbox = new ShimSandbox { ExecutableToCreate = WindowsExecutableName };
        using var output = new TemporaryDirectory("publish-script-out");
        var outputDir = Path.Combine(output.FullPath, "exact");

        var result = await sandbox.RunScriptAsync(["-OutputDir", outputDir]);

        result.ExitCode.Should().Be(0, "{0}", result.Describe());
        var invocations = sandbox.ReadInvocations();
        invocations.Should().HaveCount(2, "exactly one build and one publish are expected");
        invocations[0].Should().Equal(ExpectedBuildInvocation());
        invocations[1].Should().Equal(ExpectedPublishInvocation("win-x64", outputDir));
        invocations.SelectMany(arguments => arguments).Should().NotContain("--no-build");
    }

    [WindowsOnlyFact]
    public async Task Default_output_directory_is_the_repository_publish_folder()
    {
        var defaultOutputDir = Path.Combine(ProjectFile.RepositoryRoot, "publish");
        var before = SnapshotDirectory(defaultOutputDir);
        using var sandbox = new ShimSandbox { PublishExitCode = 91 };

        var result = await sandbox.RunScriptAsync([]);

        result.ExitCode.Should().Be(91, "{0}", result.Describe());
        var invocations = sandbox.ReadInvocations();
        invocations.Should().HaveCount(2);
        invocations[1].Should().Equal(ExpectedPublishInvocation("win-x64", defaultOutputDir));
        SnapshotDirectory(defaultOutputDir).Should().Equal(before, "the test must not touch <repo-root>\\publish");
    }

    [WindowsOnlyFact]
    public async Task Relative_output_directory_resolves_against_the_current_directory()
    {
        using var sandbox = new ShimSandbox { ExecutableToCreate = WindowsExecutableName };

        var result = await sandbox.RunScriptAsync(["-OutputDir", @"out\my publish dir"]);

        result.ExitCode.Should().Be(0, "{0}", result.Describe());
        var expected = Path.Combine(sandbox.WorkingDirectory, "out", "my publish dir");
        sandbox.ReadInvocations()[1].Should().Equal(ExpectedPublishInvocation("win-x64", expected));
    }

    [WindowsOnlyFact]
    public async Task Absolute_output_directory_with_spaces_resolves_exactly()
    {
        using var sandbox = new ShimSandbox { ExecutableToCreate = WindowsExecutableName };
        using var output = new TemporaryDirectory("publish-script-out");
        var outputDir = Path.Combine(output.FullPath, "absolute publish dir", "with spaces");

        var result = await sandbox.RunScriptAsync(["-OutputDir", outputDir]);

        result.ExitCode.Should().Be(0, "{0}", result.Describe());
        sandbox.ReadInvocations()[1].Should().Equal(ExpectedPublishInvocation("win-x64", outputDir));
        File.Exists(Path.Combine(outputDir, WindowsExecutableName)).Should().BeTrue();
    }

    [WindowsOnlyFact]
    public async Task Output_directory_with_spaces_and_a_trailing_separator_is_passed_without_the_separator()
    {
        // Windows PowerShell 5.1 does not double a trailing backslash before the closing quote it adds around an
        // argument containing spaces, so an untrimmed value would reach dotnet as '...with space"'.
        using var sandbox = new ShimSandbox { ExecutableToCreate = WindowsExecutableName };
        using var output = new TemporaryDirectory("publish-script-out");
        var outputDir = Path.Combine(output.FullPath, "with space");

        var result = await sandbox.RunScriptAsync(["-OutputDir", outputDir + Path.DirectorySeparatorChar]);

        AssertSucceeded(result, "win-x64", Path.Combine(outputDir, WindowsExecutableName));
        sandbox.ReadInvocations()[1].Should().Equal(ExpectedPublishInvocation("win-x64", outputDir));
    }

    [WindowsOnlyFact]
    public async Task Root_output_directory_keeps_its_trailing_separator()
    {
        // The publish fails in the shim, so nothing is ever written to the drive root.
        var root = Path.GetPathRoot(Path.GetTempPath())!;
        using var sandbox = new ShimSandbox { PublishExitCode = 93 };

        var result = await sandbox.RunScriptAsync(["-OutputDir", root]);

        result.ExitCode.Should().Be(93, "{0}", result.Describe());
        sandbox.ReadInvocations()[1].Should().Equal(ExpectedPublishInvocation("win-x64", root));
    }

    [WindowsOnlyFact]
    public async Task Output_directory_with_cmd_metacharacters_reaches_dotnet_verbatim()
    {
        using var sandbox = new ShimSandbox { ExecutableToCreate = WindowsExecutableName };
        using var output = new TemporaryDirectory("publish-script-out");
        // '<', '>' and '|' cannot occur in a Windows path; '&', '^' and parentheses can and are cmd metacharacters.
        var outputDir = Path.Combine(output.FullPath, "amp & caret ^ paren (x) dir");

        var result = await sandbox.RunScriptAsync(["-OutputDir", outputDir]);

        AssertSucceeded(result, "win-x64", Path.Combine(outputDir, WindowsExecutableName));
        sandbox.ReadInvocations()[1].Should().Equal(ExpectedPublishInvocation("win-x64", outputDir));
    }

    [WindowsOnlyFact]
    public async Task Build_failure_propagates_its_exit_code_and_skips_publish()
    {
        using var sandbox = new ShimSandbox { BuildExitCode = 42, ExecutableToCreate = WindowsExecutableName };
        using var output = new TemporaryDirectory("publish-script-out");

        var result = await sandbox.RunScriptAsync(["-OutputDir", output.FullPath]);

        result.ExitCode.Should().Be(42, "{0}", result.Describe());
        result.StandardError.Should().NotBeNullOrWhiteSpace("{0}", result.Describe());
        result.StandardError.Should().ContainEquivalentOf("build", "{0}", result.Describe());
        var invocations = sandbox.ReadInvocations();
        invocations.Should().ContainSingle().Which.Should().Equal(ExpectedBuildInvocation());
        invocations.Should().NotContain(arguments => arguments.Count > 0 && arguments[0] == "publish");
    }

    [WindowsOnlyFact]
    public async Task Publish_failure_propagates_its_exit_code()
    {
        using var sandbox = new ShimSandbox { PublishExitCode = 7 };
        using var output = new TemporaryDirectory("publish-script-out");

        var result = await sandbox.RunScriptAsync(["-OutputDir", output.FullPath]);

        result.ExitCode.Should().Be(7, "{0}", result.Describe());
        result.StandardError.Should().NotBeNullOrWhiteSpace("{0}", result.Describe());
        result.StandardError.Should().ContainEquivalentOf("publish", "{0}", result.Describe());
        sandbox.ReadInvocations().Should().HaveCount(2);
    }

    [WindowsOnlyFact]
    public async Task Existing_output_directory_contents_are_preserved()
    {
        using var sandbox = new ShimSandbox { ExecutableToCreate = WindowsExecutableName };
        using var output = new TemporaryDirectory("publish-script-out");
        var keepPath = Path.Combine(output.FullPath, "keep.txt");
        byte[] keepBytes = [0x6B, 0x65, 0x65, 0x70, 0x0D, 0x0A, 0x00, 0xFF];
        File.WriteAllBytes(keepPath, keepBytes);

        var result = await sandbox.RunScriptAsync(["-OutputDir", output.FullPath]);

        result.ExitCode.Should().Be(0, "{0}", result.Describe());
        File.ReadAllBytes(keepPath).Should().Equal(keepBytes);
    }

    [WindowsOnlyFact]
    public async Task Missing_executable_after_publish_fails_naming_the_expected_path()
    {
        using var sandbox = new ShimSandbox();
        using var output = new TemporaryDirectory("publish-script-out");

        var result = await sandbox.RunScriptAsync(["-OutputDir", output.FullPath]);

        result.ExitCode.Should().Be(1, "{0}", result.Describe());
        result.StandardError.Should().Contain(Path.Combine(output.FullPath, WindowsExecutableName), "{0}", result.Describe());
    }

    [WindowsOnlyFact]
    public async Task Successful_windows_publish_reports_runtime_and_executable_path()
    {
        using var sandbox = new ShimSandbox { ExecutableToCreate = WindowsExecutableName };
        using var output = new TemporaryDirectory("publish-script-out");

        var result = await sandbox.RunScriptAsync(["-OutputDir", output.FullPath]);

        AssertSucceeded(result, "win-x64", Path.Combine(output.FullPath, WindowsExecutableName));
    }

    [WindowsOnlyFact]
    public async Task Successful_linux_publish_reports_extensionless_executable_path()
    {
        using var sandbox = new ShimSandbox { ExecutableToCreate = UnixExecutableName };
        using var output = new TemporaryDirectory("publish-script-out");

        var result = await sandbox.RunScriptAsync(["-Runtime", "linux-x64", "-OutputDir", output.FullPath]);

        AssertSucceeded(result, "linux-x64", Path.Combine(output.FullPath, UnixExecutableName));
        sandbox.ReadInvocations()[1].Should().Equal(ExpectedPublishInvocation("linux-x64", output.FullPath));
    }

    [WindowsOnlyFact]
    public async Task Linux_publish_producing_only_a_windows_executable_fails()
    {
        using var sandbox = new ShimSandbox { ExecutableToCreate = WindowsExecutableName };
        using var output = new TemporaryDirectory("publish-script-out");

        var result = await sandbox.RunScriptAsync(["-Runtime", "linux-x64", "-OutputDir", output.FullPath]);

        result.ExitCode.Should().Be(1, "{0}", result.Describe());
        result.StandardError.Should().Contain(Path.Combine(output.FullPath, UnixExecutableName), "{0}", result.Describe());
    }

    [WindowsOnlyFact]
    public async Task Successful_publish_under_powershell_core_when_available()
    {
        var pwsh = FindOnPath("pwsh.exe");
        if (pwsh is null)
        {
            // PowerShell 7+ is optional; the Windows PowerShell 5.1 runs cover the behaviour.
            return;
        }

        using var sandbox = new ShimSandbox { ExecutableToCreate = WindowsExecutableName };
        using var output = new TemporaryDirectory("publish-script-out");
        var outputDir = Path.Combine(output.FullPath, "pwsh publish");

        var result = await sandbox.RunScriptAsync(["-OutputDir", outputDir], powerShellExecutable: pwsh);

        AssertSucceeded(result, "win-x64", Path.Combine(outputDir, WindowsExecutableName));
        var invocations = sandbox.ReadInvocations();
        invocations.Should().HaveCount(2);
        invocations[0].Should().Equal(ExpectedBuildInvocation());
        invocations[1].Should().Equal(ExpectedPublishInvocation("win-x64", outputDir));
    }

    private static string[] ExpectedBuildInvocation() =>
        ["build", Path.Combine(ProjectFile.RepositoryRoot, "CreateAiStructure.slnx"), "-c", "Release"];

    private static string[] ExpectedPublishInvocation(string runtime, string outputDir) =>
    [
        "publish",
        Path.Combine(ProjectFile.RepositoryRoot, "src", "CreateAiStructure.Cli", "CreateAiStructure.Cli.csproj"),
        "-c", "Release", "-r", runtime, "--self-contained", "true", "-o", outputDir,
    ];

    private static void AssertSucceeded(ExternalProcessResult result, string runtime, string executablePath)
    {
        result.ExitCode.Should().Be(0, "{0}", result.Describe());
        result.StandardOutput.Should().Contain(runtime, "{0}", result.Describe());
        result.StandardOutput.Should().Contain(executablePath, "{0}", result.Describe());
        File.Exists(executablePath).Should().BeTrue();
    }

    /// <summary>Captures whether a directory exists and the relative path, size and timestamp of every entry.</summary>
    private static string[] SnapshotDirectory(string path) =>
        Directory.Exists(path)
            ? ["exists", .. Directory.EnumerateFileSystemEntries(path, "*", SearchOption.AllDirectories)
                .Select(entry => new FileInfo(entry))
                .Select(info => $"{Path.GetRelativePath(path, info.FullName)}|{(info.Exists ? info.Length : -1)}|{info.LastWriteTimeUtc:O}")
                .Order(StringComparer.Ordinal)]
            : ["absent"];

    private static string ReadScript() => File.ReadAllText(ScriptPath, Encoding.ASCII);

    /// <summary>Asserts a non-zero exit with a diagnostic naming the offending parameter and no <c>dotnet</c> call.</summary>
    /// <param name="expectedDiagnostic">A fragment the stderr diagnostic must contain (the offending parameter).</param>
    /// <param name="arguments">The script arguments.</param>
    private static async Task AssertRejectedBeforeDotnetRunsAsync(string expectedDiagnostic, string[] arguments)
    {
        using var sandbox = new ShimSandbox();

        var result = await sandbox.RunScriptAsync(arguments);

        result.ExitCode.Should().NotBe(0, "{0}", result.Describe());
        result.StandardError.Should().NotBeNullOrWhiteSpace("{0}", result.Describe());
        result.StandardError.Should().Contain(expectedDiagnostic, "{0}", result.Describe());
        sandbox.ReadInvocations().Should().BeEmpty("dotnet must never be invoked for invalid parameters");
    }

    private static async Task AssertParsesWithoutErrorsAsync(string powerShellExecutable)
    {
        // The script path is handed over through the environment rather than interpolated into the command text.
        const string ParseCommand =
            "$tokens = $null; $errors = $null; " +
            "[void][System.Management.Automation.Language.Parser]::ParseFile($env:PUBLISH_SCRIPT_PARSE_PATH, [ref]$tokens, [ref]$errors); " +
            "foreach ($e in $errors) { [Console]::Error.WriteLine($e.ToString()) }; " +
            "[Console]::Out.WriteLine('ERRORS=' + $errors.Count)";

        using var workingDirectory = new TemporaryDirectory("publish-script-parse");
        var result = await ExternalProcess.RunAsync(
            powerShellExecutable,
            ["-NoProfile", "-NonInteractive", "-Command", ParseCommand],
            workingDirectory.FullPath,
            RunTimeout,
            new Dictionary<string, string?> { ["PUBLISH_SCRIPT_PARSE_PATH"] = ScriptPath });

        result.ExitCode.Should().Be(0, "{0}", result.Describe());
        result.StandardOutput.Trim().Should().Be("ERRORS=0", "{0}", result.Describe());
        result.StandardError.Should().BeEmpty();
    }

    private static string? FindOnPath(string fileName) =>
        (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(directory => Path.Combine(directory, fileName))
            .FirstOrDefault(File.Exists);

    /// <summary>
    /// An isolated temp tree for one run of <c>scripts/publish.ps1</c> under Windows PowerShell 5.1: a <c>shims</c>
    /// directory holding an offline <c>dotnet.cmd</c> stand-in, an empty <c>work</c> directory (outside the repository)
    /// used as the current directory, and the invocation log written by the shim.
    /// </summary>
    /// <remarks>
    /// The shim never evaluates its arguments: for each invocation it appends an <see cref="InvocationMarker"/> line
    /// followed by every argument (unquoted) on its own line to the file named by <see cref="LogVariable"/>, so
    /// arguments containing spaces stay unambiguous. It then exits with the code in <see cref="BuildExitVariable"/>
    /// for <c>dotnet build</c> or <see cref="PublishExitVariable"/> for <c>dotnet publish</c>. When
    /// <see cref="CreateExecutableVariable"/> names a file, a successful <c>dotnet publish</c> creates the directory
    /// passed after <c>-o</c> (if needed) and an empty file of that name inside it (standing in for the published
    /// executable). Every scenario variable is always set (or, for <see cref="CreateExecutableVariable"/>, removed)
    /// explicitly so nothing leaks in from the developer's environment.
    /// </remarks>
    private sealed class ShimSandbox : IDisposable
    {
        /// <summary>The line the shim writes before the arguments of each invocation.</summary>
        public const string InvocationMarker = "@@invocation";

        /// <summary>The variable naming the file the shim appends each invocation's arguments to.</summary>
        public const string LogVariable = "PUBLISH_SCRIPT_SHIM_LOG";

        /// <summary>The variable holding the exit code of <c>dotnet build</c>.</summary>
        public const string BuildExitVariable = "PUBLISH_SCRIPT_SHIM_BUILD_EXIT";

        /// <summary>The variable holding the exit code of <c>dotnet publish</c>.</summary>
        public const string PublishExitVariable = "PUBLISH_SCRIPT_SHIM_PUBLISH_EXIT";

        /// <summary>
        /// The variable naming the file (inside the <c>-o</c> directory) a successful <c>dotnet publish</c> creates;
        /// undefined creates nothing.
        /// </summary>
        public const string CreateExecutableVariable = "PUBLISH_SCRIPT_SHIM_CREATE_EXE";

        /// <remarks>
        /// Each argument is captured once into <c>SHIM_ARG</c> inside a quoted <c>set</c> and only ever read back
        /// through delayed expansion (<c>!SHIM_ARG!</c>), which happens after cmd has parsed the line, so
        /// <c>&amp; | &lt; &gt; ^ ( )</c> in an argument (such as a temp path) are never re-parsed as cmd syntax.
        /// Known limitation: with delayed expansion enabled, a literal <c>!</c> in an argument is consumed when the
        /// argument is captured, so arguments containing <c>!</c> are logged without it.
        /// </remarks>
        private const string DotnetShim = $"""
            @echo off
            setlocal EnableDelayedExpansion
            >>"!{LogVariable}!" echo({InvocationMarker}
            set "SHIM_COMMAND=%~1"
            set "SHIM_PREVIOUS="
            set "SHIM_OUTPUT="
            :next
            if "%~1"=="" goto dispatch
            set "SHIM_ARG=%~1"
            >>"!{LogVariable}!" echo(!SHIM_ARG!
            if "!SHIM_PREVIOUS!"=="-o" set "SHIM_OUTPUT=!SHIM_ARG!"
            set "SHIM_PREVIOUS=!SHIM_ARG!"
            shift
            goto next
            :dispatch
            if /I "!SHIM_COMMAND!"=="build" exit /b !{BuildExitVariable}!
            if /I "!SHIM_COMMAND!"=="publish" goto publish
            exit /b 0
            :publish
            if not "!{PublishExitVariable}!"=="0" exit /b !{PublishExitVariable}!
            if not defined {CreateExecutableVariable} exit /b 0
            if not exist "!SHIM_OUTPUT!\" mkdir "!SHIM_OUTPUT!"
            type nul > "!SHIM_OUTPUT!\!{CreateExecutableVariable}!"
            exit /b 0
            """;

        private readonly TemporaryDirectory _root = new("publish-script");

        public ShimSandbox()
        {
            ShimDirectory = _root.CreateSubdirectory("shims");
            WorkingDirectory = _root.CreateSubdirectory("work");
            LogPath = Path.Combine(_root.FullPath, "dotnet-invocations.log");

            File.WriteAllText(
                Path.Combine(ShimDirectory, "dotnet.cmd"),
                DotnetShim.ReplaceLineEndings("\r\n") + "\r\n",
                Encoding.ASCII);
        }

        /// <summary>Gets the Windows PowerShell 5.1 executable.</summary>
        public static string WindowsPowerShellExecutable =>
            Path.Combine(WindowsPowerShellDirectory, "powershell.exe");

        /// <summary>Gets the directory holding the <c>dotnet.cmd</c> shim.</summary>
        public string ShimDirectory { get; }

        /// <summary>Gets the empty directory (outside the repository) used as the current directory of the run.</summary>
        public string WorkingDirectory { get; }

        /// <summary>Gets the path of the shim's invocation log; it only exists once the shim has run.</summary>
        public string LogPath { get; }

        /// <summary>Gets or sets the exit code returned by <c>dotnet build</c>. Defaults to 0.</summary>
        public int BuildExitCode { get; set; }

        /// <summary>Gets or sets the exit code returned by <c>dotnet publish</c>. Defaults to 0.</summary>
        public int PublishExitCode { get; set; }

        /// <summary>
        /// Gets or sets the file name a successful <c>dotnet publish</c> creates inside its <c>-o</c> directory, or
        /// <see langword="null"/> to create nothing.
        /// </summary>
        public string? ExecutableToCreate { get; set; }

        private static string SystemDirectory => Environment.GetFolderPath(Environment.SpecialFolder.System);

        private static string WindowsPowerShellDirectory => Path.Combine(SystemDirectory, "WindowsPowerShell", "v1.0");

        /// <summary>Runs <c>powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/publish.ps1</c>.</summary>
        /// <param name="arguments">The script arguments, passed verbatim.</param>
        /// <param name="includeDotnetShim">
        /// <see langword="false"/> to leave the shim directory off <c>PATH</c>, so no <c>dotnet</c> resolves at all.
        /// </param>
        /// <param name="powerShellExecutable">
        /// The PowerShell host to run the script with; defaults to Windows PowerShell 5.1. Its directory is put on
        /// <c>PATH</c>.
        /// </param>
        /// <returns>The exit code and the captured output.</returns>
        public Task<ExternalProcessResult> RunScriptAsync(
            IEnumerable<string> arguments,
            bool includeDotnetShim = true,
            string? powerShellExecutable = null)
        {
            var host = powerShellExecutable ?? WindowsPowerShellExecutable;
            var hostDirectory = Path.GetDirectoryName(host)!;
            string[] pathEntries = includeDotnetShim
                ? [ShimDirectory, SystemDirectory, hostDirectory]
                : [SystemDirectory, hostDirectory];

            var environment = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
            {
                ["PATH"] = string.Join(';', pathEntries),
                ["PATHEXT"] = ".COM;.EXE;.BAT;.CMD",
                [LogVariable] = LogPath,
                [BuildExitVariable] = BuildExitCode.ToString(System.Globalization.CultureInfo.InvariantCulture),
                [PublishExitVariable] = PublishExitCode.ToString(System.Globalization.CultureInfo.InvariantCulture),
                [CreateExecutableVariable] = ExecutableToCreate,
            };

            return ExternalProcess.RunAsync(
                host,
                ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", ScriptPath, .. arguments],
                WorkingDirectory,
                RunTimeout,
                environment);
        }

        /// <summary>Reads the arguments logged by the shim, one list per <c>dotnet</c> invocation, in call order.</summary>
        /// <returns>The logged invocations, or an empty list when <c>dotnet</c> was never invoked.</returns>
        public IReadOnlyList<IReadOnlyList<string>> ReadInvocations()
        {
            if (!File.Exists(LogPath))
            {
                return [];
            }

            var invocations = new List<List<string>>();
            foreach (var line in File.ReadAllLines(LogPath))
            {
                if (line == InvocationMarker)
                {
                    invocations.Add([]);
                }
                else
                {
                    invocations[^1].Add(line);
                }
            }

            return invocations;
        }

        public void Dispose() => _root.Dispose();
    }
}
