# Builds the solution in Release and publishes the CLI as a self-contained executable.
# Usage: scripts/publish.ps1 [-Runtime <rid>] [-OutputDir <path>]
# Compatible with Windows PowerShell 5.1 and PowerShell 7+.
[CmdletBinding()]
param(
    [string]$Runtime = "win-x64",
    [string]$OutputDir
)

$ErrorActionPreference = "Stop"

$repoRoot = [System.IO.Path]::GetFullPath((Split-Path -Parent $PSScriptRoot))

# Validate parameters before any dotnet invocation.
# A runtime identifier is allow-listed: it starts with a letter or digit and holds only letters, digits, '.', '_'
# and '-', so no quote, leading dash, path separator or whitespace can reach dotnet. \z also rejects a trailing newline.
if ($Runtime -notmatch '^[A-Za-z0-9][A-Za-z0-9._-]*\z') {
    [Console]::Error.WriteLine("Invalid -Runtime value '$Runtime': a runtime identifier must start with a letter or digit and contain only letters, digits, '.', '_' and '-'.")
    exit 1
}

if ($PSBoundParameters.ContainsKey("OutputDir")) {
    if ([string]::IsNullOrWhiteSpace($OutputDir)) {
        [Console]::Error.WriteLine("Invalid -OutputDir value: when specified, the output directory must not be empty or whitespace.")
        exit 1
    }

    if ($OutputDir.Contains('"')) {
        [Console]::Error.WriteLine("Invalid -OutputDir value '$OutputDir': the output directory must not contain a double quote.")
        exit 1
    }
}

# Resolve the output directory. Existing contents are never deleted.
if (-not $PSBoundParameters.ContainsKey("OutputDir")) {
    $resolvedOutputDir = [System.IO.Path]::GetFullPath((Join-Path $repoRoot "publish"))
}
elseif ([System.IO.Path]::IsPathRooted($OutputDir)) {
    $resolvedOutputDir = [System.IO.Path]::GetFullPath($OutputDir)
}
else {
    $resolvedOutputDir = [System.IO.Path]::GetFullPath((Join-Path (Get-Location).Path $OutputDir))
}

# Drop trailing separators (except on a root): Windows PowerShell 5.1 does not double a trailing backslash before the
# closing quote it adds around an argument containing spaces, so dotnet would otherwise receive a stray quote.
if ($resolvedOutputDir -ne [System.IO.Path]::GetPathRoot($resolvedOutputDir)) {
    $resolvedOutputDir = $resolvedOutputDir.TrimEnd([char[]]@('\', '/'))
}

$solutionPath = Join-Path $repoRoot "CreateAiStructure.slnx"
$cliProjectPath = Join-Path (Join-Path (Join-Path $repoRoot "src") "CreateAiStructure.Cli") "CreateAiStructure.Cli.csproj"

# Pre-flight checks.
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    [Console]::Error.WriteLine("The 'dotnet' CLI was not found on PATH. Install the .NET SDK and try again.")
    exit 1
}

if (-not (Test-Path -LiteralPath $solutionPath -PathType Leaf)) {
    [Console]::Error.WriteLine("Solution file not found: $solutionPath")
    exit 1
}

if (-not (Test-Path -LiteralPath $cliProjectPath -PathType Leaf)) {
    [Console]::Error.WriteLine("CLI project file not found: $cliProjectPath")
    exit 1
}

# Release build of the whole solution.
& dotnet build $solutionPath -c Release
if ($LASTEXITCODE -ne 0) {
    $exitCode = $LASTEXITCODE
    [Console]::Error.WriteLine("Release build failed (dotnet build exit code $exitCode).")
    exit $exitCode
}

# Self-contained publish of the CLI for the requested runtime.
& dotnet publish $cliProjectPath -c Release -r $Runtime --self-contained true -o $resolvedOutputDir
if ($LASTEXITCODE -ne 0) {
    $exitCode = $LASTEXITCODE
    [Console]::Error.WriteLine("Publish failed for runtime $Runtime (dotnet publish exit code $exitCode).")
    exit $exitCode
}

# Verify the expected executable was produced.
if ($Runtime -like "win-*") {
    $executableName = "create-ai-structure.exe"
}
else {
    $executableName = "create-ai-structure"
}

$executablePath = Join-Path $resolvedOutputDir $executableName
if (-not (Test-Path -LiteralPath $executablePath -PathType Leaf)) {
    [Console]::Error.WriteLine("Publish completed but the expected executable was not found: $executablePath")
    exit 1
}

Write-Output "Release build and publish succeeded for runtime ${Runtime}: $executablePath"
exit 0
