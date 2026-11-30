using CreateAiStructure.Application.Provisioning;
using CreateAiStructure.Application.Runtime;
using CreateAiStructure.Domain.Common;
using CreateAiStructure.Domain.Scaffolding;
using CreateAiStructure.Infrastructure.Provisioning;
using FluentAssertions;
using NSubstitute;

namespace CreateAiStructure.Infrastructure.Tests.Provisioning;

/// <summary>
/// AC-3 and the remote part of AC-7: no non-empty local repository exists, the GitHub repository exists, and it is
/// cloned (<see cref="RepositoryProvisioningMode.ClonedExistingRemote"/>).
/// </summary>
public class RepositoryPreparerRemoteTests
{
    private const string Name = "my-repo";
    private const string Login = "octo\n";
    private const string FullName = "octo/my-repo\n";
    private const string RemoteUrl = "https://github.com/octo/my-repo.git\n";
    private const string ExpectedSlug = "octo/my-repo";

    private static readonly string Root = Path.Combine(Path.GetTempPath(), "car-repository-preparer-remote-tests");
    private static readonly string Parent = Path.Combine(Root, "work");
    private static readonly string Child = Path.Combine(Parent, Name);

    private static readonly Command GhUser = new("gh", ["api", "user", "--jq", ".login"], Parent);
    private static readonly Command Lookup = new("gh", ["api", "repos/octo/my-repo", "--jq", ".full_name"], Parent);
    private static readonly Command Clone = new("gh", ["repo", "clone", "octo/my-repo", "my-repo"], Parent);
    private static readonly Command RemoteGetUrl = new("git", ["remote", "get-url", "origin"], Child);
    private static readonly Command Fetch = new("git", ["fetch", "origin"], Child);
    private static readonly Command ShowRemoteMain = new("git", ["show-ref", "--verify", "--quiet", "refs/remotes/origin/main"], Child);
    private static readonly Command ShowLocalMain = new("git", ["show-ref", "--verify", "--quiet", "refs/heads/main"], Child);
    private static readonly Command CheckoutMain = new("git", ["checkout", "main"], Child);
    private static readonly Command CheckoutTrack = new("git", ["checkout", "-b", "main", "--track", "origin/main"], Child);
    private static readonly Command Pull = new("git", ["pull", "--ff-only", "origin", "main"], Child);
    private static readonly Command RevParseHead = new("git", ["rev-parse", "--verify", "--quiet", "HEAD"], Child);
    private static readonly Command BranchRename = new("git", ["branch", "-M", "main"], Child);

    private static readonly Command[] Probes = [GhUser, Lookup, Clone];
    private static readonly Command[] SyncWithLocalMain = [Fetch, ShowRemoteMain, ShowLocalMain, CheckoutMain, Pull];

    private readonly IProcessRunner _runner = Substitute.For<IProcessRunner>();
    private readonly IFileSystem _fileSystem = Substitute.For<IFileSystem>();
    private readonly List<(ProcessExecutionRequest Request, CancellationToken Token)> _calls = [];
    private readonly Dictionary<string, ProcessExecutionResult> _results = [];
    private string? _throwOn;
    private bool _childExists;
    private bool _cloneCreatesDirectory = true;

    public RepositoryPreparerRemoteTests()
    {
        Given(GhUser, Exit(0, Login));
        Given(Lookup, Exit(0, FullName));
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
                if (request.FileName == "gh" && request.Arguments.Count > 1 && request.Arguments[0] == "repo"
                    && result.Succeeded && _cloneCreatesDirectory)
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

    private void ShouldNotHaveRunCreate() =>
        _calls.Should().NotContain(c => c.Request.Arguments.Contains("create"));

    private static void ShouldBeFailure(Result<RepositoryPreparationResult> result, string expectedCode)
    {
        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(expectedCode);
    }

    private static void ShouldBeClonedExistingRemote(Result<RepositoryPreparationResult> result)
    {
        result.IsSuccess.Should().BeTrue();
        result.Value.Should().Be(new RepositoryPreparationResult(
            Child,
            ExpectedSlug,
            RepositoryProvisioningMode.ClonedExistingRemote));
    }

    // ----- AC-3: triggers and happy path ---------------------------------------------------

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PrepareRepositoryAsync_clones_existing_remote_when_child_is_missing_or_empty(bool childExistsButEmpty)
    {
        GivenChild(childExistsButEmpty);
        using var cts = new CancellationTokenSource();

        var result = await ActAsync(cts.Token);

        ShouldBeClonedExistingRemote(result);
        ShouldHaveRunExactly([.. Probes, RemoteGetUrl, .. SyncWithLocalMain]);
        ShouldNotHaveRunCreate();
        _calls.Should().OnlyContain(c => c.Token == cts.Token);
    }

    [Fact]
    public async Task PrepareRepositoryAsync_passes_the_repos_path_as_a_single_argument_and_no_double_dash_to_clone()
    {
        await ActAsync();

        _calls.Should().HaveCountGreaterThan(2);
        var lookup = _calls[1].Request;
        lookup.FileName.Should().Be("gh");
        lookup.Arguments.Should().Equal("api", "repos/octo/my-repo", "--jq", ".full_name");
        lookup.WorkingDirectory.Should().Be(Parent);

        var clone = _calls[2].Request;
        clone.FileName.Should().Be("gh");
        clone.Arguments.Should().Equal("repo", "clone", "octo/my-repo", "my-repo");
        clone.Arguments.Should().NotContain("--");
        clone.WorkingDirectory.Should().Be(Parent);
    }

    [Fact]
    public async Task PrepareRepositoryAsync_trims_padded_login_and_full_name()
    {
        Given(GhUser, Exit(0, "  octo \r\n"));
        Given(Lookup, Exit(0, "  octo/my-repo \r\n"));

        var result = await ActAsync();

        ShouldBeClonedExistingRemote(result);
        ShouldHaveRunExactly([.. Probes, RemoteGetUrl, .. SyncWithLocalMain]);
    }

    [Fact]
    public async Task PrepareRepositoryAsync_accepts_a_case_only_different_full_name_clones_it_and_reports_the_origin_slug()
    {
        Given(Lookup, Exit(0, "Octo/My-Repo\n"));
        Given(RemoteGetUrl, Exit(0, "git@github.com:Octo/My-Repo.git\n"));

        var result = await ActAsync();

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().Be(new RepositoryPreparationResult(
            Child,
            "Octo/My-Repo",
            RepositoryProvisioningMode.ClonedExistingRemote));
        ShouldHaveRunExactly(
            [GhUser, Lookup, new Command("gh", ["repo", "clone", "Octo/My-Repo", "my-repo"], Parent), RemoteGetUrl, .. SyncWithLocalMain]);
    }

    [Fact]
    public async Task PrepareRepositoryAsync_uses_the_authenticated_login_as_the_lookup_owner()
    {
        Given(GhUser, Exit(0, "other-user\n"));
        Given(new Command("gh", ["api", "repos/other-user/my-repo", "--jq", ".full_name"], Parent), Exit(0, "other-user/my-repo\n"));
        Given(RemoteGetUrl, Exit(0, "https://github.com/other-user/my-repo.git\n"));

        var result = await ActAsync();

        result.IsSuccess.Should().BeTrue();
        result.Value.RepositorySlug.Should().Be("other-user/my-repo");
        _calls.Should().HaveCountGreaterThan(2);
        _calls[1].Request.Arguments.Should().Equal("api", "repos/other-user/my-repo", "--jq", ".full_name");
        _calls[2].Request.Arguments.Should().Equal("repo", "clone", "other-user/my-repo", "my-repo");
    }

    [Fact]
    public async Task PrepareRepositoryAsync_clones_when_local_main_is_absent_by_creating_a_tracking_branch()
    {
        Given(ShowLocalMain, Exit(1));

        var result = await ActAsync();

        ShouldBeClonedExistingRemote(result);
        ShouldHaveRunExactly([.. Probes, RemoteGetUrl, Fetch, ShowRemoteMain, ShowLocalMain, CheckoutTrack, Pull]);
    }

    // ----- AC-3: empty remote --------------------------------------------------------------

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PrepareRepositoryAsync_renames_unborn_branch_to_main_when_cloned_remote_is_empty(bool childExistsButEmpty)
    {
        GivenChild(childExistsButEmpty);
        Given(ShowRemoteMain, Exit(1));
        Given(RevParseHead, Exit(1));

        var result = await ActAsync();

        ShouldBeClonedExistingRemote(result);
        ShouldHaveRunExactly([.. Probes, RemoteGetUrl, Fetch, ShowRemoteMain, RevParseHead, BranchRename]);
        ShouldNotHaveRunCreate();
    }

    // ----- AC-3: gh api user failures ------------------------------------------------------

    [Fact]
    public async Task PrepareRepositoryAsync_fails_with_GitHubUserLookupFailed_when_gh_api_user_exits_non_zero()
    {
        var failure = Exit(4, string.Empty, "gh: To get started with GitHub CLI, please run:  gh auth login\n");
        Given(GhUser, failure);

        var result = await ActAsync();

        ShouldBeFailure(result, ProvisioningErrorCodes.GitHubUserLookupFailed);
        result.Error.Code.Should().Be("Provisioning.GitHubUserLookupFailed");
        result.Error.Message.Should().Be(SubprocessDiagnostics.Describe("gh api user", failure));
        ShouldHaveRunExactly(GhUser);
    }

    public static TheoryData<string, string, string?> InvalidLogins => new()
    {
        // stdout, expected (redacted) fragment, forbidden fragment
        { "", "<empty>", null },
        { "   \n", "<empty>", null },
        { "-evil\n", "-evil", null },
        { "a b\n", "a b", null },
        { "octo\u001b[31m\n", "octo[31m", "\u001b" },
        { "https://x:tok@h\n", "https://***@h", "tok" },
    };

    [Theory]
    [MemberData(nameof(InvalidLogins))]
    public async Task PrepareRepositoryAsync_fails_with_GitHubUserLookupFailed_and_redacts_an_invalid_login(
        string stdout,
        string expectedFragment,
        string? forbiddenFragment)
    {
        Given(GhUser, Exit(0, stdout));

        var result = await ActAsync();

        ShouldBeFailure(result, ProvisioningErrorCodes.GitHubUserLookupFailed);
        result.Error.Message.Should().Contain(expectedFragment);
        if (forbiddenFragment is not null)
        {
            result.Error.Message.Should().NotContain(forbiddenFragment);
        }

        result.Error.Message.Should().NotContain("\n").And.NotContain("\r");
        ShouldHaveRunExactly(GhUser);
    }

    // ----- AC-3: lookup failures that must not fall through to create ----------------------

    public static TheoryData<int, string, string> NonNotFoundLookupFailures => new()
    {
        { 1, string.Empty, "HTTP 403: Resource not accessible by integration (https://api.github.com/repos/octo/my-repo)\n" },
        { 1, string.Empty, "HTTP 500: Internal Server Error\n" },
        { 1, string.Empty, "error connecting to api.github.com\ncheck your internet connection or https://githubstatus.com\n" },
        { 1, string.Empty, "HTTP 401: Bad credentials\n" },
        { 1, "HTTP 404: Not Found\n", string.Empty },
        { 1, string.Empty, string.Empty },
    };

    [Theory]
    [MemberData(nameof(NonNotFoundLookupFailures))]
    public async Task PrepareRepositoryAsync_fails_with_RemoteRepositoryLookupFailed_and_never_creates_when_lookup_fails_without_404_in_stderr(
        int exitCode,
        string stdout,
        string stderr)
    {
        var failure = Exit(exitCode, stdout, stderr);
        Given(Lookup, failure);

        var result = await ActAsync();

        ShouldBeFailure(result, ProvisioningErrorCodes.RemoteRepositoryLookupFailed);
        result.Error.Code.Should().Be("Provisioning.RemoteRepositoryLookupFailed");
        result.Error.Message.Should().Be(SubprocessDiagnostics.Describe("gh api repos/octo/my-repo", failure));
        ShouldHaveRunExactly(GhUser, Lookup);
        ShouldNotHaveRunCreate();
    }

    public static TheoryData<string, string, string?> InvalidFullNames => new()
    {
        // stdout, expected (redacted) fragment, forbidden fragment
        { "octo\n", "octo", null },
        { "a/b/c\n", "a/b/c", null },
        { "-x/y\n", "-x/y", null },
        { "", "<empty>", null },
        { "https://x:tok@h/octo/my-repo\n", "https://***@h/octo/my-repo", "tok" },
        { "octo/my-repo\u001b[31m\n", "octo/my-repo[31m", "\u001b" },
    };

    [Theory]
    [MemberData(nameof(InvalidFullNames))]
    public async Task PrepareRepositoryAsync_fails_with_RemoteRepositoryLookupFailed_and_redacts_an_invalid_full_name(
        string stdout,
        string expectedFragment,
        string? forbiddenFragment)
    {
        Given(Lookup, Exit(0, stdout));

        var result = await ActAsync();

        ShouldBeFailure(result, ProvisioningErrorCodes.RemoteRepositoryLookupFailed);
        result.Error.Message.Should().Contain(expectedFragment);
        if (forbiddenFragment is not null)
        {
            result.Error.Message.Should().NotContain(forbiddenFragment);
        }

        result.Error.Message.Should().NotContain("\n").And.NotContain("\r");
        ShouldHaveRunExactly(GhUser, Lookup);
        ShouldNotHaveRunCreate();
    }

    [Theory]
    [InlineData("other/my-repo\n", "other/my-repo")]
    [InlineData("octo/renamed\n", "octo/renamed")]
    public async Task PrepareRepositoryAsync_fails_with_RemoteRepositoryLookupFailed_and_never_clones_when_GitHub_resolves_a_different_repository(
        string stdout,
        string resolvedSlug)
    {
        Given(Lookup, Exit(0, stdout));

        var result = await ActAsync();

        ShouldBeFailure(result, ProvisioningErrorCodes.RemoteRepositoryLookupFailed);
        result.Error.Message.Should().Contain("octo/my-repo").And.Contain(resolvedSlug).And.ContainEquivalentOf("different repository");
        result.Error.Message.Should().NotContain("\n").And.NotContain("\r");
        ShouldHaveRunExactly(GhUser, Lookup);
        ShouldNotHaveRunCreate();
    }

    // ----- AC-3: clone failures ------------------------------------------------------------

    [Fact]
    public async Task PrepareRepositoryAsync_fails_with_RepositoryCloneFailed_when_clone_exits_non_zero()
    {
        var failure = Exit(1, string.Empty, "fatal: could not read from remote repository\n");
        Given(Clone, failure);

        var result = await ActAsync();

        ShouldBeFailure(result, ProvisioningErrorCodes.RepositoryCloneFailed);
        result.Error.Code.Should().Be("Provisioning.RepositoryCloneFailed");
        result.Error.Message.Should().Be(SubprocessDiagnostics.Describe("gh repo clone", failure));
        ShouldHaveRunExactly(Probes);
        ShouldNotHaveRunCreate();
    }

    [Fact]
    public async Task PrepareRepositoryAsync_fails_with_CloneDirectoryNotFound_when_clone_leaves_no_directory()
    {
        _cloneCreatesDirectory = false;

        var result = await ActAsync();

        ShouldBeFailure(result, ProvisioningErrorCodes.CloneDirectoryNotFound);
        result.Error.Code.Should().Be("Provisioning.CloneDirectoryNotFound");
        result.Error.Message.Should().Contain(Child);
        ShouldHaveRunExactly(Probes);
    }

    // ----- AC-3: origin failures -----------------------------------------------------------

    [Fact]
    public async Task PrepareRepositoryAsync_fails_with_RemoteOriginLookupFailed_when_cloned_origin_lookup_exits_non_zero()
    {
        Given(RemoteGetUrl, Exit(2, string.Empty, "error: No such remote 'origin'\n"));

        var result = await ActAsync();

        ShouldBeFailure(result, ProvisioningErrorCodes.RemoteOriginLookupFailed);
        result.Error.Message.Should()
            .Be("git remote get-url origin failed with exit code 2: error: No such remote 'origin'");
        ShouldHaveRunExactly([.. Probes, RemoteGetUrl]);
    }

    [Fact]
    public async Task PrepareRepositoryAsync_fails_with_RemoteOriginInvalid_and_redacts_credentials_of_cloned_origin()
    {
        Given(RemoteGetUrl, Exit(0, "https://user:secret@host/x\n"));

        var result = await ActAsync();

        ShouldBeFailure(result, ProvisioningErrorCodes.RemoteOriginInvalid);
        result.Error.Message.Should().NotContain("secret").And.NotContain("user:");
        result.Error.Message.Should().Contain("https://***@host/x");
        ShouldHaveRunExactly([.. Probes, RemoteGetUrl]);
    }

    [Fact]
    public async Task PrepareRepositoryAsync_fails_with_RemoteOriginInvalid_and_shows_empty_placeholder_for_blank_cloned_origin()
    {
        Given(RemoteGetUrl, Exit(0, "  \n"));

        var result = await ActAsync();

        ShouldBeFailure(result, ProvisioningErrorCodes.RemoteOriginInvalid);
        result.Error.Message.Should().Contain("<empty>");
        ShouldHaveRunExactly([.. Probes, RemoteGetUrl]);
    }

    // ----- AC-3: sync failures propagate unchanged -----------------------------------------

    public static TheoryData<string> SyncFailures => new()
    {
        "fetch", "checkout-main", "checkout-track", "pull", "origin-main-missing", "branch-rename",
    };

    [Theory]
    [MemberData(nameof(SyncFailures))]
    public async Task PrepareRepositoryAsync_propagates_each_sync_failure_code(string failingStep)
    {
        string expectedCode;
        string expectedMessage;
        Command[] expectedSync;
        switch (failingStep)
        {
            case "fetch":
                var fetch = Exit(128, string.Empty, "fatal: unable to access remote\n");
                Given(Fetch, fetch);
                expectedCode = ProvisioningErrorCodes.GitFetchFailed;
                expectedMessage = SubprocessDiagnostics.Describe("git fetch origin", fetch);
                expectedSync = [Fetch];
                break;
            case "checkout-main":
                var checkoutMain = Exit(1, string.Empty, "error: checkout failed\n");
                Given(CheckoutMain, checkoutMain);
                expectedCode = ProvisioningErrorCodes.GitCheckoutFailed;
                expectedMessage = SubprocessDiagnostics.Describe("git checkout main", checkoutMain);
                expectedSync = [Fetch, ShowRemoteMain, ShowLocalMain, CheckoutMain];
                break;
            case "checkout-track":
                var checkoutTrack = Exit(1, string.Empty, "error: track failed\n");
                Given(ShowLocalMain, Exit(1));
                Given(CheckoutTrack, checkoutTrack);
                expectedCode = ProvisioningErrorCodes.GitCheckoutFailed;
                expectedMessage = SubprocessDiagnostics.Describe("git checkout -b main --track origin/main", checkoutTrack);
                expectedSync = [Fetch, ShowRemoteMain, ShowLocalMain, CheckoutTrack];
                break;
            case "pull":
                var pull = Exit(1, string.Empty, "fatal: Not possible to fast-forward, aborting.\n");
                Given(Pull, pull);
                expectedCode = ProvisioningErrorCodes.GitPullFailed;
                expectedMessage = SubprocessDiagnostics.Describe("git pull --ff-only origin main", pull);
                expectedSync = SyncWithLocalMain;
                break;
            case "origin-main-missing":
                Given(ShowRemoteMain, Exit(1));
                expectedCode = ProvisioningErrorCodes.OriginMainNotFound;
                expectedMessage = $"The remote 'origin' has no 'main' branch to sync for repository '{Child}'.";
                expectedSync = [Fetch, ShowRemoteMain, RevParseHead];
                break;
            case "branch-rename":
                var rename = Exit(2);
                Given(ShowRemoteMain, Exit(1));
                Given(RevParseHead, Exit(1));
                Given(BranchRename, rename);
                expectedCode = ProvisioningErrorCodes.DefaultBranchSetupFailed;
                expectedMessage = SubprocessDiagnostics.Describe("git branch -M main", rename);
                expectedSync = [Fetch, ShowRemoteMain, RevParseHead, BranchRename];
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(failingStep), failingStep, "Unknown step.");
        }

        var result = await ActAsync();

        ShouldBeFailure(result, expectedCode);
        result.Error.Message.Should().Be(expectedMessage);
        ShouldHaveRunExactly([.. Probes, RemoteGetUrl, .. expectedSync]);
        ShouldNotHaveRunCreate();
    }

    // ----- AC-7 (remote): cancellation -----------------------------------------------------

    public static TheoryData<string> CancellableSteps => new() { "gh-api-user", "lookup", "clone", "fetch" };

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
            case "clone":
                ThrowOn(Clone);
                expected = Probes;
                break;
            case "fetch":
                ThrowOn(Fetch);
                expected = [.. Probes, RemoteGetUrl, Fetch];
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(step), step, "Unknown step.");
        }

        var act = () => ActAsync();

        await act.Should().ThrowAsync<OperationCanceledException>();
        ShouldHaveRunExactly(expected);
    }
}
