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
    /// The shim never evaluates its arguments: it appends them as one line to the file named by
    /// <see cref="LogVariable"/>, then exits with the code in <see cref="BuildExitVariable"/> for <c>dotnet build</c> or
    /// <see cref="PublishExitVariable"/> for <c>dotnet publish</c>. When <see cref="CreateExecutableVariable"/> names a
    /// path, a successful <c>dotnet publish</c> creates an empty file there (standing in for the published executable).
    /// Every scenario variable is always set (or, for <see cref="CreateExecutableVariable"/>, removed) explicitly so
    /// nothing leaks in from the developer's environment.
    /// </remarks>
    private sealed class ShimSandbox : IDisposable
    {
        /// <summary>The variable naming the file the shim appends each invocation's arguments to.</summary>
        public const string LogVariable = "PUBLISH_SCRIPT_SHIM_LOG";

        /// <summary>The variable holding the exit code of <c>dotnet build</c>.</summary>
        public const string BuildExitVariable = "PUBLISH_SCRIPT_SHIM_BUILD_EXIT";

        /// <summary>The variable holding the exit code of <c>dotnet publish</c>.</summary>
        public const string PublishExitVariable = "PUBLISH_SCRIPT_SHIM_PUBLISH_EXIT";

        /// <summary>The variable naming the file a successful <c>dotnet publish</c> creates; undefined creates nothing.</summary>
        public const string CreateExecutableVariable = "PUBLISH_SCRIPT_SHIM_CREATE_EXE";

        private const string DotnetShim = $"""
            @echo off
            >>"%{LogVariable}%" echo(%*
            if /I "%~1"=="build" exit /b %{BuildExitVariable}%
            if /I "%~1"=="publish" goto publish
            exit /b 0
            :publish
            if not "%{PublishExitVariable}%"=="0" exit /b %{PublishExitVariable}%
            if defined {CreateExecutableVariable} type nul > "%{CreateExecutableVariable}%"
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
        /// Gets or sets the file a successful <c>dotnet publish</c> creates, or <see langword="null"/> to create nothing.
        /// </summary>
        public string? ExecutableToCreate { get; set; }

        private static string SystemDirectory => Environment.GetFolderPath(Environment.SpecialFolder.System);

        private static string WindowsPowerShellDirectory => Path.Combine(SystemDirectory, "WindowsPowerShell", "v1.0");

        /// <summary>Runs <c>powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/publish.ps1</c>.</summary>
        /// <param name="arguments">The script arguments, passed verbatim.</param>
        /// <param name="includeDotnetShim">
        /// <see langword="false"/> to leave the shim directory off <c>PATH</c>, so no <c>dotnet</c> resolves at all.
        /// </param>
        /// <returns>The exit code and the captured output.</returns>
        public Task<ExternalProcessResult> RunScriptAsync(IEnumerable<string> arguments, bool includeDotnetShim = true)
        {
            string[] pathEntries = includeDotnetShim
                ? [ShimDirectory, SystemDirectory, WindowsPowerShellDirectory]
                : [SystemDirectory, WindowsPowerShellDirectory];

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
                WindowsPowerShellExecutable,
                ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", ScriptPath, .. arguments],
                WorkingDirectory,
                RunTimeout,
                environment);
        }

        /// <summary>Reads the argument lines logged by the shim, one per <c>dotnet</c> invocation.</summary>
        /// <returns>The logged lines, or an empty list when <c>dotnet</c> was never invoked.</returns>
        public IReadOnlyList<string> ReadInvocations() =>
            File.Exists(LogPath)
                ? File.ReadAllLines(LogPath).Where(line => line.Length > 0).ToArray()
                : [];

        public void Dispose() => _root.Dispose();
    }
}
