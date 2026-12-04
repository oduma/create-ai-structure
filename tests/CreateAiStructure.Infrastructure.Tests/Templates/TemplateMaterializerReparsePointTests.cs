using CreateAiStructure.Application.Runtime;
using CreateAiStructure.Application.Templates;
using CreateAiStructure.Domain.Common;
using CreateAiStructure.Domain.Scaffolding;
using CreateAiStructure.Domain.Templates;
using CreateAiStructure.Infrastructure.Templates;
using FluentAssertions;
using NSubstitute;

namespace CreateAiStructure.Infrastructure.Tests.Templates;

/// <summary>
/// Specifies reparse-point enforcement in every mode of <see cref="TemplateMaterializer"/> (Epic #76 FR-1.3, AC-3;
/// Sub-Issue #84): strict <c>MaterializeAsync</c>, incremental skip and incremental force-overwrite each probe
/// <see cref="IFileSystem.IsReparsePoint"/> on the destination and on every ancestor strictly beneath the target root
/// (nearest first) before any existence probe, reject a reparse point with
/// <see cref="TemplateMaterializer.ReparsePointNotAllowed"/> and a zero-write Phase A, never probe the root or anything
/// above it, never probe unsafe or duplicate paths, and map probe failures to <c>FileSystemAccessFailed</c> — all over
/// NSubstitute ports.
/// </summary>
public class TemplateMaterializerReparsePointTests
{
    private const string RepoNameValue = "reparse-point-repo";
    private const string ClaudeTemplatePath = "CLAUDE.md";
    private const string AgentsTemplatePath = "AGENTS.md";
    private const string NestedTemplatePath = ".claude/agents/reviewer.md";
    private const string StrictMode = "strict";
    private const string SkipMode = "incremental skip";
    private const string ForceMode = "incremental force-overwrite";
    private const string DestinationLocation = "destination";
    private const string NearestAncestorLocation = "nearest ancestor";
    private const string TopAncestorLocation = "top ancestor beneath root";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "cas-reparse-point-tests", Guid.NewGuid().ToString("N"));
    private readonly ITemplateResourceProvider _provider = Substitute.For<ITemplateResourceProvider>();
    private readonly ITemplateRenderer _renderer = Substitute.For<ITemplateRenderer>();
    private readonly IFileSystem _fileSystem = Substitute.For<IFileSystem>();

    public TemplateMaterializerReparsePointTests()
    {
        // Default port behaviour: every template reads as "raw:<path>", rendering prefixes "rendered:", nothing exists
        // and nothing is a reparse point.
        _provider.ReadTemplateAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult(Result<string>.Success($"raw:{call.ArgAt<string>(0)}")));
        _renderer.Render(Arg.Any<string>(), Arg.Any<TemplateRenderContext>())
            .Returns(call => $"rendered:{call.ArgAt<string>(0)}");
        _fileSystem.FileExists(Arg.Any<string>()).Returns(false);
        _fileSystem.IsReparsePoint(Arg.Any<string>()).Returns(false);
    }

    public static TheoryData<string> Modes() => new()
    {
        StrictMode,
        SkipMode,
        ForceMode,
    };

    public static TheoryData<string> IncrementalModes() => new()
    {
        SkipMode,
        ForceMode,
    };

    public static TheoryData<string, string> ModesAndLocations() => Cross(
        [StrictMode, SkipMode, ForceMode],
        [DestinationLocation, NearestAncestorLocation, TopAncestorLocation]);

    public static TheoryData<string, string> IncrementalModesAndLocations() => Cross(
        [SkipMode, ForceMode],
        [DestinationLocation, NearestAncestorLocation, TopAncestorLocation]);

    public static TheoryData<string, string, string> ModesLocationsAndExceptionKinds()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var mode in new[] { StrictMode, SkipMode, ForceMode })
        {
            foreach (var location in new[] { DestinationLocation, NearestAncestorLocation, TopAncestorLocation })
            {
                foreach (var kind in new[] { nameof(IOException), nameof(UnauthorizedAccessException) })
                {
                    data.Add(mode, location, kind);
                }
            }
        }

        return data;
    }

    public static TheoryData<string, string> ModesAndUnsafePaths() => Cross([StrictMode, SkipMode, ForceMode], ["../x", "docs\\guide.md"]);

    // ---------------------------------------------------------------- error code

    [Fact]
    public void ReparsePointNotAllowed_is_a_public_error_code_constant_following_the_TemplateMaterializer_prefix_style()
    {
        TemplateMaterializer.ReparsePointNotAllowed.Should().Be("TemplateMaterializer.ReparsePointNotAllowed");
    }

    // ---------------------------------------------------------------- rejection at the destination or an ancestor

    [Theory]
    [MemberData(nameof(ModesAndLocations))]
    public async Task A_reparse_point_fails_with_ReparsePointNotAllowed_naming_the_path_and_relative_path_with_zero_port_work_when_it_is_the_first_path(
        string mode, string location)
    {
        var offendingPath = ArrangeReparsePoint(location);

        var error = await InvokeFailureAsync(mode, [NestedTemplatePath, ClaudeTemplatePath]);

        AssertReparsePointNotAllowed(error, offendingPath, NestedTemplatePath);
        await _provider.DidNotReceiveWithAnyArgs().ReadTemplateAsync(default!, default);
        _renderer.DidNotReceiveWithAnyArgs().Render(default!, default!);
        _fileSystem.DidNotReceive().IsReparsePoint(DestinationOf(ClaudeTemplatePath));
        AssertNoWritesOrDirectories();
    }

    [Theory]
    [MemberData(nameof(ModesAndLocations))]
    public async Task A_reparse_point_fails_with_ReparsePointNotAllowed_and_writes_nothing_after_earlier_valid_paths_were_queued(
        string mode, string location)
    {
        if (mode == ForceMode)
        {
            // An earlier path queued for overwrite must still not be overwritten.
            _fileSystem.FileExists(DestinationOf(ClaudeTemplatePath)).Returns(true);
        }

        var offendingPath = ArrangeReparsePoint(location);

        var error = await InvokeFailureAsync(mode, [ClaudeTemplatePath, AgentsTemplatePath, NestedTemplatePath]);

        AssertReparsePointNotAllowed(error, offendingPath, NestedTemplatePath);
        await _provider.DidNotReceive().ReadTemplateAsync(NestedTemplatePath, Arg.Any<CancellationToken>());
        _renderer.DidNotReceive().Render($"raw:{NestedTemplatePath}", Arg.Any<TemplateRenderContext>());
        _fileSystem.DidNotReceive().FileExists(DestinationOf(NestedTemplatePath));
        _fileSystem.DidNotReceive().DirectoryExists(DestinationOf(NestedTemplatePath));
        AssertNoWritesOrDirectories();
    }

    [Theory]
    [MemberData(nameof(ModesAndLocations))]
    public async Task A_reparse_point_over_an_existing_destination_is_rejected_instead_of_skipped_refused_or_overwritten(
        string mode, string location)
    {
        _fileSystem.FileExists(DestinationOf(NestedTemplatePath)).Returns(true);
        var offendingPath = ArrangeReparsePoint(location);

        var error = await InvokeFailureAsync(mode, [NestedTemplatePath]);

        AssertReparsePointNotAllowed(error, offendingPath, NestedTemplatePath);
        _fileSystem.DidNotReceive().FileExists(DestinationOf(NestedTemplatePath));
        await _provider.DidNotReceiveWithAnyArgs().ReadTemplateAsync(default!, default);
        _renderer.DidNotReceiveWithAnyArgs().Render(default!, default!);
        AssertNoWritesOrDirectories();
    }

    [Theory]
    [MemberData(nameof(IncrementalModes))]
    public async Task A_reparse_point_destination_that_exists_is_not_reported_as_skipped_or_overwritten(string mode)
    {
        _fileSystem.FileExists(DestinationOf(ClaudeTemplatePath)).Returns(true);
        _fileSystem.IsReparsePoint(DestinationOf(ClaudeTemplatePath)).Returns(true);

        var result = await InvokeIncrementalAsync(mode, [ClaudeTemplatePath]);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(TemplateMaterializer.ReparsePointNotAllowed);
        AssertNoWritesOrDirectories();
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public async Task The_nearest_reparse_ancestor_is_reported_and_farther_ancestors_are_not_probed(string mode)
    {
        _fileSystem.IsReparsePoint(RootChild(".claude", "agents")).Returns(true);
        _fileSystem.IsReparsePoint(RootChild(".claude")).Returns(true);

        var error = await InvokeFailureAsync(mode, [NestedTemplatePath]);

        AssertReparsePointNotAllowed(error, RootChild(".claude", "agents"), NestedTemplatePath);
        ReparseProbes().Should().Equal(DestinationOf(NestedTemplatePath), RootChild(".claude", "agents"));
        _fileSystem.DidNotReceive().IsReparsePoint(RootChild(".claude"));
    }

    // ---------------------------------------------------------------- probe ordering and bounds

    [Theory]
    [MemberData(nameof(Modes))]
    public async Task Every_path_probes_its_destination_then_each_ancestor_beneath_the_root_nearest_first_before_FileExists(string mode)
    {
        const string deep = "a/b/c.md";

        var succeeded = await InvokeSucceedsAsync(mode, [ClaudeTemplatePath, deep]);

        succeeded.Should().BeTrue();
        ReparseProbes().Should().Equal(
            DestinationOf(ClaudeTemplatePath),
            DestinationOf(deep),
            RootChild("a", "b"),
            RootChild("a"));

        Received.InOrder(() =>
        {
            _fileSystem.IsReparsePoint(DestinationOf(ClaudeTemplatePath));
            _fileSystem.FileExists(DestinationOf(ClaudeTemplatePath));
            _fileSystem.IsReparsePoint(DestinationOf(deep));
            _fileSystem.IsReparsePoint(RootChild("a", "b"));
            _fileSystem.IsReparsePoint(RootChild("a"));
            _fileSystem.FileExists(DestinationOf(deep));
        });
    }

    [Theory]
    [MemberData(nameof(IncrementalModes))]
    public async Task An_existing_destination_still_has_its_reparse_probes_run_before_FileExists(string mode)
    {
        const string deep = "a/b/c.md";
        _fileSystem.FileExists(DestinationOf(deep)).Returns(true);

        var result = await InvokeIncrementalAsync(mode, [deep]);

        result.IsSuccess.Should().BeTrue();
        ReparseProbes().Should().Equal(DestinationOf(deep), RootChild("a", "b"), RootChild("a"));
        Received.InOrder(() =>
        {
            _fileSystem.IsReparsePoint(DestinationOf(deep));
            _fileSystem.IsReparsePoint(RootChild("a", "b"));
            _fileSystem.IsReparsePoint(RootChild("a"));
            _fileSystem.FileExists(DestinationOf(deep));
        });
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public async Task The_root_and_its_ancestors_are_never_probed_even_when_they_are_reparse_points(string mode)
    {
        var rootAndAbove = RootAndAncestors();
        foreach (var path in rootAndAbove)
        {
            _fileSystem.IsReparsePoint(path).Returns(true);
        }

        var succeeded = await InvokeSucceedsAsync(mode, [ClaudeTemplatePath, NestedTemplatePath]);

        succeeded.Should().BeTrue();
        foreach (var path in rootAndAbove)
        {
            _fileSystem.DidNotReceive().IsReparsePoint(path);
        }

        _fileSystem.DidNotReceive().IsReparsePoint(NormalizedRoot() + Path.DirectorySeparatorChar);
        ReparseProbes().Should().OnlyContain(path => TemplatePathGuard.IsContained(NormalizedRoot(), path));
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public async Task A_target_directory_with_a_trailing_separator_bounds_the_ancestor_walk_at_the_root(string mode)
    {
        var rootWithSeparator = NormalizedRoot() + Path.DirectorySeparatorChar;

        var succeeded = await InvokeSucceedsAsync(mode, [NestedTemplatePath], rootWithSeparator);

        succeeded.Should().BeTrue();
        ReparseProbes().Should().Equal(
            DestinationOf(NestedTemplatePath), RootChild(".claude", "agents"), RootChild(".claude"));
    }

    // ---------------------------------------------------------------- unsafe and duplicate paths are never probed

    [Theory]
    [MemberData(nameof(ModesAndUnsafePaths))]
    public async Task An_unsafe_path_fails_with_UnsafeTemplatePath_without_any_reparse_probe(string mode, string unsafePath)
    {
        var error = await InvokeFailureAsync(mode, [unsafePath]);

        error.Code.Should().Be("TemplateMaterializer.UnsafeTemplatePath");
        _fileSystem.DidNotReceiveWithAnyArgs().IsReparsePoint(default!);
        AssertNoWritesOrDirectories();
    }

    [Theory]
    [MemberData(nameof(ModesAndUnsafePaths))]
    public async Task An_unsafe_path_after_a_valid_one_adds_no_reparse_probe_of_its_own(string mode, string unsafePath)
    {
        var error = await InvokeFailureAsync(mode, [ClaudeTemplatePath, unsafePath]);

        error.Code.Should().Be("TemplateMaterializer.UnsafeTemplatePath");
        ReparseProbes().Should().Equal(DestinationOf(ClaudeTemplatePath));
        AssertNoWritesOrDirectories();
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public async Task A_duplicate_destination_fails_with_DuplicateDestination_without_a_reparse_probe_of_the_duplicate(string mode)
    {
        var error = await InvokeFailureAsync(mode, [ClaudeTemplatePath, "claude.md"]);

        error.Code.Should().Be("TemplateMaterializer.DuplicateDestination");
        ReparseProbes().Should().Equal(DestinationOf(ClaudeTemplatePath));
        _fileSystem.DidNotReceive().IsReparsePoint(DestinationOf("claude.md"));
        AssertNoWritesOrDirectories();
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public async Task A_duplicate_destination_is_reported_even_when_the_duplicate_would_be_a_reparse_point(string mode)
    {
        _fileSystem.IsReparsePoint(DestinationOf("claude.md")).Returns(true);
        _fileSystem.IsReparsePoint(DestinationOf(ClaudeTemplatePath)).Returns(false);

        var error = await InvokeFailureAsync(mode, [ClaudeTemplatePath, "claude.md"]);

        error.Code.Should().Be("TemplateMaterializer.DuplicateDestination");
        ReparseProbes().Should().ContainSingle();
    }

    // ---------------------------------------------------------------- probe exception translation

    [Theory]
    [MemberData(nameof(ModesLocationsAndExceptionKinds))]
    public async Task A_reparse_probe_exception_maps_to_FileSystemAccessFailed_naming_the_inspected_path_and_writes_nothing(
        string mode, string location, string kind)
    {
        const string exceptionMessage = "reparse probe refused";
        var inspectedPath = PathAt(location);
        _fileSystem.IsReparsePoint(inspectedPath).Returns(_ => throw CreateException(kind, exceptionMessage));

        var error = await InvokeFailureAsync(mode, [ClaudeTemplatePath, NestedTemplatePath]);

        error.Code.Should().Be("TemplateMaterializer.FileSystemAccessFailed");
        error.Message.Should().Contain(inspectedPath);
        error.Message.Should().Contain(exceptionMessage);
        await _provider.DidNotReceive().ReadTemplateAsync(NestedTemplatePath, Arg.Any<CancellationToken>());
        _fileSystem.DidNotReceive().FileExists(DestinationOf(NestedTemplatePath));
        AssertNoWritesOrDirectories();
    }

    [Theory]
    [MemberData(nameof(ModesAndLocations))]
    public async Task An_OperationCanceledException_thrown_by_a_reparse_probe_propagates_unmapped(string mode, string location)
    {
        _fileSystem.IsReparsePoint(PathAt(location)).Returns(_ => throw new OperationCanceledException("reparse probe cancelled"));

        var act = () => InvokeFailureAsync(mode, [ClaudeTemplatePath, NestedTemplatePath]);

        await act.Should().ThrowAsync<OperationCanceledException>().WithMessage("reparse probe cancelled");
        await _provider.DidNotReceive().ReadTemplateAsync(NestedTemplatePath, Arg.Any<CancellationToken>());
        AssertNoWritesOrDirectories();
    }

    // ---------------------------------------------------------------- Phase B write mode per mode

    [Theory]
    [MemberData(nameof(Modes))]
    public async Task Phase_B_writes_through_the_four_argument_overload_with_overwrite_only_for_pre_existing_files_in_force_mode(string mode)
    {
        if (mode != StrictMode)
        {
            _fileSystem.FileExists(DestinationOf(AgentsTemplatePath)).Returns(true);
        }

        var succeeded = await InvokeSucceedsAsync(mode, [ClaudeTemplatePath, AgentsTemplatePath, NestedTemplatePath]);

        succeeded.Should().BeTrue();
        await _fileSystem.Received(1).WriteAllTextUtf8NoBomAsync(
            DestinationOf(ClaudeTemplatePath), $"rendered:raw:{ClaudeTemplatePath}", false, Arg.Any<CancellationToken>());
        await _fileSystem.Received(1).WriteAllTextUtf8NoBomAsync(
            DestinationOf(NestedTemplatePath), $"rendered:raw:{NestedTemplatePath}", false, Arg.Any<CancellationToken>());

        var expectedAgentsWrites = mode == SkipMode ? 0 : 1;
        var expectedAgentsOverwrite = mode == ForceMode;
        await _fileSystem.Received(expectedAgentsWrites).WriteAllTextUtf8NoBomAsync(
            DestinationOf(AgentsTemplatePath), $"rendered:raw:{AgentsTemplatePath}", expectedAgentsOverwrite, Arg.Any<CancellationToken>());
        await _fileSystem.DidNotReceive().WriteAllTextUtf8NoBomAsync(
            DestinationOf(AgentsTemplatePath), Arg.Any<string>(), !expectedAgentsOverwrite, Arg.Any<CancellationToken>());
        AssertLegacyWriteOverloadNeverReceived();
    }

    // ---------------------------------------------------------------- helpers

    private static TheoryData<string, string> Cross(string[] first, string[] second)
    {
        var data = new TheoryData<string, string>();
        foreach (var a in first)
        {
            foreach (var b in second)
            {
                data.Add(a, b);
            }
        }

        return data;
    }

    /// <summary>Returns the path at <paramref name="location"/> on the way from the root to <see cref="NestedTemplatePath"/>.</summary>
    private string PathAt(string location) => location switch
    {
        DestinationLocation => DestinationOf(NestedTemplatePath),
        NearestAncestorLocation => RootChild(".claude", "agents"),
        _ => RootChild(".claude"),
    };

    private string ArrangeReparsePoint(string location)
    {
        var path = PathAt(location);
        _fileSystem.IsReparsePoint(path).Returns(true);
        return path;
    }

    private async Task<DomainError> InvokeFailureAsync(string mode, string[] paths, string? targetDirectory = null)
    {
        if (mode == StrictMode)
        {
            var strict = await CreateSut().MaterializeAsync(
                paths, ContextFor(ProjectType.Api), targetDirectory ?? _root, CancellationToken.None);
            strict.IsFailure.Should().BeTrue();
            return strict.Error;
        }

        var incremental = await InvokeIncrementalAsync(mode, paths, targetDirectory);
        incremental.IsFailure.Should().BeTrue();
        return incremental.Error;
    }

    private async Task<bool> InvokeSucceedsAsync(string mode, string[] paths, string? targetDirectory = null)
    {
        if (mode == StrictMode)
        {
            var strict = await CreateSut().MaterializeAsync(
                paths, ContextFor(ProjectType.Api), targetDirectory ?? _root, CancellationToken.None);
            return strict.IsSuccess;
        }

        var incremental = await InvokeIncrementalAsync(mode, paths, targetDirectory);
        return incremental.IsSuccess;
    }

    private Task<Result<TemplateMaterializationResult>> InvokeIncrementalAsync(
        string mode, string[] paths, string? targetDirectory = null) =>
        CreateSut().MaterializeMissingAsync(
            paths, ContextFor(ProjectType.Api), targetDirectory ?? _root, forceOverwrite: mode == ForceMode, CancellationToken.None);

    private TemplateMaterializer CreateSut() => new(_provider, _renderer, _fileSystem);

    private string NormalizedRoot() => Path.GetFullPath(_root);

    private List<string> RootAndAncestors()
    {
        var paths = new List<string>();
        for (var path = NormalizedRoot(); path is not null; path = Path.GetDirectoryName(path))
        {
            paths.Add(path);
        }

        return paths;
    }

    private string RootChild(params string[] segments) =>
        Path.GetFullPath(Path.Combine(new[] { _root }.Concat(segments).ToArray()));

    private string DestinationOf(string relativePath) => Path.GetFullPath(Path.Combine(_root, relativePath));

    private List<string> ReparseProbes() =>
        _fileSystem.ReceivedCalls()
            .Where(call => call.GetMethodInfo().Name == nameof(IFileSystem.IsReparsePoint))
            .Select(call => (string)call.GetArguments()[0]!)
            .ToList();

    private static Exception CreateException(string kind, string message) => kind switch
    {
        nameof(IOException) => new IOException(message),
        _ => new UnauthorizedAccessException(message),
    };

    private static void AssertReparsePointNotAllowed(DomainError error, string offendingPath, string relativePath)
    {
        error.Code.Should().Be(TemplateMaterializer.ReparsePointNotAllowed);
        error.Message.Should().Contain(offendingPath);
        error.Message.Should().Contain(relativePath);
    }

    private void AssertNoWritesOrDirectories()
    {
        _fileSystem.DidNotReceiveWithAnyArgs().CreateDirectory(default!);
        _ = _fileSystem.DidNotReceiveWithAnyArgs().WriteAllTextUtf8NoBomAsync(default!, default!, default(bool), default);
        AssertLegacyWriteOverloadNeverReceived();
    }

    /// <summary>The 3-argument overload overwrites by default and follows no CreateNew contract, so it must never be used.</summary>
    private void AssertLegacyWriteOverloadNeverReceived() =>
        _ = _fileSystem.DidNotReceiveWithAnyArgs().WriteAllTextUtf8NoBomAsync(default!, default!, default(CancellationToken));

    private static TemplateRenderContext ContextFor(ProjectType projectType) =>
        new(RepositoryName.Create(RepoNameValue).Value, TemplateManifest.For(projectType));
}
