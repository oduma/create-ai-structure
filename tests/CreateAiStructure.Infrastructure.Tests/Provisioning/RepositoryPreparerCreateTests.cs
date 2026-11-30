using CreateAiStructure.Application.Provisioning;
using CreateAiStructure.Application.Runtime;
using CreateAiStructure.Domain.Common;
using CreateAiStructure.Domain.Scaffolding;
using CreateAiStructure.Infrastructure.Provisioning;
using FluentAssertions;
using NSubstitute;

namespace CreateAiStructure.Infrastructure.Tests.Provisioning;

/// <summary>
/// AC-4 and the create part of AC-7: no non-empty local repository exists and the GitHub lookup reports
/// <c>HTTP 404</c>, so a new public repository is created and cloned (<see cref="RepositoryProvisioningMode.Created"/>).
/// </summary>
public class RepositoryPreparerCreateTests
{
    private const string Name = "my-repo";
    private const string RemoteUrl = "https://github.com/octo/my-repo.git\n";
    private const string ExpectedSlug = "octo/my-repo";
    private const string NotFoundStderr = "gh: Not Found (HTTP 404)\n";

    private static readonly string Root = Path.Combine(Path.GetTempPath(), "car-repository-preparer-create-tests");
    private static readonly string Parent = Path.Combine(Root, "work");
    private static readonly string Child = Path.Combine(Parent, Name);

    private static readonly Command GhUser = new("gh", ["api", "user", "--jq", ".login"], Parent);
    private static readonly Command Lookup = new("gh", ["api", "repos/octo/my-repo", "--jq", ".full_name"], Parent);
    private static readonly Command Create = new("gh", ["repo", "create", "--public", "--clone", "--", "my-repo"], Parent);
    private static readonly Command BranchRename = new("git", ["branch", "-M", "main"], Child);
    private static readonly Command RemoteGetUrl = new("git", ["remote", "get-url", "origin"], Child);

    private static readonly Command[] Probes = [GhUser, Lookup, Create];

    private readonly IProcessRunner _runner = Substitute.For<IProcessRunner>();
    private readonly IFileSystem _fileSystem = Substitute.For<IFileSystem>();
    private readonly List<(ProcessExecutionRequest Request, CancellationToken Token)> _calls = [];
    private readonly Dictionary<string, ProcessExecutionResult> _results = [];
    private string? _throwOn;
    private bool _childExists;
    private bool _createCreatesDirectory = true;

    public RepositoryPreparerCreateTests()
    {
        Given(GhUser, Exit(0, "octo\n"));
        Given(Lookup, Exit(1, string.Empty, NotFoundStderr));
        Given(RemoteGetUrl, Exit(0, RemoteUrl));

        _fileSystem.DirectoryExists(Parent).Returns(true);
        _fileSystem.DirectoryExists(Child).Returns(_ => _childExists);
        _fileSystem.HasEntries(Child).Returns(false);

        _runner.RunAsync(Arg.Any<ProcessExecutionRequest>(), Arg.Any<CancellationToken>())
            .Returns(ci =>
            {
                var request = ci.Arg<ProcessExecutionRequest>();
                _calls.Add((request, ci.Arg<CancellationToken>()));
                var key = Key(request.FileName, request.Arguments);
                if (key == _throwOn)
                {
                    return Task.FromException<ProcessExecutionResult>(new OperationCanceledException());
                }

                var result = _results.TryGetValue(key, out var configured) ? configured : Exit(0);
                if (key == Key(Create.FileName, Create.Arguments) && result.Succeeded && _createCreatesDirectory)
                {
                    _childExists = true;
                }

                return Task.FromResult(result);
            });
    }

    // ----- helpers -------------------------------------------------------------------------

    private sealed record Command(string FileName, string[] Arguments, string WorkingDirectory)
    {
        public override string ToString() => $"[{WorkingDirectory}] {FileName} {string.Join(' ', Arguments)}";
    }

    private static ProcessExecutionResult Exit(int code, string stdout = "", string stderr = "") => new(code, stdout, stderr);

    private static string Key(string fileName, IEnumerable<string> arguments) => $"{fileName} {string.Join(' ', arguments)}";

    private static RepositoryName RepoName() => RepositoryName.Create(Name).Value;

    private void Given(Command command, ProcessExecutionResult result) =>
        _results[Key(command.FileName, command.Arguments)] = result;

    private void ThrowOn(Command command) => _throwOn = Key(command.FileName, command.Arguments);

    /// <summary>Selects the Case B trigger: the child is missing, or it exists but is empty.</summary>
    private void GivenChild(bool existsButEmpty) => _childExists = existsButEmpty;

    private Task<Result<RepositoryPreparationResult>> ActAsync(CancellationToken cancellationToken = default) =>
        new RepositoryPreparer(_runner, _fileSystem).PrepareRepositoryAsync(RepoName(), Parent, cancellationToken);

    private void ShouldHaveRunExactly(params Command[] expected) =>
        _calls.Select(c => new Command(c.Request.FileName, c.Request.Arguments.ToArray(), c.Request.WorkingDirectory!).ToString())
            .Should().Equal(expected.Select(e => e.ToString()));

    private void ShouldNotHaveRunClone() =>
        _calls.Should().NotContain(c => c.Request.Arguments.Take(2).SequenceEqual(new[] { "repo", "clone" }));

    private static void ShouldBeFailure(Result<RepositoryPreparationResult> result, string expectedCode)
    {
        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(expectedCode);
    }

    private static void ShouldBeCreated(Result<RepositoryPreparationResult> result)
    {
        result.IsSuccess.Should().BeTrue();
        result.Value.Should().Be(new RepositoryPreparationResult(Child, ExpectedSlug, RepositoryProvisioningMode.Created));
    }

    // ----- AC-4: triggers and happy path ---------------------------------------------------

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PrepareRepositoryAsync_creates_repository_when_lookup_reports_404_and_child_is_missing_or_empty(
        bool childExistsButEmpty)
    {
        GivenChild(childExistsButEmpty);
        using var cts = new CancellationTokenSource();

        var result = await ActAsync(cts.Token);

        ShouldBeCreated(result);
        ShouldHaveRunExactly(GhUser, Lookup, Create, BranchRename, RemoteGetUrl);
        ShouldNotHaveRunClone();
        _calls.Should().OnlyContain(c => c.Token == cts.Token);
    }

    [Theory]
    [InlineData("HTTP 404: Not Found (https://api.github.com/repos/octo/my-repo)\n")]
    [InlineData("http 404: Not Found\n")]
    [InlineData("gh: Not Found (Http 404)\n")]
    [InlineData("warning: something\nHTTP 404\n")]
    public async Task PrepareRepositoryAsync_detects_404_in_stderr_case_insensitively(string stderr)
    {
        Given(Lookup, Exit(1, string.Empty, stderr));

        var result = await ActAsync();

        ShouldBeCreated(result);
        ShouldHaveRunExactly(GhUser, Lookup, Create, BranchRename, RemoteGetUrl);
    }

    [Fact]
    public async Task PrepareRepositoryAsync_passes_double_dash_before_the_name_to_create()
    {
        await ActAsync();

        _calls.Should().HaveCountGreaterThan(2);
        var create = _calls[2].Request;
        create.FileName.Should().Be("gh");
        create.Arguments.Should().Equal("repo", "create", "--public", "--clone", "--", "my-repo");
        create.WorkingDirectory.Should().Be(Parent);
    }

    // ----- AC-4: failures ------------------------------------------------------------------

    [Fact]
    public async Task PrepareRepositoryAsync_fails_with_RepositoryCreateFailed_when_create_exits_non_zero()
    {
        var failure = Exit(1, string.Empty, "GraphQL: Name already exists on this account (createRepository)\n");
        Given(Create, failure);

        var result = await ActAsync();

        ShouldBeFailure(result, ProvisioningErrorCodes.RepositoryCreateFailed);
        result.Error.Code.Should().Be("Provisioning.RepositoryCreateFailed");
        result.Error.Message.Should().Be(SubprocessDiagnostics.Describe("gh repo create", failure));
        ShouldHaveRunExactly(Probes);
    }

    [Fact]
    public async Task PrepareRepositoryAsync_fails_with_CloneDirectoryNotFound_when_create_leaves_no_directory()
    {
        _createCreatesDirectory = false;

        var result = await ActAsync();

        ShouldBeFailure(result, ProvisioningErrorCodes.CloneDirectoryNotFound);
        result.Error.Code.Should().Be("Provisioning.CloneDirectoryNotFound");
        result.Error.Message.Should().Contain(Child);
        ShouldHaveRunExactly(Probes);
    }

    [Fact]
    public async Task PrepareRepositoryAsync_fails_with_DefaultBranchSetupFailed_when_branch_rename_exits_non_zero()
    {
        var failure = Exit(128, string.Empty, "fatal: not a valid branch name\n");
        Given(BranchRename, failure);

        var result = await ActAsync();

        ShouldBeFailure(result, ProvisioningErrorCodes.DefaultBranchSetupFailed);
        result.Error.Code.Should().Be("Provisioning.DefaultBranchSetupFailed");
        result.Error.Message.Should().Be(SubprocessDiagnostics.Describe("git branch -M main", failure));
        ShouldHaveRunExactly(GhUser, Lookup, Create, BranchRename);
    }

    [Fact]
    public async Task PrepareRepositoryAsync_fails_with_RemoteOriginLookupFailed_when_created_origin_lookup_exits_non_zero()
    {
        var failure = Exit(2, string.Empty, "error: No such remote 'origin'\n");
        Given(RemoteGetUrl, failure);

        var result = await ActAsync();

        ShouldBeFailure(result, ProvisioningErrorCodes.RemoteOriginLookupFailed);
        result.Error.Message.Should().Be(SubprocessDiagnostics.Describe("git remote get-url origin", failure));
        ShouldHaveRunExactly(GhUser, Lookup, Create, BranchRename, RemoteGetUrl);
    }

    [Fact]
    public async Task PrepareRepositoryAsync_fails_with_RemoteOriginInvalid_and_redacts_credentials_of_created_origin()
    {
        Given(RemoteGetUrl, Exit(0, "https://user:secret@host/x\n"));

        var result = await ActAsync();

        ShouldBeFailure(result, ProvisioningErrorCodes.RemoteOriginInvalid);
        result.Error.Code.Should().Be("Provisioning.RemoteOriginInvalid");
        result.Error.Message.Should().NotContain("secret").And.NotContain("user:");
        result.Error.Message.Should().Contain("https://***@host/x");
        ShouldHaveRunExactly(GhUser, Lookup, Create, BranchRename, RemoteGetUrl);
    }

    [Fact]
    public async Task PrepareRepositoryAsync_fails_with_RemoteOriginInvalid_and_shows_empty_placeholder_for_blank_created_origin()
    {
        Given(RemoteGetUrl, Exit(0, string.Empty));

        var result = await ActAsync();

        ShouldBeFailure(result, ProvisioningErrorCodes.RemoteOriginInvalid);
        result.Error.Message.Should().Contain("<empty>");
        ShouldHaveRunExactly(GhUser, Lookup, Create, BranchRename, RemoteGetUrl);
    }

    // ----- AC-7 (create): cancellation -----------------------------------------------------

    public static TheoryData<string> CancellableSteps => new() { "gh-api-user", "lookup", "create" };

    [Theory]
    [MemberData(nameof(CancellableSteps))]
    public async Task PrepareRepositoryAsync_propagates_OperationCanceledException_without_running_later_steps(string step)
    {
        Command[] expected;
        switch (step)
        {
            case "gh-api-user":
                ThrowOn(GhUser);
                expected = [GhUser];
                break;
            case "lookup":
                ThrowOn(Lookup);
                expected = [GhUser, Lookup];
                break;
            case "create":
                ThrowOn(Create);
                expected = Probes;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(step), step, "Unknown step.");
        }

        var act = () => ActAsync();

        await act.Should().ThrowAsync<OperationCanceledException>();
        ShouldHaveRunExactly(expected);
    }
}
