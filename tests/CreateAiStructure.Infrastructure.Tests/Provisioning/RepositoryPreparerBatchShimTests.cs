using System.Diagnostics;
using CreateAiStructure.Application.Provisioning;
using CreateAiStructure.Application.Runtime;
using CreateAiStructure.Domain.Scaffolding;
using CreateAiStructure.Infrastructure.Process;
using CreateAiStructure.Infrastructure.Provisioning;
using FluentAssertions;
using NSubstitute;

namespace CreateAiStructure.Infrastructure.Tests.Provisioning;

/// <summary>
/// AC-8: proves every argument list the <see cref="RepositoryPreparer"/> (and its main-branch synchronizer) emits
/// passes <see cref="ProcessRunner"/>'s batch-file argument guard when <c>gh</c> and <c>git</c> resolve to
/// <c>.cmd</c> shims (common for npm/scoop installs on Windows).
/// </summary>
public class RepositoryPreparerBatchShimTests
{
    private const string Name = "my-repo";
    private const string RemoteUrl = "https://github.com/octo/my-repo.git\n";
    private const string ExpectedSlug = "octo/my-repo";

    private static readonly string ShimDirectory = Path.Combine(Path.GetTempPath(), "car-preparer-batch-shim-tests", "bin");
    private static readonly string Parent = Path.Combine(Path.GetTempPath(), "car-preparer-batch-shim-tests", "work");
    private static readonly string Child = Path.Combine(Parent, Name);

    private readonly IExecutableResolver _resolver = Substitute.For<IExecutableResolver>();
    private readonly IProcessStarter _starter = Substitute.For<IProcessStarter>();
    private readonly IFileSystem _fileSystem = Substitute.For<IFileSystem>();
    private readonly List<ProcessStartInfo> _started = [];
    private readonly Dictionary<string, (int ExitCode, string StandardOutput, string StandardError)> _responses = new()
    {
        ["git rev-parse --is-inside-work-tree"] = (0, "true\n", string.Empty),
        ["git rev-parse --show-prefix"] = (0, string.Empty, string.Empty),
        ["git remote get-url origin"] = (0, RemoteUrl, string.Empty),
        ["git status --porcelain"] = (0, string.Empty, string.Empty),
        ["gh api user --jq .login"] = (0, "octo\n", string.Empty),
        ["gh api repos/octo/my-repo --jq .full_name"] = (0, "octo/my-repo\n", string.Empty),
    };

    public RepositoryPreparerBatchShimTests()
    {
        _resolver.Resolve(Arg.Any<string>()).Returns(call => Path.Combine(ShimDirectory, $"{call.Arg<string>()}.cmd"));
        _starter.Start(Arg.Any<ProcessStartInfo>()).Returns(call =>
        {
            var startInfo = call.Arg<ProcessStartInfo>();
            _started.Add(startInfo);
            return HandleFor(startInfo);
        });
        _fileSystem.DirectoryExists(Parent).Returns(true);
    }

    private IProcessHandle HandleFor(ProcessStartInfo startInfo)
    {
        var key = $"{Path.GetFileNameWithoutExtension(startInfo.FileName)} {string.Join(' ', startInfo.ArgumentList)}";
        var (exitCode, standardOutput, standardError) = _responses.GetValueOrDefault(key, (0, string.Empty, string.Empty));

        var handle = Substitute.For<IProcessHandle>();
        handle.ReadStandardOutputToEndAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(standardOutput));
        handle.ReadStandardErrorToEndAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(standardError));
        handle.WaitForExitAsync(Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
        handle.HasExited.Returns(true);
        handle.ExitCode.Returns(exitCode);
        return handle;
    }

    private RepositoryPreparer CreateSut() => new(new ProcessRunner(_resolver, _starter), _fileSystem);

    private void AssertEveryProcessUsedACmdShim(int expectedCount)
    {
        _started.Should().HaveCount(expectedCount);
        _started.Should().OnlyContain(psi => psi.FileName.EndsWith(".cmd", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Updating_an_existing_local_clone_succeeds_against_cmd_shims()
    {
        _fileSystem.DirectoryExists(Child).Returns(true);
        _fileSystem.HasEntries(Child).Returns(true);

        var result = await CreateSut().PrepareRepositoryAsync(RepositoryName.Create(Name).Value, Parent);

        result.IsSuccess.Should().BeTrue(result.IsFailure ? result.Error.Message : string.Empty);
        result.Value.Mode.Should().Be(RepositoryProvisioningMode.UpdatedExistingLocal);
        result.Value.RepositorySlug.Should().Be(ExpectedSlug);
        // rev-parse, rev-parse --show-prefix, get-url, status, fetch, show-ref origin/main, show-ref main, checkout, pull
        AssertEveryProcessUsedACmdShim(9);
    }

    [Fact]
    public async Task Cloning_an_existing_remote_succeeds_against_cmd_shims()
    {
        _fileSystem.DirectoryExists(Child).Returns(false, true);

        var result = await CreateSut().PrepareRepositoryAsync(RepositoryName.Create(Name).Value, Parent);

        result.IsSuccess.Should().BeTrue(result.IsFailure ? result.Error.Message : string.Empty);
        result.Value.Mode.Should().Be(RepositoryProvisioningMode.ClonedExistingRemote);
        result.Value.RepositorySlug.Should().Be(ExpectedSlug);
        // api user, repos lookup, repo clone, get-url, fetch, show-ref origin/main, show-ref main, checkout, pull
        AssertEveryProcessUsedACmdShim(9);
    }

    [Fact]
    public async Task Creating_a_missing_remote_succeeds_against_cmd_shims()
    {
        _fileSystem.DirectoryExists(Child).Returns(false, true);
        _responses["gh api repos/octo/my-repo --jq .full_name"] = (1, string.Empty, "gh: Not Found (HTTP 404)\n");

        var result = await CreateSut().PrepareRepositoryAsync(RepositoryName.Create(Name).Value, Parent);

        result.IsSuccess.Should().BeTrue(result.IsFailure ? result.Error.Message : string.Empty);
        result.Value.Mode.Should().Be(RepositoryProvisioningMode.Created);
        result.Value.RepositorySlug.Should().Be(ExpectedSlug);
        // api user, repos lookup (404), repo create, branch -M main, get-url
        AssertEveryProcessUsedACmdShim(5);
    }
}
