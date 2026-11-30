using CreateAiStructure.Application.Runtime;

namespace CreateAiStructure.Cli.Tests.EndToEnd.TestSupport;

/// <summary>
/// A scripted <see cref="IProcessRunner"/> that never starts a real process. It records every invocation (request and
/// response) in order and answers each command from, in priority order:
/// <list type="number">
/// <item>the per-test overrides registered with <see cref="On(string, IReadOnlyList{string}, ProcessExecutionResult, Action{ProcessExecutionRequest}?)"/>
/// (the most recently registered matching override wins; its optional side effect runs first, e.g. seeding a clone on disk);</item>
/// <item>the built-in greenfield defaults:
/// <list type="bullet">
/// <item><c>gh api user --jq .login</c> prints <see cref="RemoteOwner"/>;</item>
/// <item><c>gh api repos/&lt;owner&gt;/&lt;repo&gt; --jq .full_name</c> exits 1 with <c>HTTP 404</c> on stderr;</item>
/// <item><c>git diff --cached --quiet</c> exits 1, i.e. changes are staged so the commit and push follow;</item>
/// <item><c>gh repo create … --clone -- &lt;repo&gt;</c> creates <c>&lt;cwd&gt;/&lt;repo&gt;</c> and succeeds;</item>
/// <item><c>git remote get-url origin</c> prints <c>https://github.com/test-owner/&lt;repo&gt;.git</c>;</item>
/// <item><c>git branch -M main</c>, <c>gh label create</c>, <c>git add</c>/<c>commit</c>/<c>push</c>, <c>depviz init</c>
/// and <c>t3 app</c> succeed (<c>t3 app</c> succeeds outright, i.e. the warm path);</item>
/// </list></item>
/// <item>anything else fails with exit code 127 so that an unexpected command surfaces as a test failure.</item>
/// </list>
/// </summary>
internal sealed class ScriptedProcessRunner : IProcessRunner
{
    /// <summary>The owner used in the simulated <c>origin</c> remote URL.</summary>
    public const string RemoteOwner = "test-owner";

    private readonly List<ProcessInvocation> _invocations = [];
    private readonly List<ScriptedResponse> _overrides = [];
    private readonly Lock _gate = new();

    /// <summary>Gets a snapshot of the recorded requests, in invocation order.</summary>
    public IReadOnlyList<ProcessExecutionRequest> Calls => [.. Invocations.Select(invocation => invocation.Request)];

    /// <summary>Gets a snapshot of the full invocation log (request and scripted response), in invocation order.</summary>
    public IReadOnlyList<ProcessInvocation> Invocations
    {
        get
        {
            lock (_gate)
            {
                return [.. _invocations];
            }
        }
    }

    /// <summary>
    /// Scripts the response to every command whose file name is <paramref name="fileName"/> and whose arguments start
    /// with <paramref name="argumentPrefix"/>; <paramref name="sideEffect"/> (if any) runs before the response is returned.
    /// </summary>
    public ScriptedProcessRunner On(
        string fileName,
        IReadOnlyList<string> argumentPrefix,
        ProcessExecutionResult result,
        Action<ProcessExecutionRequest>? sideEffect = null)
    {
        lock (_gate)
        {
            _overrides.Add(new ScriptedResponse(fileName, argumentPrefix, result, sideEffect));
        }

        return this;
    }

    /// <summary>Counts the recorded calls to <paramref name="fileName"/> whose arguments start with <paramref name="argumentPrefix"/>.</summary>
    public int CountCalls(string fileName, params string[] argumentPrefix) =>
        Calls.Count(call => call.FileName == fileName && HasPrefix(call.Arguments, argumentPrefix));

    public Task<ProcessExecutionResult> RunAsync(ProcessExecutionRequest request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var scripted = FindOverride(request);
        scripted?.SideEffect?.Invoke(request);
        var result = scripted?.Result ?? RespondByDefault(request);

        lock (_gate)
        {
            _invocations.Add(new ProcessInvocation(request, result));
        }

        return Task.FromResult(result);
    }

    /// <summary>Creates a successful result with the given standard output.</summary>
    public static ProcessExecutionResult Success(string standardOutput = "") => new(0, standardOutput, string.Empty);

    /// <summary>Creates a result with the given exit code and output streams.</summary>
    public static ProcessExecutionResult Exit(int exitCode, string standardOutput = "", string standardError = "") =>
        new(exitCode, standardOutput, standardError);

    private ScriptedResponse? FindOverride(ProcessExecutionRequest request)
    {
        lock (_gate)
        {
            return _overrides.LastOrDefault(candidate =>
                candidate.FileName == request.FileName && HasPrefix(request.Arguments, candidate.ArgumentPrefix));
        }
    }

    private static ProcessExecutionResult RespondByDefault(ProcessExecutionRequest request)
    {
        var args = request.Arguments;
        var command = $"{request.FileName} {string.Join(' ', args)}";

        switch (request.FileName)
        {
            case "gh" when StartsWith(args, "api", "user", "--jq", ".login"):
                return Success($"{RemoteOwner}\n");

            case "gh" when args.Count == 4 && args[0] == "api" && args[1].StartsWith("repos/", StringComparison.Ordinal)
                && args[2] == "--jq" && args[3] == ".full_name":
                return Exit(1, standardError: "gh: Not Found (HTTP 404)\n");

            case "git" when StartsWith(args, "diff", "--cached", "--quiet"):
                return Exit(1);

            case "gh" when StartsWith(args, "repo", "create") && args.Contains("--clone"):
                Directory.CreateDirectory(Path.Combine(request.WorkingDirectory!, args[^1]));
                return Success();

            case "gh" when StartsWith(args, "label", "create"):
            case "git" when StartsWith(args, "branch", "-M", "main"):
            case "git" when StartsWith(args, "add"):
            case "git" when StartsWith(args, "commit"):
            case "git" when StartsWith(args, "push"):
            case "depviz" when StartsWith(args, "init"):
                return Success();

            case "git" when StartsWith(args, "remote", "get-url", "origin"):
                var repository = Path.GetFileName(request.WorkingDirectory!);
                return Success($"https://github.com/{RemoteOwner}/{repository}.git\n");

            case "t3" when StartsWith(args, "app"):
                return Success("Opened the repository in T3 Code.\n");

            default:
                return Exit(127, standardError: $"Unscripted command: {command}");
        }
    }

    private static bool HasPrefix(IReadOnlyList<string> args, IReadOnlyList<string> prefix) =>
        args.Count >= prefix.Count && args.Take(prefix.Count).SequenceEqual(prefix, StringComparer.Ordinal);

    private static bool StartsWith(IReadOnlyList<string> args, params string[] prefix) => HasPrefix(args, prefix);

    private sealed record ScriptedResponse(
        string FileName,
        IReadOnlyList<string> ArgumentPrefix,
        ProcessExecutionResult Result,
        Action<ProcessExecutionRequest>? SideEffect);
}

/// <summary>One recorded process invocation and the scripted response it received.</summary>
internal sealed record ProcessInvocation(ProcessExecutionRequest Request, ProcessExecutionResult Result);
