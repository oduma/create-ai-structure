using CreateAiStructure.Application.Runtime;
using CreateAiStructure.Domain.Common;
using CreateAiStructure.Infrastructure.Provisioning;
using FluentAssertions;
using NSubstitute;

namespace CreateAiStructure.Infrastructure.Tests.Provisioning;

public class GitMainBranchSynchronizerTests
{
    private static readonly string RepositoryDirectory =
        Path.Combine(Path.GetTempPath(), "car-git-main-branch-synchronizer-tests", "my-repo");

    private static readonly string[] Fetch = ["fetch", "origin"];
    private static readonly string[] ShowRemoteMain = ["show-ref", "--verify", "--quiet", "refs/remotes/origin/main"];
    private static readonly string[] ShowLocalMain = ["show-ref", "--verify", "--quiet", "refs/heads/main"];
    private static readonly string[] CheckoutMain = ["checkout", "main"];
    private static readonly string[] CheckoutTrack = ["checkout", "-b", "main", "--track", "origin/main"];
    private static readonly string[] Pull = ["pull", "--ff-only", "origin", "main"];
    private static readonly string[] RevParseHead = ["rev-parse", "--verify", "--quiet", "HEAD"];
    private static readonly string[] BranchRename = ["branch", "-M", "main"];

    private static readonly string[] ForbiddenArguments = ["-B", "reset", "--force", "-f", "--hard", "clean"];
    private static readonly char[] CmdMetacharacters = ['"', '%', '!', '^', '&', '|', '<', '>', '(', ')', '\r', '\n'];

    private readonly IProcessRunner _runner = Substitute.For<IProcessRunner>();
    private readonly List<(ProcessExecutionRequest Request, CancellationToken Token)> _calls = [];
    private readonly Dictionary<string, ProcessExecutionResult> _results = [];
    private string? _throwOn;

    public GitMainBranchSynchronizerTests()
    {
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

                return Task.FromResult(_results.TryGetValue(key, out var result) ? result : Ok());
            });
    }

    // ----- helpers -------------------------------------------------------------------------

    private static ProcessExecutionResult Ok() => new(0, string.Empty, string.Empty);

    private static ProcessExecutionResult Exit(int code, string stdout = "", string stderr = "") => new(code, stdout, stderr);

    private static string Key(IEnumerable<string> arguments) => string.Join(' ', arguments);

    private GitMainBranchSynchronizer CreateSut() => new(_runner);

    private void Given(string[] arguments, ProcessExecutionResult result) => _results[Key(arguments)] = result;

    private void GivenLocalMainAbsent() => Given(ShowLocalMain, Exit(1));

    private void GivenOriginMainMissing() => Given(ShowRemoteMain, Exit(1));

    private void GivenUnbornHead()
    {
        GivenOriginMainMissing();
        Given(RevParseHead, Exit(1));
    }

    private Task<Result> ActAsync(CancellationToken cancellationToken = default) =>
        CreateSut().SynchronizeAsync(RepositoryDirectory, cancellationToken);

    private void ShouldHaveRunExactly(params string[][] expected)
    {
        _calls.Select(c => c.Request.Arguments.ToArray()).Should().BeEquivalentTo(expected, o => o.WithStrictOrdering());
        _calls.Should().OnlyContain(c => c.Request.FileName == "git");
        _calls.Should().OnlyContain(c => c.Request.WorkingDirectory == RepositoryDirectory);
    }

    private static void ShouldBeFailure(Result result, string expectedCode, string expectedDiagnostic)
    {
        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(expectedCode);
        result.Error.Message.Should().Contain(expectedDiagnostic);
    }

    // ----- constructor guards --------------------------------------------------------------

    [Fact]
    public void Ctor_throws_when_process_runner_is_null()
    {
        var act = () => new GitMainBranchSynchronizer(null!);

        act.Should().Throw<ArgumentNullException>().WithParameterName("processRunner");
    }

    // ----- argument guards -----------------------------------------------------------------

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Throws_when_repository_directory_is_null_empty_or_whitespace(string? repositoryDirectory)
    {
        var act = () => CreateSut().SynchronizeAsync(repositoryDirectory!, CancellationToken.None);

        await act.Should().ThrowAsync<ArgumentException>().WithParameterName("repositoryDirectory");
        _calls.Should().BeEmpty();
    }

    [Fact]
    public async Task Throws_when_token_is_already_cancelled_without_running_anything()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var act = () => ActAsync(cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        _calls.Should().BeEmpty();
        await _runner.DidNotReceiveWithAnyArgs().RunAsync(default!, default);
    }

    // ----- happy paths ---------------------------------------------------------------------

    [Fact]
    public async Task Checks_out_existing_local_main_and_fast_forwards_it_from_origin()
    {
        using var cts = new CancellationTokenSource();

        var result = await ActAsync(cts.Token);

        result.IsSuccess.Should().BeTrue();
        ShouldHaveRunExactly(Fetch, ShowRemoteMain, ShowLocalMain, CheckoutMain, Pull);
        _calls.Should().OnlyContain(c => c.Token == cts.Token);
    }

    [Fact]
    public async Task Creates_tracking_main_when_local_main_is_absent_then_fast_forwards_it()
    {
        GivenLocalMainAbsent();
        using var cts = new CancellationTokenSource();

        var result = await ActAsync(cts.Token);

        result.IsSuccess.Should().BeTrue();
        ShouldHaveRunExactly(Fetch, ShowRemoteMain, ShowLocalMain, CheckoutTrack, Pull);
        _calls.Should().OnlyContain(c => c.Token == cts.Token);
    }

    [Fact]
    public async Task Renames_unborn_branch_to_main_when_origin_main_is_missing()
    {
        GivenUnbornHead();
        using var cts = new CancellationTokenSource();

        var result = await ActAsync(cts.Token);

        result.IsSuccess.Should().BeTrue();
        ShouldHaveRunExactly(Fetch, ShowRemoteMain, RevParseHead, BranchRename);
        _calls.Should().OnlyContain(c => c.Token == cts.Token);
    }

    // ----- step failures -------------------------------------------------------------------

    [Fact]
    public async Task Fails_with_GitFetchFailed_when_fetch_exits_non_zero()
    {
        Given(Fetch, Exit(128, "ignored stdout", "  fatal: could not read from remote  \n"));

        var result = await ActAsync();

        ShouldBeFailure(
            result,
            ProvisioningErrorCodes.GitFetchFailed,
            "git fetch origin failed with exit code 128: fatal: could not read from remote");
        result.Error.Code.Should().Be("Provisioning.GitFetchFailed");
        ShouldHaveRunExactly(Fetch);
    }

    [Fact]
    public async Task Fails_with_GitCheckoutFailed_when_checkout_of_existing_main_exits_non_zero()
    {
        Given(CheckoutMain, Exit(1, string.Empty, "error: pathspec conflict"));

        var result = await ActAsync();

        ShouldBeFailure(
            result,
            ProvisioningErrorCodes.GitCheckoutFailed,
            "git checkout main failed with exit code 1: error: pathspec conflict");
        result.Error.Code.Should().Be("Provisioning.GitCheckoutFailed");
        ShouldHaveRunExactly(Fetch, ShowRemoteMain, ShowLocalMain, CheckoutMain);
    }

    [Fact]
    public async Task Fails_with_GitCheckoutFailed_when_tracking_checkout_exits_non_zero()
    {
        GivenLocalMainAbsent();
        Given(CheckoutTrack, Exit(128, "tracking output", string.Empty));

        var result = await ActAsync();

        ShouldBeFailure(
            result,
            ProvisioningErrorCodes.GitCheckoutFailed,
            "git checkout -b main --track origin/main failed with exit code 128: tracking output");
        ShouldHaveRunExactly(Fetch, ShowRemoteMain, ShowLocalMain, CheckoutTrack);
    }

    [Fact]
    public async Task Fails_with_GitPullFailed_when_fast_forward_pull_exits_non_zero()
    {
        Given(Pull, Exit(1, string.Empty, "fatal: Not possible to fast-forward, aborting."));

        var result = await ActAsync();

        ShouldBeFailure(
            result,
            ProvisioningErrorCodes.GitPullFailed,
            "git pull --ff-only origin main failed with exit code 1: fatal: Not possible to fast-forward, aborting.");
        result.Error.Code.Should().Be("Provisioning.GitPullFailed");
        ShouldHaveRunExactly(Fetch, ShowRemoteMain, ShowLocalMain, CheckoutMain, Pull);
    }

    [Fact]
    public async Task Fails_with_DefaultBranchSetupFailed_when_branch_rename_exits_non_zero()
    {
        GivenUnbornHead();
        Given(BranchRename, Exit(2));

        var result = await ActAsync();

        ShouldBeFailure(
            result,
            ProvisioningErrorCodes.DefaultBranchSetupFailed,
            "git branch -M main failed with exit code 2: No diagnostic output was captured.");
        ShouldHaveRunExactly(Fetch, ShowRemoteMain, RevParseHead, BranchRename);
    }

    [Fact]
    public async Task Fails_with_OriginMainNotFound_when_head_exists_but_origin_main_is_missing()
    {
        GivenOriginMainMissing();

        var result = await ActAsync();

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(ProvisioningErrorCodes.OriginMainNotFound);
        result.Error.Code.Should().Be("Provisioning.OriginMainNotFound");
        result.Error.Message.Should().Contain("origin").And.Contain("main").And.Contain(RepositoryDirectory);
        ShouldHaveRunExactly(Fetch, ShowRemoteMain, RevParseHead);
    }

    // ----- cancellation --------------------------------------------------------------------

    public static TheoryData<string> CancellableSteps => new()
    {
        "fetch",
        "show-remote-main",
        "show-local-main",
        "checkout-main",
        "checkout-track",
        "pull",
        "rev-parse-head",
        "branch-rename",
    };

    [Theory]
    [MemberData(nameof(CancellableSteps))]
    public async Task Propagates_OperationCanceledException_from_the_runner_without_running_later_steps(string step)
    {
        var expected = ArrangeCancellationAt(step);

        var act = () => ActAsync();

        await act.Should().ThrowAsync<OperationCanceledException>();
        ShouldHaveRunExactly(expected);
    }

    private string[][] ArrangeCancellationAt(string step)
    {
        switch (step)
        {
            case "fetch":
                _throwOn = Key(Fetch);
                return [Fetch];
            case "show-remote-main":
                _throwOn = Key(ShowRemoteMain);
                return [Fetch, ShowRemoteMain];
            case "show-local-main":
                _throwOn = Key(ShowLocalMain);
                return [Fetch, ShowRemoteMain, ShowLocalMain];
            case "checkout-main":
                _throwOn = Key(CheckoutMain);
                return [Fetch, ShowRemoteMain, ShowLocalMain, CheckoutMain];
            case "checkout-track":
                GivenLocalMainAbsent();
                _throwOn = Key(CheckoutTrack);
                return [Fetch, ShowRemoteMain, ShowLocalMain, CheckoutTrack];
            case "pull":
                _throwOn = Key(Pull);
                return [Fetch, ShowRemoteMain, ShowLocalMain, CheckoutMain, Pull];
            case "rev-parse-head":
                GivenOriginMainMissing();
                _throwOn = Key(RevParseHead);
                return [Fetch, ShowRemoteMain, RevParseHead];
            case "branch-rename":
                GivenUnbornHead();
                _throwOn = Key(BranchRename);
                return [Fetch, ShowRemoteMain, RevParseHead, BranchRename];
            default:
                throw new ArgumentOutOfRangeException(nameof(step), step, "Unknown step.");
        }
    }

    // ----- safety --------------------------------------------------------------------------

    [Fact]
    public async Task Never_emits_destructive_arguments_or_cmd_metacharacters_on_any_path()
    {
        var recorded = new List<string>();

        foreach (var arrange in new Action[] { () => { }, GivenLocalMainAbsent, GivenUnbornHead, GivenOriginMainMissing })
        {
            _calls.Clear();
            _results.Clear();
            arrange();

            await ActAsync();

            _calls.Should().NotBeEmpty();
            recorded.AddRange(_calls.SelectMany(c => c.Request.Arguments));
        }

        recorded.Should().NotBeEmpty();
        recorded.Should().NotContain(ForbiddenArguments);
        recorded.Should().OnlyContain(a => a.IndexOfAny(CmdMetacharacters) < 0);
    }
}
