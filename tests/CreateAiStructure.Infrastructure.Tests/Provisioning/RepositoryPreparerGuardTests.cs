using CreateAiStructure.Application.Provisioning;
using CreateAiStructure.Application.Runtime;
using CreateAiStructure.Domain.Scaffolding;
using CreateAiStructure.Infrastructure.Provisioning;
using FluentAssertions;
using NSubstitute;

namespace CreateAiStructure.Infrastructure.Tests.Provisioning;

public class RepositoryPreparerGuardTests
{
    private const string Name = "my-repo";

    private static readonly string WorkingDirectory =
        Path.Combine(Path.GetTempPath(), "car-repository-preparer-guard-tests", "work");

    private readonly IProcessRunner _runner = Substitute.For<IProcessRunner>();
    private readonly IFileSystem _fileSystem = Substitute.For<IFileSystem>();

    private RepositoryPreparer CreateSut() => new(_runner, _fileSystem);

    private static RepositoryName RepoName() => RepositoryName.Create(Name).Value;

    private void ShouldNotHaveTouchedAnything()
    {
        _fileSystem.ReceivedCalls().Should().BeEmpty();
        _runner.ReceivedCalls().Should().BeEmpty();
    }

    // ----- constructor guards --------------------------------------------------------------

    [Fact]
    public void Ctor_throws_when_process_runner_is_null()
    {
        var act = () => new RepositoryPreparer(null!, _fileSystem);

        act.Should().Throw<ArgumentNullException>().WithParameterName("processRunner");
    }

    [Fact]
    public void Ctor_throws_when_file_system_is_null()
    {
        var act = () => new RepositoryPreparer(_runner, null!);

        act.Should().Throw<ArgumentNullException>().WithParameterName("fileSystem");
    }

    [Fact]
    public void Implements_the_application_port()
    {
        CreateSut().Should().BeAssignableTo<IRepositoryPreparer>();
    }

    // ----- argument guards -----------------------------------------------------------------

    [Fact]
    public async Task PrepareRepositoryAsync_throws_when_repository_name_is_null_without_touching_anything()
    {
        var act = () => CreateSut().PrepareRepositoryAsync(null!, WorkingDirectory);

        await act.Should().ThrowAsync<ArgumentNullException>().WithParameterName("repositoryName");
        ShouldNotHaveTouchedAnything();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task PrepareRepositoryAsync_throws_when_working_directory_is_null_empty_or_whitespace_without_touching_anything(
        string? workingDirectory)
    {
        var act = () => CreateSut().PrepareRepositoryAsync(RepoName(), workingDirectory!);

        await act.Should().ThrowAsync<ArgumentException>().WithParameterName("workingDirectory");
        ShouldNotHaveTouchedAnything();
    }

    [Fact]
    public async Task PrepareRepositoryAsync_throws_when_token_is_already_cancelled_without_touching_anything()
    {
        _fileSystem.DirectoryExists(Arg.Any<string>()).Returns(true);
        _fileSystem.HasEntries(Arg.Any<string>()).Returns(true);
        _fileSystem.ClearReceivedCalls();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var act = () => CreateSut().PrepareRepositoryAsync(RepoName(), WorkingDirectory, cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        ShouldNotHaveTouchedAnything();
    }
}
