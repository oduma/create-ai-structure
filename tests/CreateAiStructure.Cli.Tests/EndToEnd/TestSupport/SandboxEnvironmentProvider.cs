using CreateAiStructure.Application.Runtime;

namespace CreateAiStructure.Cli.Tests.EndToEnd.TestSupport;

/// <summary>
/// An <see cref="IEnvironmentProvider"/> confined to an <see cref="EndToEndSandbox"/>, so the end-to-end test never
/// reads or mutates the process-wide <c>PATH</c>, current directory or local application data folder (parallel-safe).
/// The reported current directory defaults to <see cref="EndToEndSandbox.WorkingDirectory"/> and can be overridden,
/// e.g. to invoke the CLI from inside an existing repository directory.
/// </summary>
internal sealed class SandboxEnvironmentProvider : IEnvironmentProvider
{
    private readonly EndToEndSandbox _sandbox;
    private readonly string _currentDirectory;

    public SandboxEnvironmentProvider(EndToEndSandbox sandbox, string? currentDirectory = null)
    {
        _sandbox = sandbox;
        _currentDirectory = currentDirectory ?? sandbox.WorkingDirectory;
    }

    public string? GetEnvironmentVariable(string name) => name.ToUpperInvariant() switch
    {
        "PATH" => _sandbox.ToolDirectory,
        "PATHEXT" => ".COM;.EXE;.BAT;.CMD",
        "LOCALAPPDATA" => _sandbox.LocalApplicationDataDirectory,
        _ => null,
    };

    public string GetLocalApplicationDataPath() => _sandbox.LocalApplicationDataDirectory;

    public string GetCurrentDirectory() => _currentDirectory;
}
