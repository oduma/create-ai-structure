using CreateAiStructure.Application.Provisioning;
using CreateAiStructure.Application.Runtime;
using CreateAiStructure.Domain.Common;
using CreateAiStructure.Domain.Scaffolding;
using CreateAiStructure.Infrastructure.Provisioning;
using FluentAssertions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace CreateAiStructure.Infrastructure.Tests.Provisioning;

public class RepositoryPreparerLocalTests
{
    private const string Name = "my-repo";
    private const string RemoteUrl = "https://github.com/octo/my-repo.git\n";
    private const string ExpectedSlug = "octo/my-repo";

    private static readonly string Root = Path.Combine(Path.GetTempPath(), "car-repository-preparer-local-tests");
    private static readonly string Parent = Path.Combine(Root, "work");
    private static readonly string Child = Path.Combine(Parent, Name);

    private static readonly string[] RevParseWorkTree = ["rev-parse", "--is-inside-work-tree"];
    private static readonly string[] ShowPrefix = ["rev-parse", "--show-prefix"];
    private static readonly string[] RemoteGetUrl = ["remote", "get-url", "origin"];
    private static readonly string[] Status = ["status", "--porcelain"];
    private static readonly string[] Fetch = ["fetch", "origin"];
    private static readonly string[] ShowRemoteMain = ["show-ref", "--verify", "--quiet", "refs/remotes/origin/main"];
    private static readonly string[] ShowLocalMain = ["show-ref", "--verify", "--quiet", "refs/heads/main"];
    private static readonly string[] CheckoutMain = ["checkout", "main"];
    private static readonly string[] CheckoutTrack = ["checkout", "-b", "main", "--track", "origin/main"];
    private static readonly string[] Pull = ["pull", "--ff-only", "origin", "main"];
    private static readonly string[] RevParseHead = ["rev-parse", "--verify", "--quiet", "HEAD"];
    private static readonly string[] BranchRename = ["branch", "-M", "main"];

    private readonly IProcessRunner _runner = Substitute.For<IProcessRunner>();
    private readonly IFileSystem _fileSystem = Substitute.For<IFileSystem>();
    private readonly List<(ProcessExecutionRequest Request, CancellationToken Token)> _calls = [];
    private readonly Dictionary<string, ProcessExecutionResult> _results = [];
    private string? _throwOn;

    public RepositoryPreparerLocalTests()
    {
        Given(RevParseWorkTree, Exit(0, "true\n"));
        Given(ShowPrefix, Exit(0, "\n"));
        Given(RemoteGetUrl, Exit(0, RemoteUrl));
        Given(Status, Exit(0));

        _runner.RunAsync(Arg.Any<ProcessExecutionRequest>(), Arg.Any<CancellationToken>())
            .Returns(ci =>
            {
                var request = ci.Arg<ProcessExecutionRequest>();
                _calls.Add((request, ci.Arg<CancellationToken>()));
                var key = Key(request.Arguments);
                if (key == _throwOn)
                {
                    return Task.FromException<ProcessExecutionResult>(new OperationCanceledException());
                }

                return Task.FromResult(_results.TryGetValue(key, out var result) ? result : Exit(0));
            });
    }

    // ----- helpers -------------------------------------------------------------------------

    private static ProcessExecutionResult Exit(int code, string stdout = "", string stderr = "") => new(code, stdout, stderr);

    private static string Key(IEnumerable<string> arguments) => string.Join(' ', arguments);

    private static RepositoryName RepoName(string name = Name) => RepositoryName.Create(name).Value;

    private RepositoryPreparer CreateSut() => new(_runner, _fileSystem);

    private void Given(string[] arguments, ProcessExecutionResult result) => _results[Key(arguments)] = result;

    /// <summary>Case B: the working directory is the parent and a non-empty child named after the repository exists.</summary>
    private void GivenNonEmptyChild()
    {
        _fileSystem.DirectoryExists(Parent).Returns(true);
        _fileSystem.DirectoryExists(Child).Returns(true);
        _fileSystem.HasEntries(Child).Returns(true);
    }

    /// <summary>Case A: the working directory itself is named after the repository and has entries.</summary>
    private void GivenNonEmptyMatchingWorkingDirectory(string workingDirectory)
    {
        _fileSystem.DirectoryExists(workingDirectory).Returns(true);
        _fileSystem.HasEntries(workingDirectory).Returns(true);
    }

    private Task<Result<RepositoryPreparationResult>> ActAsync(
        string workingDirectory,
        CancellationToken cancellationToken = default) =>
        CreateSut().PrepareRepositoryAsync(RepoName(), workingDirectory, cancellationToken);

    private Task<Result<RepositoryPreparationResult>> ActOnChildAsync(CancellationToken cancellationToken = default)
    {
        GivenNonEmptyChild();
        return ActAsync(Parent, cancellationToken);
    }

    private void ShouldHaveRunExactly(string directory, params string[][] expected)
    {
        _calls.Select(c => c.Request.Arguments.ToArray()).Should().BeEquivalentTo(expected, o => o.WithStrictOrdering());
        _calls.Should().OnlyContain(c => c.Request.FileName == "git");
        _calls.Should().OnlyContain(c => c.Request.WorkingDirectory == directory);
    }

    private void ShouldNotHaveRunAnything()
    {
        _calls.Should().BeEmpty();
        _runner.ReceivedCalls().Should().BeEmpty();
    }

    private static void ShouldBeFailure(Result<RepositoryPreparationResult> result, string expectedCode)
    {
        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(expectedCode);
    }

    private static void ShouldBeUpdatedExistingLocal(Result<RepositoryPreparationResult> result, string expectedDirectory)
    {
        result.IsSuccess.Should().BeTrue();
        result.Value.Should().Be(new RepositoryPreparationResult(
            expectedDirectory,
            ExpectedSlug,
            RepositoryProvisioningMode.UpdatedExistingLocal));
    }

    // ----- AC-1: file-system pre-flight ----------------------------------------------------

    [Fact]
    public async Task PrepareRepositoryAsync_fails_with_WorkingDirectoryNotFound_when_working_directory_is_missing()
    {
        _fileSystem.DirectoryExists(Parent).Returns(false);

        var result = await ActAsync(Parent);

        ShouldBeFailure(result, ProvisioningErrorCodes.WorkingDirectoryNotFound);
        result.Error.Code.Should().Be("Provisioning.WorkingDirectoryNotFound");
        result.Error.Message.Should().Contain(Parent);
        _fileSystem.DidNotReceiveWithAnyArgs().HasEntries(default!);
        ShouldNotHaveRunAnything();
    }

    [Fact]
    public async Task PrepareRepositoryAsync_fails_with_TargetDirectoryAlreadyExists_when_child_path_is_a_file()
    {
        _fileSystem.DirectoryExists(Parent).Returns(true);
        _fileSystem.FileExists(Child).Returns(true);

        var result = await ActAsync(Parent);

        ShouldBeFailure(result, ProvisioningErrorCodes.TargetDirectoryAlreadyExists);
        result.Error.Code.Should().Be("Provisioning.TargetDirectoryAlreadyExists");
        result.Error.Message.Should().Contain(Child);
        _fileSystem.DidNotReceiveWithAnyArgs().HasEntries(default!);
        ShouldNotHaveRunAnything();
    }

    public static TheoryData<string, Exception> HasEntriesFailures => new()
    {
        { "A", new IOException("disk unavailable") },
        { "A", new UnauthorizedAccessException("access denied") },
        { "B", new IOException("disk unavailable") },
        { "B", new UnauthorizedAccessException("access denied") },
    };

    [Theory]
    [MemberData(nameof(HasEntriesFailures))]
    public async Task PrepareRepositoryAsync_fails_with_FileSystemAccessFailed_when_HasEntries_throws(
        string detectionCase,
        Exception exception)
    {
        string workingDirectory;
        if (detectionCase == "A")
        {
            workingDirectory = Child;
            _fileSystem.DirectoryExists(Child).Returns(true);
        }
        else
        {
            workingDirectory = Parent;
            _fileSystem.DirectoryExists(Parent).Returns(true);
            _fileSystem.DirectoryExists(Child).Returns(true);
        }

        _fileSystem.HasEntries(Child).Throws(exception);

        var result = await ActAsync(workingDirectory);

        ShouldBeFailure(result, ProvisioningErrorCodes.FileSystemAccessFailed);
        result.Error.Code.Should().Be("Provisioning.FileSystemAccessFailed");
        result.Error.Message.Should().Contain(Child).And.Contain(exception.Message);
        ShouldNotHaveRunAnything();
    }

    [Fact]
    public async Task PrepareRepositoryAsync_does_not_swallow_unexpected_HasEntries_exceptions()
    {
        _fileSystem.DirectoryExists(Child).Returns(true);
        _fileSystem.HasEntries(Child).Throws(new InvalidOperationException("boom"));

        var act = () => ActAsync(Child);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("boom");
        ShouldNotHaveRunAnything();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PrepareRepositoryAsync_fails_with_EmptyMatchingWorkingDirectory_when_matching_working_directory_is_empty(
        bool trailingSeparator)
    {
        var workingDirectory = trailingSeparator ? Child + Path.DirectorySeparatorChar : Child;
        _fileSystem.DirectoryExists(workingDirectory).Returns(true);
        _fileSystem.HasEntries(workingDirectory).Returns(false);

        var result = await ActAsync(workingDirectory);

        ShouldBeFailure(result, ProvisioningErrorCodes.EmptyMatchingWorkingDirectory);
        result.Error.Code.Should().Be("Provisioning.EmptyMatchingWorkingDirectory");
        result.Error.Message.Should().ContainEquivalentOf("parent");
        ShouldNotHaveRunAnything();
    }

    // ----- AC-2: detection -----------------------------------------------------------------

    [Fact]
    public async Task PrepareRepositoryAsync_selects_non_empty_child_directory()
    {
        var result = await ActOnChildAsync();

        ShouldBeUpdatedExistingLocal(result, Child);
        _calls.Should().OnlyContain(c => c.Request.WorkingDirectory == Child);
    }

    [Theory]
    [InlineData("my-repo", false)]
    [InlineData("my-repo", true)]
    [InlineData("MY-REPO", false)]
    [InlineData("My-Repo", true)]
    public async Task PrepareRepositoryAsync_selects_matching_working_directory_case_insensitively_with_or_without_trailing_separator(
        string leaf,
        bool trailingSeparator)
    {
        var workingDirectory = Path.Combine(Parent, leaf);
        if (trailingSeparator)
        {
            workingDirectory += Path.DirectorySeparatorChar;
        }

        GivenNonEmptyMatchingWorkingDirectory(workingDirectory);

        var result = await ActAsync(workingDirectory);

        ShouldBeUpdatedExistingLocal(result, workingDirectory);
        _calls.Should().NotBeEmpty();
        _calls.Should().OnlyContain(c => c.Request.WorkingDirectory == workingDirectory);
    }

    [Fact]
    public async Task PrepareRepositoryAsync_prefers_matching_working_directory_over_same_named_child()
    {
        var nestedChild = Path.Combine(Child, Name);
        GivenNonEmptyMatchingWorkingDirectory(Child);
        _fileSystem.DirectoryExists(nestedChild).Returns(true);
        _fileSystem.HasEntries(nestedChild).Returns(true);

        var result = await ActAsync(Child);

        ShouldBeUpdatedExistingLocal(result, Child);
        _fileSystem.DidNotReceive().DirectoryExists(nestedChild);
        _fileSystem.DidNotReceive().HasEntries(nestedChild);
        _calls.Should().OnlyContain(c => c.Request.WorkingDirectory == Child);
    }

    // ----- AC-2: happy paths ---------------------------------------------------------------

    [Fact]
    public async Task PrepareRepositoryAsync_updates_existing_local_repository_when_local_main_is_present()
    {
        using var cts = new CancellationTokenSource();

        var result = await ActOnChildAsync(cts.Token);

        ShouldBeUpdatedExistingLocal(result, Child);
        ShouldHaveRunExactly(
            Child,
            RevParseWorkTree, ShowPrefix, RemoteGetUrl, Status, Fetch, ShowRemoteMain, ShowLocalMain, CheckoutMain, Pull);
        _calls.Should().OnlyContain(c => c.Token == cts.Token);
    }

    [Fact]
    public async Task PrepareRepositoryAsync_updates_existing_local_repository_when_local_main_is_absent()
    {
        Given(ShowLocalMain, Exit(1));

        var result = await ActOnChildAsync();

        ShouldBeUpdatedExistingLocal(result, Child);
        ShouldHaveRunExactly(
            Child,
            RevParseWorkTree, ShowPrefix, RemoteGetUrl, Status, Fetch, ShowRemoteMain, ShowLocalMain, CheckoutTrack, Pull);
    }

    [Fact]
    public async Task PrepareRepositoryAsync_updates_unborn_local_repository_by_renaming_branch_to_main()
    {
        Given(ShowRemoteMain, Exit(1));
        Given(RevParseHead, Exit(1));

        var result = await ActOnChildAsync();

        ShouldBeUpdatedExistingLocal(result, Child);
        ShouldHaveRunExactly(
            Child,
            RevParseWorkTree, ShowPrefix, RemoteGetUrl, Status, Fetch, ShowRemoteMain, RevParseHead, BranchRename);
    }

    [Fact]
    public async Task PrepareRepositoryAsync_accepts_padded_upper_case_true_from_rev_parse()
    {
        Given(RevParseWorkTree, Exit(0, "  TRUE \n"));

        var result = await ActOnChildAsync();

        ShouldBeUpdatedExistingLocal(result, Child);
    }

    // ----- AC-2: rev-parse failures --------------------------------------------------------

    [Fact]
    public async Task PrepareRepositoryAsync_fails_with_NotAGitRepository_when_rev_parse_exits_non_zero()
    {
        Given(RevParseWorkTree, Exit(128, string.Empty, "fatal: not a git repository\n"));

        var result = await ActOnChildAsync();

        ShouldBeFailure(result, ProvisioningErrorCodes.NotAGitRepository);
        result.Error.Code.Should().Be("Provisioning.NotAGitRepository");
        result.Error.Message.Should().Contain("exit code 128").And.Contain("fatal: not a git repository");
        ShouldHaveRunExactly(Child, RevParseWorkTree);
    }

    [Theory]
    [InlineData("false\n")]
    [InlineData("")]
    [InlineData("   \n")]
    public async Task PrepareRepositoryAsync_fails_with_NotAGitRepository_when_rev_parse_does_not_report_true(string stdout)
    {
        Given(RevParseWorkTree, Exit(0, stdout));

        var result = await ActOnChildAsync();

        ShouldBeFailure(result, ProvisioningErrorCodes.NotAGitRepository);
        result.Error.Message.Should().Contain(Child);
        ShouldHaveRunExactly(Child, RevParseWorkTree);
    }

    // ----- AC-2: enclosing-repository guard (rev-parse --show-prefix) ----------------------

    [Fact]
    public async Task PrepareRepositoryAsync_fails_with_NotAGitRepository_when_show_prefix_exits_non_zero()
    {
        var failure = Exit(128, string.Empty, "fatal: unable to read index\n");
        Given(ShowPrefix, failure);

        var result = await ActOnChildAsync();

        ShouldBeFailure(result, ProvisioningErrorCodes.NotAGitRepository);
        result.Error.Message.Should().Be(SubprocessDiagnostics.Describe("git rev-parse --show-prefix", failure));
        ShouldHaveRunExactly(Child, RevParseWorkTree, ShowPrefix);
    }

    [Theory]
    [InlineData("src/")]
    [InlineData("foo/\n")]
    public async Task PrepareRepositoryAsync_fails_with_NotAGitRepository_when_directory_is_a_subdirectory_of_an_enclosing_repository(
        string prefix)
    {
        Given(ShowPrefix, Exit(0, prefix));

        var result = await ActOnChildAsync();

        ShouldBeFailure(result, ProvisioningErrorCodes.NotAGitRepository);
        result.Error.Message.Should()
            .Contain($"'{Child}' is inside an enclosing Git repository but is not its root");
        ShouldHaveRunExactly(Child, RevParseWorkTree, ShowPrefix);
    }

    [Theory]
    [InlineData("")]
    [InlineData("\n")]
    [InlineData("  \r\n")]
    public async Task PrepareRepositoryAsync_proceeds_when_show_prefix_is_empty_or_whitespace(string prefix)
    {
        Given(ShowPrefix, Exit(0, prefix));

        var result = await ActOnChildAsync();

        ShouldBeUpdatedExistingLocal(result, Child);
        ShouldHaveRunExactly(
            Child,
            RevParseWorkTree, ShowPrefix, RemoteGetUrl, Status, Fetch, ShowRemoteMain, ShowLocalMain, CheckoutMain, Pull);
    }

    // ----- AC-2: origin failures -----------------------------------------------------------

    [Fact]
    public async Task PrepareRepositoryAsync_fails_with_RemoteOriginLookupFailed_when_remote_get_url_exits_non_zero()
    {
        Given(RemoteGetUrl, Exit(2, string.Empty, "error: No such remote 'origin'\n"));

        var result = await ActOnChildAsync();

        ShouldBeFailure(result, ProvisioningErrorCodes.RemoteOriginLookupFailed);
        result.Error.Code.Should().Be("Provisioning.RemoteOriginLookupFailed");
        result.Error.Message.Should()
            .Be("git remote get-url origin failed with exit code 2: error: No such remote 'origin'");
        ShouldHaveRunExactly(Child, RevParseWorkTree, ShowPrefix, RemoteGetUrl);
    }

    [Fact]
    public async Task PrepareRepositoryAsync_fails_with_RemoteOriginInvalid_and_redacts_credentials()
    {
        Given(RemoteGetUrl, Exit(0, "https://user:secret@host/x\n"));

        var result = await ActOnChildAsync();

        ShouldBeFailure(result, ProvisioningErrorCodes.RemoteOriginInvalid);
        result.Error.Code.Should().Be("Provisioning.RemoteOriginInvalid");
        result.Error.Message.Should().NotContain("secret").And.NotContain("user:");
        result.Error.Message.Should().Contain("https://***@host/x");
        ShouldHaveRunExactly(Child, RevParseWorkTree, ShowPrefix, RemoteGetUrl);
    }

    [Fact]
    public async Task PrepareRepositoryAsync_fails_with_RemoteOriginInvalid_and_strips_control_characters()
    {
        Given(RemoteGetUrl, Exit(0, "\u001b[31mnot-a-remote\u0007\r\n"));

        var result = await ActOnChildAsync();

        ShouldBeFailure(result, ProvisioningErrorCodes.RemoteOriginInvalid);
        result.Error.Message.Should().Contain("'[31mnot-a-remote'");
        result.Error.Message.Should().NotContain("\u001b").And.NotContain("\u0007").And.NotContain("\r").And.NotContain("\n");
        ShouldHaveRunExactly(Child, RevParseWorkTree, ShowPrefix, RemoteGetUrl);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  \n")]
    public async Task PrepareRepositoryAsync_fails_with_RemoteOriginInvalid_and_shows_empty_placeholder_for_blank_origin(
        string stdout)
    {
        Given(RemoteGetUrl, Exit(0, stdout));

        var result = await ActOnChildAsync();

        ShouldBeFailure(result, ProvisioningErrorCodes.RemoteOriginInvalid);
        result.Error.Message.Should().Contain("<empty>");
        ShouldHaveRunExactly(Child, RevParseWorkTree, ShowPrefix, RemoteGetUrl);
    }

    // ----- AC-2: status failures -----------------------------------------------------------

    [Fact]
    public async Task PrepareRepositoryAsync_fails_with_GitStatusFailed_when_status_exits_non_zero()
    {
        Given(Status, Exit(128, string.Empty, "fatal: index file corrupt\n"));

        var result = await ActOnChildAsync();

        ShouldBeFailure(result, ProvisioningErrorCodes.GitStatusFailed);
        result.Error.Code.Should().Be("Provisioning.GitStatusFailed");
        result.Error.Message.Should().Be("git status --porcelain failed with exit code 128: fatal: index file corrupt");
        ShouldHaveRunExactly(Child, RevParseWorkTree, ShowPrefix, RemoteGetUrl, Status);
    }

    [Theory]
    [InlineData(" M a\n")]
    [InlineData("A  b\n")]
    [InlineData("?? c\n")]
    public async Task PrepareRepositoryAsync_fails_with_WorkingTreeDirty_when_status_reports_changes(string stdout)
    {
        Given(Status, Exit(0, stdout));

        var result = await ActOnChildAsync();

        ShouldBeFailure(result, ProvisioningErrorCodes.WorkingTreeDirty);
        result.Error.Code.Should().Be("Provisioning.WorkingTreeDirty");
        result.Error.Message.Should().Contain(Child)
            .And.ContainEquivalentOf("commit")
            .And.ContainEquivalentOf("stash")
            .And.ContainEquivalentOf("discard");
        ShouldHaveRunExactly(Child, RevParseWorkTree, ShowPrefix, RemoteGetUrl, Status);
    }

    // ----- AC-2: sync failures propagate unchanged -----------------------------------------

    [Fact]
    public async Task PrepareRepositoryAsync_propagates_GitPullFailed_when_local_main_has_diverged()
    {
        Given(Pull, Exit(1, string.Empty, "fatal: Not possible to fast-forward, aborting.\n"));

        var result = await ActOnChildAsync();

        ShouldBeFailure(result, ProvisioningErrorCodes.GitPullFailed);
        result.Error.Message.Should()
            .Be("git pull --ff-only origin main failed with exit code 1: fatal: Not possible to fast-forward, aborting.");
        ShouldHaveRunExactly(
            Child,
            RevParseWorkTree, ShowPrefix, RemoteGetUrl, Status, Fetch, ShowRemoteMain, ShowLocalMain, CheckoutMain, Pull);
    }

    [Fact]
    public async Task PrepareRepositoryAsync_propagates_OriginMainNotFound_when_origin_main_is_missing_but_head_exists()
    {
        Given(ShowRemoteMain, Exit(1));

        var result = await ActOnChildAsync();

        ShouldBeFailure(result, ProvisioningErrorCodes.OriginMainNotFound);
        result.Error.Message.Should()
            .Be($"The remote 'origin' has no 'main' branch to sync for repository '{Child}'.");
        ShouldHaveRunExactly(Child, RevParseWorkTree, ShowPrefix, RemoteGetUrl, Status, Fetch, ShowRemoteMain, RevParseHead);
    }

    [Fact]
    public async Task PrepareRepositoryAsync_propagates_DefaultBranchSetupFailed_when_unborn_branch_rename_fails()
    {
        Given(ShowRemoteMain, Exit(1));
        Given(RevParseHead, Exit(1));
        Given(BranchRename, Exit(2));

        var result = await ActOnChildAsync();

        ShouldBeFailure(result, ProvisioningErrorCodes.DefaultBranchSetupFailed);
        result.Error.Message.Should()
            .Be("git branch -M main failed with exit code 2: No diagnostic output was captured.");
        ShouldHaveRunExactly(
            Child,
            RevParseWorkTree, ShowPrefix, RemoteGetUrl, Status, Fetch, ShowRemoteMain, RevParseHead, BranchRename);
    }

    // ----- AC-7 (local): cancellation ------------------------------------------------------

    public static TheoryData<string> CancellableSteps => new() { "rev-parse", "show-prefix", "status", "fetch" };

    [Theory]
    [MemberData(nameof(CancellableSteps))]
    public async Task PrepareRepositoryAsync_propagates_OperationCanceledException_without_running_later_steps(string step)
    {
        string[][] expected;
        switch (step)
        {
            case "rev-parse":
                _throwOn = Key(RevParseWorkTree);
                expected = [RevParseWorkTree];
                break;
            case "show-prefix":
                _throwOn = Key(ShowPrefix);
                expected = [RevParseWorkTree, ShowPrefix];
                break;
            case "status":
                _throwOn = Key(Status);
                expected = [RevParseWorkTree, ShowPrefix, RemoteGetUrl, Status];
                break;
            case "fetch":
                _throwOn = Key(Fetch);
                expected = [RevParseWorkTree, ShowPrefix, RemoteGetUrl, Status, Fetch];
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(step), step, "Unknown step.");
        }

        var act = () => ActOnChildAsync();

        await act.Should().ThrowAsync<OperationCanceledException>();
        ShouldHaveRunExactly(Child, expected);
    }
}
