using System.Diagnostics;
using CreateAiStructure.Application.Runtime;
using CreateAiStructure.Domain.Workflow;
using CreateAiStructure.Infrastructure.Process;
using CreateAiStructure.Infrastructure.Provisioning;
using FluentAssertions;
using NSubstitute;

namespace CreateAiStructure.Infrastructure.Tests.Provisioning;

/// <summary>
/// AC-8: proves every argument list the <see cref="RepositoryFinalizer"/> emits (including every
/// <see cref="WorkflowLabelCatalog"/> entry and the initial commit message) passes <see cref="ProcessRunner"/>'s
/// batch-file argument guard when <c>gh</c>, <c>git</c> and <c>depviz</c> resolve to <c>.cmd</c> shims.
/// </summary>
public class RepositoryFinalizerBatchShimTests
{
    private const string DiffKey = "git diff --cached --quiet";

    private static readonly string ShimDirectory = Path.Combine(Path.GetTempPath(), "car-finalizer-batch-shim-tests", "bin");
    private static readonly string RepositoryDirectory = Path.Combine(Path.GetTempPath(), "car-finalizer-batch-shim-tests", "my-repo");

    private readonly IExecutableResolver _resolver = Substitute.For<IExecutableResolver>();
    private readonly IProcessStarter _starter = Substitute.For<IProcessStarter>();
    private readonly IFileSystem _fileSystem = Substitute.For<IFileSystem>();
    private readonly List<ProcessStartInfo> _started = [];
    private int _diffExitCode;

    public RepositoryFinalizerBatchShimTests()
    {
        _resolver.Resolve(Arg.Any<string>()).Returns(call => Path.Combine(ShimDirectory, $"{call.Arg<string>()}.cmd"));
        _starter.Start(Arg.Any<ProcessStartInfo>()).Returns(call =>
        {
            var startInfo = call.Arg<ProcessStartInfo>();
            _started.Add(startInfo);
            return HandleFor(startInfo);
        });
        _fileSystem.DirectoryExists(RepositoryDirectory).Returns(true);
    }

    private IProcessHandle HandleFor(ProcessStartInfo startInfo)
    {
        var key = $"{Path.GetFileNameWithoutExtension(startInfo.FileName)} {string.Join(' ', startInfo.ArgumentList)}";
        var exitCode = key == DiffKey ? _diffExitCode : 0;

        var handle = Substitute.For<IProcessHandle>();
        handle.ReadStandardOutputToEndAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(string.Empty));
        handle.ReadStandardErrorToEndAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(string.Empty));
        handle.WaitForExitAsync(Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
        handle.HasExited.Returns(true);
        handle.ExitCode.Returns(exitCode);
        return handle;
    }

    private RepositoryFinalizer CreateSut() => new(new ProcessRunner(_resolver, _starter), _fileSystem);

    private void AssertEveryProcessUsedACmdShim(int expectedCount)
    {
        _started.Should().HaveCount(expectedCount);
        _started.Should().OnlyContain(psi => psi.FileName.EndsWith(".cmd", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Finalizing_with_staged_changes_commits_and_pushes_against_cmd_shims()
    {
        _diffExitCode = 1;

        var result = await CreateSut().FinalizeIdempotentlyAsync(RepositoryDirectory, WorkflowLabelCatalog.All);

        result.IsSuccess.Should().BeTrue(result.IsFailure ? result.Error.Message : string.Empty);
        result.Value.CommittedChanges.Should().BeTrue();
        // depviz init, one gh label create per label, git add, git diff, git commit, git push
        AssertEveryProcessUsedACmdShim(WorkflowLabelCatalog.All.Count + 5);
    }

    [Fact]
    public async Task Finalizing_with_nothing_staged_is_a_no_op_against_cmd_shims()
    {
        _diffExitCode = 0;

        var result = await CreateSut().FinalizeIdempotentlyAsync(RepositoryDirectory, WorkflowLabelCatalog.All);

        result.IsSuccess.Should().BeTrue(result.IsFailure ? result.Error.Message : string.Empty);
        result.Value.CommittedChanges.Should().BeFalse();
        // depviz init, one gh label create per label, git add, git diff
        AssertEveryProcessUsedACmdShim(WorkflowLabelCatalog.All.Count + 3);
    }
}
