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
/// Specifies the incremental mode of <see cref="TemplateMaterializer"/> (Epic #43 FR-1, FR-2.1–2.3, FR-3, FR-5;
/// Sub-Issue #52): <c>MaterializeMissingAsync</c> argument guards, cancellation ordering, target-directory validation,
/// a zero-write Phase A that skips existing files without reading or rendering them, the 0-missing-files
/// short-circuit, <c>WriteFailed</c> mapping in Phase B, and read-only, ordered, disjoint result lists — all over
/// NSubstitute ports.
/// </summary>
public class TemplateMaterializerIncrementalTests
{
    private const string RepoNameValue = "incremental-repo";
    private const string ClaudeTemplatePath = "CLAUDE.md";
    private const string AgentsTemplatePath = "AGENTS.md";
    private const string DocsTemplatePath = "docs/guide.md";
    private const string AgentTemplatePath = ".claude/agents/reviewer.md";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "cas-incremental-tests", Guid.NewGuid().ToString("N"));
    private readonly ITemplateResourceProvider _provider = Substitute.For<ITemplateResourceProvider>();
    private readonly ITemplateRenderer _renderer = Substitute.For<ITemplateRenderer>();
    private readonly IFileSystem _fileSystem = Substitute.For<IFileSystem>();

    public TemplateMaterializerIncrementalTests()
    {
        // Default port behaviour: every template reads as "raw:<path>", rendering prefixes "rendered:", nothing exists.
        _provider.ReadTemplateAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult(Result<string>.Success($"raw:{call.ArgAt<string>(0)}")));
        _renderer.Render(Arg.Any<string>(), Arg.Any<TemplateRenderContext>())
            .Returns(call => $"rendered:{call.ArgAt<string>(0)}");
        _fileSystem.FileExists(Arg.Any<string>()).Returns(false);
    }

    public static TheoryData<string?> BlankTargetDirectories() => new()
    {
        null,
        "",
        "   ",
    };

    public static TheoryData<string?> AnyTargetDirectories() => new()
    {
        null,
        "",
        "   ",
        "a\0b",
        Path.Combine(Path.GetTempPath(), "cas-incremental-tests", "pre-cancelled"),
    };

    public static TheoryData<string> UnsafeRelativePaths() => new()
    {
        "../x",
        "docs\\guide.md",
    };

    public static TheoryData<string> PhaseBExceptionKinds() => new()
    {
        nameof(IOException),
        nameof(UnauthorizedAccessException),
    };

    // ---------------------------------------------------------------- contract

    [Fact]
    public void TemplateMaterializer_implements_both_ITemplateMaterializer_and_IIncrementalTemplateMaterializer()
    {
        var sut = CreateSut();

        sut.Should().BeAssignableTo<ITemplateMaterializer>();
        sut.Should().BeAssignableTo<IIncrementalTemplateMaterializer>();
    }

    // ---------------------------------------------------------------- argument null guards

    [Fact]
    public async Task MaterializeMissingAsync_throws_ArgumentNullException_when_manifest_is_null()
    {
        var act = () => CreateSut().MaterializeMissingAsync((TemplateManifest)null!, ContextFor(ProjectType.Api), _root);

        await act.Should().ThrowAsync<ArgumentNullException>().WithParameterName("manifest");
        AssertNoPortCalls();
    }

    [Fact]
    public async Task MaterializeMissingAsync_throws_ArgumentNullException_when_context_is_null()
    {
        var act = () => CreateSut().MaterializeMissingAsync(TemplateManifest.For(ProjectType.Api), null!, _root);

        await act.Should().ThrowAsync<ArgumentNullException>().WithParameterName("context");
        AssertNoPortCalls();
    }

    [Fact]
    public async Task MaterializeMissingAsync_seam_throws_ArgumentNullException_when_context_is_null()
    {
        var act = () => CreateSut().MaterializeMissingAsync(
            new[] { ClaudeTemplatePath }, null!, _root, CancellationToken.None);

        await act.Should().ThrowAsync<ArgumentNullException>().WithParameterName("context");
        AssertNoPortCalls();
    }

    // ---------------------------------------------------------------- cancellation

    [Theory]
    [MemberData(nameof(AnyTargetDirectories))]
    public async Task MaterializeMissingAsync_throws_OperationCanceledException_for_a_pre_cancelled_token_before_validating_the_target_directory(
        string? targetDirectory)
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var act = () => CreateSut().MaterializeMissingAsync(
            TemplateManifest.For(ProjectType.Api), ContextFor(ProjectType.Api), targetDirectory!, cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        AssertNoPortCalls();
    }

    [Fact]
    public async Task MaterializeMissingAsync_throws_OperationCanceledException_when_cancelled_during_Phase_A()
    {
        using var cts = new CancellationTokenSource();
        _provider.ReadTemplateAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                cts.Cancel();
                return Task.FromResult(Result<string>.Success($"raw:{call.ArgAt<string>(0)}"));
            });

        var act = () => CreateSut().MaterializeMissingAsync(
            new[] { ClaudeTemplatePath, AgentsTemplatePath }, ContextFor(ProjectType.Api), _root, cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        await _provider.ReceivedWithAnyArgs(1).ReadTemplateAsync(default!, default);
        AssertNoWritesOrDirectories();
    }

    [Fact]
    public async Task MaterializeMissingAsync_throws_OperationCanceledException_when_cancelled_in_Phase_B_before_the_second_write()
    {
        using var cts = new CancellationTokenSource();
        _fileSystem.WriteAllTextUtf8NoBomAsync(Arg.Any<string>(), Arg.Any<string>(), false, Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                cts.Cancel();
                return Task.CompletedTask;
            });

        var act = () => CreateSut().MaterializeMissingAsync(
            new[] { ClaudeTemplatePath, AgentsTemplatePath }, ContextFor(ProjectType.Api), _root, cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        Writes().Should().ContainSingle().Which.Path.Should().Be(DestinationOf(ClaudeTemplatePath));
        _fileSystem.ReceivedWithAnyArgs(1).CreateDirectory(default!);
    }

    [Fact]
    public async Task MaterializeMissingAsync_propagates_a_cancelled_write_task_instead_of_mapping_it_to_WriteFailed()
    {
        _fileSystem.WriteAllTextUtf8NoBomAsync(Arg.Any<string>(), Arg.Any<string>(), false, Arg.Any<CancellationToken>())
            .Returns(Task.FromCanceled(new CancellationToken(canceled: true)));

        var act = () => CreateSut().MaterializeMissingAsync(
            new[] { ClaudeTemplatePath, AgentsTemplatePath }, ContextFor(ProjectType.Api), _root, CancellationToken.None);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task MaterializeMissingAsync_passes_the_cancellation_token_to_the_provider_and_the_file_system()
    {
        using var cts = new CancellationTokenSource();
        var manifest = TemplateManifest.For(ProjectType.Api);

        var result = await CreateSut().MaterializeMissingAsync(manifest, ContextFor(ProjectType.Api), _root, cts.Token);

        result.IsSuccess.Should().BeTrue();
        await _provider.Received(manifest.Files.Count).ReadTemplateAsync(Arg.Any<string>(), cts.Token);
        await _fileSystem.Received(manifest.Files.Count)
            .WriteAllTextUtf8NoBomAsync(Arg.Any<string>(), Arg.Any<string>(), false, cts.Token);
        AssertLegacyWriteOverloadNeverReceived();
    }

    // ---------------------------------------------------------------- target directory validation

    [Theory]
    [MemberData(nameof(BlankTargetDirectories))]
    public async Task MaterializeMissingAsync_fails_with_TargetDirectoryRequired_for_a_blank_target_directory(string? targetDirectory)
    {
        var result = await CreateSut().MaterializeMissingAsync(
            TemplateManifest.For(ProjectType.Api), ContextFor(ProjectType.Api), targetDirectory!);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("TemplateMaterializer.TargetDirectoryRequired");
        AssertNoPortCalls();
    }

    [Fact]
    public async Task MaterializeMissingAsync_fails_with_InvalidTargetDirectory_when_the_target_directory_cannot_be_normalized()
    {
        var result = await CreateSut().MaterializeMissingAsync(
            TemplateManifest.For(ProjectType.Api), ContextFor(ProjectType.Api), "a\0b");

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("TemplateMaterializer.InvalidTargetDirectory");
        AssertNoPortCalls();
    }

    [Fact]
    public async Task MaterializeMissingAsync_fails_with_InvalidTargetDirectory_naming_the_root_when_the_target_root_is_an_existing_file()
    {
        var normalizedRoot = Path.GetFullPath(_root);
        _fileSystem.FileExists(normalizedRoot).Returns(true);

        var result = await CreateSut().MaterializeMissingAsync(
            TemplateManifest.For(ProjectType.Api), ContextFor(ProjectType.Api), _root);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("TemplateMaterializer.InvalidTargetDirectory");
        result.Error.Message.Should().Contain(normalizedRoot);
        AssertNoWritesOrDirectories();
        await _provider.DidNotReceiveWithAnyArgs().ReadTemplateAsync(default!, default);
        _renderer.DidNotReceiveWithAnyArgs().Render(default!, default!);
    }

    // ---------------------------------------------------------------- Phase A: path containment

    [Theory]
    [MemberData(nameof(UnsafeRelativePaths))]
    public async Task MaterializeMissingAsync_fails_with_UnsafeTemplatePath_and_writes_nothing_even_after_earlier_valid_missing_paths(
        string unsafePath)
    {
        var result = await CreateSut().MaterializeMissingAsync(
            new[] { ClaudeTemplatePath, AgentsTemplatePath, unsafePath },
            ContextFor(ProjectType.Api),
            _root,
            CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("TemplateMaterializer.UnsafeTemplatePath");
        result.Error.Message.Should().Contain(unsafePath);
        AssertNoWritesOrDirectories();
        await _provider.DidNotReceive().ReadTemplateAsync(unsafePath, Arg.Any<CancellationToken>());
    }

    // ---------------------------------------------------------------- Phase A: duplicate destinations

    [Fact]
    public async Task MaterializeMissingAsync_fails_with_DuplicateDestination_for_a_case_only_collision_and_writes_nothing()
    {
        var result = await CreateSut().MaterializeMissingAsync(
            new[] { ClaudeTemplatePath, "claude.md" },
            ContextFor(ProjectType.Api),
            _root,
            CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("TemplateMaterializer.DuplicateDestination");
        result.Error.Message.Should().Match(message =>
            message.Contains("claude.md", StringComparison.Ordinal)
            || message.Contains(DestinationOf("claude.md"), StringComparison.Ordinal));
        AssertNoWritesOrDirectories();
    }

    [Fact]
    public async Task MaterializeMissingAsync_fails_with_DuplicateDestination_before_probing_the_duplicate_even_when_the_first_path_exists()
    {
        _fileSystem.FileExists(DestinationOf(ClaudeTemplatePath)).Returns(true);

        var result = await CreateSut().MaterializeMissingAsync(
            new[] { ClaudeTemplatePath, "claude.md" },
            ContextFor(ProjectType.Api),
            _root,
            CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("TemplateMaterializer.DuplicateDestination");
        _fileSystem.Received(1).FileExists(DestinationOf(ClaudeTemplatePath));
        _fileSystem.DidNotReceive().FileExists(DestinationOf("claude.md"));
        await _provider.DidNotReceiveWithAnyArgs().ReadTemplateAsync(default!, default);
        AssertNoWritesOrDirectories();
    }

    // ---------------------------------------------------------------- Phase A: provider failure

    [Fact]
    public async Task MaterializeMissingAsync_returns_the_provider_error_unchanged_for_a_later_missing_file_and_writes_nothing()
    {
        var error = new DomainError("TemplateResource.NotFound", $"Template '{DocsTemplatePath}' was not found.");
        _fileSystem.FileExists(DestinationOf(ClaudeTemplatePath)).Returns(true);
        _provider.ReadTemplateAsync(DocsTemplatePath, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(Result<string>.Failure(error)));

        var result = await CreateSut().MaterializeMissingAsync(
            new[] { ClaudeTemplatePath, AgentsTemplatePath, DocsTemplatePath },
            ContextFor(ProjectType.Api),
            _root,
            CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Should().BeSameAs(error);
        await _provider.Received(1).ReadTemplateAsync(AgentsTemplatePath, Arg.Any<CancellationToken>());
        await _provider.DidNotReceive().ReadTemplateAsync(ClaudeTemplatePath, Arg.Any<CancellationToken>());
        AssertNoWritesOrDirectories();
    }

    // ---------------------------------------------------------------- skip existing & short-circuits

    [Fact]
    public async Task MaterializeMissingAsync_skips_every_file_and_touches_no_write_port_when_all_manifest_files_exist()
    {
        var manifest = TemplateManifest.For(ProjectType.Api);
        foreach (var file in manifest.Files)
        {
            _fileSystem.FileExists(DestinationOf(file)).Returns(true);
        }

        var result = await CreateSut().MaterializeMissingAsync(manifest, ContextFor(ProjectType.Api), _root);

        result.IsSuccess.Should().BeTrue();
        result.Value.WrittenFiles.Should().BeEmpty();
        result.Value.SkippedFiles.Should().Equal(manifest.Files.Select(DestinationOf));
        await _provider.DidNotReceiveWithAnyArgs().ReadTemplateAsync(default!, default);
        _renderer.DidNotReceiveWithAnyArgs().Render(default!, default!);
        AssertNoWritesOrDirectories();
    }

    [Fact]
    public async Task MaterializeMissingAsync_succeeds_with_empty_lists_and_writes_nothing_for_an_empty_path_list()
    {
        var result = await CreateSut().MaterializeMissingAsync(
            Array.Empty<string>(), ContextFor(ProjectType.Api), _root, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.WrittenFiles.Should().BeEmpty();
        result.Value.SkippedFiles.Should().BeEmpty();
        await _provider.DidNotReceiveWithAnyArgs().ReadTemplateAsync(default!, default);
        AssertNoWritesOrDirectories();
    }

    [Fact]
    public async Task MaterializeMissingAsync_reads_renders_and_writes_only_missing_files_after_every_Phase_A_read()
    {
        var context = ContextFor(ProjectType.Api);
        _fileSystem.FileExists(DestinationOf(ClaudeTemplatePath)).Returns(true);
        _fileSystem.FileExists(DestinationOf(AgentTemplatePath)).Returns(true);

        var result = await CreateSut().MaterializeMissingAsync(
            new[] { ClaudeTemplatePath, DocsTemplatePath, AgentTemplatePath, AgentsTemplatePath },
            context,
            _root,
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.WrittenFiles.Should().Equal(DestinationOf(DocsTemplatePath), DestinationOf(AgentsTemplatePath));
        result.Value.SkippedFiles.Should().Equal(DestinationOf(ClaudeTemplatePath), DestinationOf(AgentTemplatePath));

        Received.InOrder(() =>
        {
            _ = _provider.ReadTemplateAsync(DocsTemplatePath, Arg.Any<CancellationToken>());
            _ = _provider.ReadTemplateAsync(AgentsTemplatePath, Arg.Any<CancellationToken>());
            _fileSystem.CreateDirectory(ParentOf(DocsTemplatePath));
            _ = _fileSystem.WriteAllTextUtf8NoBomAsync(DestinationOf(DocsTemplatePath), Arg.Any<string>(), false, Arg.Any<CancellationToken>());
            _fileSystem.CreateDirectory(ParentOf(AgentsTemplatePath));
            _ = _fileSystem.WriteAllTextUtf8NoBomAsync(DestinationOf(AgentsTemplatePath), Arg.Any<string>(), false, Arg.Any<CancellationToken>());
        });

        _renderer.Received(1).Render($"raw:{DocsTemplatePath}", context);
        _renderer.Received(1).Render($"raw:{AgentsTemplatePath}", context);
        _renderer.ReceivedWithAnyArgs(2).Render(default!, default!);
        Writes().Should().Equal(
            (DestinationOf(DocsTemplatePath), $"rendered:raw:{DocsTemplatePath}"),
            (DestinationOf(AgentsTemplatePath), $"rendered:raw:{AgentsTemplatePath}"));

        foreach (var skipped in new[] { ClaudeTemplatePath, AgentTemplatePath })
        {
            await _provider.DidNotReceive().ReadTemplateAsync(skipped, Arg.Any<CancellationToken>());
            _renderer.DidNotReceive().Render($"raw:{skipped}", Arg.Any<TemplateRenderContext>());
            await _fileSystem.DidNotReceive()
                .WriteAllTextUtf8NoBomAsync(DestinationOf(skipped), Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<CancellationToken>());
        }

        _fileSystem.DidNotReceive().CreateDirectory(ParentOf(AgentTemplatePath));
        await _fileSystem.DidNotReceive()
            .WriteAllTextUtf8NoBomAsync(Arg.Any<string>(), Arg.Any<string>(), true, Arg.Any<CancellationToken>());
        AssertLegacyWriteOverloadNeverReceived();
    }

    [Fact]
    public async Task MaterializeMissingAsync_partitions_a_partially_existing_manifest_into_written_and_skipped_files_in_manifest_order()
    {
        var manifest = TemplateManifest.For(ProjectType.Console);
        var existing = manifest.Files.Where((_, index) => index % 3 == 0).ToList();
        foreach (var file in existing)
        {
            _fileSystem.FileExists(DestinationOf(file)).Returns(true);
        }

        var result = await CreateSut().MaterializeMissingAsync(manifest, ContextFor(ProjectType.Console), _root);

        result.IsSuccess.Should().BeTrue();
        var missing = manifest.Files.Except(existing).ToList();
        result.Value.SkippedFiles.Should().Equal(existing.Select(DestinationOf));
        result.Value.WrittenFiles.Should().Equal(missing.Select(DestinationOf));
        Writes().Select(write => write.Path).Should().Equal(missing.Select(DestinationOf));
        await _provider.ReceivedWithAnyArgs(missing.Count).ReadTemplateAsync(default!, default);
        foreach (var file in missing)
        {
            await _fileSystem.Received(1)
                .WriteAllTextUtf8NoBomAsync(DestinationOf(file), Arg.Any<string>(), false, Arg.Any<CancellationToken>());
        }

        await _fileSystem.DidNotReceive()
            .WriteAllTextUtf8NoBomAsync(Arg.Any<string>(), Arg.Any<string>(), true, Arg.Any<CancellationToken>());
        AssertLegacyWriteOverloadNeverReceived();
    }

    // ---------------------------------------------------------------- Phase B: write failures

    [Theory]
    [MemberData(nameof(PhaseBExceptionKinds))]
    public async Task MaterializeMissingAsync_fails_with_WriteFailed_when_CreateDirectory_throws_and_writes_no_later_file(string kind)
    {
        var failingParent = ParentOf("b/two.md");
        _fileSystem.When(fs => fs.CreateDirectory(failingParent)).Do(_ => throw CreateException(kind, "mkdir refused"));

        var result = await MaterializeThreeMissingFilesAsync();

        AssertWriteFailed(result, DestinationOf("b/two.md"), "mkdir refused");
        Writes().Select(write => write.Path).Should().Equal(DestinationOf("a/one.md"));
    }

    [Theory]
    [MemberData(nameof(PhaseBExceptionKinds))]
    public async Task MaterializeMissingAsync_fails_with_WriteFailed_when_a_write_throws_synchronously_and_writes_no_later_file(string kind)
    {
        var failingDestination = DestinationOf("b/two.md");
        _fileSystem.WriteAllTextUtf8NoBomAsync(failingDestination, Arg.Any<string>(), false, Arg.Any<CancellationToken>())
            .Returns<Task>(_ => throw CreateException(kind, "sync write refused"));

        var result = await MaterializeThreeMissingFilesAsync();

        AssertWriteFailed(result, failingDestination, "sync write refused");
        Writes().Select(write => write.Path).Should().Equal(DestinationOf("a/one.md"), failingDestination);
    }

    [Theory]
    [MemberData(nameof(PhaseBExceptionKinds))]
    public async Task MaterializeMissingAsync_fails_with_WriteFailed_when_a_write_returns_a_faulted_task_and_writes_no_later_file(string kind)
    {
        var failingDestination = DestinationOf("b/two.md");
        _fileSystem.WriteAllTextUtf8NoBomAsync(failingDestination, Arg.Any<string>(), false, Arg.Any<CancellationToken>())
            .Returns(Task.FromException(CreateException(kind, "async write refused")));

        var result = await MaterializeThreeMissingFilesAsync();

        AssertWriteFailed(result, failingDestination, "async write refused");
        Writes().Select(write => write.Path).Should().Equal(DestinationOf("a/one.md"), failingDestination);
    }

    // ---------------------------------------------------------------- result invariants

    [Fact]
    public async Task MaterializeMissingAsync_returns_read_only_disjoint_lists_of_normalized_full_paths_whose_counts_sum_to_the_input()
    {
        var paths = new[] { ClaudeTemplatePath, DocsTemplatePath, AgentTemplatePath, AgentsTemplatePath };
        _fileSystem.FileExists(DestinationOf(DocsTemplatePath)).Returns(true);
        _fileSystem.FileExists(DestinationOf(AgentsTemplatePath)).Returns(true);
        var unnormalizedRoot = Path.Combine(_root, "nested", "..");

        var result = await CreateSut().MaterializeMissingAsync(
            paths, ContextFor(ProjectType.Api), unnormalizedRoot, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var written = result.Value.WrittenFiles;
        var skipped = result.Value.SkippedFiles;
        written.Should().Equal(DestinationOf(ClaudeTemplatePath), DestinationOf(AgentTemplatePath));
        skipped.Should().Equal(DestinationOf(DocsTemplatePath), DestinationOf(AgentsTemplatePath));
        written.Should().NotIntersectWith(skipped);
        (written.Count + skipped.Count).Should().Be(paths.Length);
        written.Concat(skipped).Should().OnlyContain(path => Path.IsPathFullyQualified(path) && path == Path.GetFullPath(path));

        AssertReadOnly(written);
        AssertReadOnly(skipped);
    }

    [Fact]
    public async Task MaterializeMissingAsync_returns_read_only_lists_when_nothing_is_written()
    {
        _fileSystem.FileExists(DestinationOf(ClaudeTemplatePath)).Returns(true);

        var result = await CreateSut().MaterializeMissingAsync(
            new[] { ClaudeTemplatePath }, ContextFor(ProjectType.Api), _root, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        AssertReadOnly(result.Value.WrittenFiles);
        AssertReadOnly(result.Value.SkippedFiles);
    }

    [Fact]
    public async Task MaterializeMissingAsync_writes_every_manifest_file_in_order_for_an_empty_target()
    {
        var manifest = TemplateManifest.For(ProjectType.WebApp);
        var expected = manifest.Files.Select(DestinationOf).ToList();

        var result = await CreateSut().MaterializeMissingAsync(manifest, ContextFor(ProjectType.WebApp), _root);

        result.IsSuccess.Should().BeTrue();
        result.Value.WrittenFiles.Should().Equal(expected);
        result.Value.SkippedFiles.Should().BeEmpty();
        Writes().Should().Equal(manifest.Files.Select(file => (DestinationOf(file), $"rendered:raw:{file}")));
    }

    // ---------------------------------------------------------------- Phase A: destination is a directory (#53)

    [Fact]
    public async Task MaterializeMissingAsync_fails_with_TargetPathIsDirectory_and_writes_nothing_even_after_earlier_missing_files_were_rendered()
    {
        var context = ContextFor(ProjectType.Api);
        var blockedDestination = DestinationOf(DocsTemplatePath);
        _fileSystem.DirectoryExists(blockedDestination).Returns(true);

        var result = await CreateSut().MaterializeMissingAsync(
            new[] { ClaudeTemplatePath, AgentsTemplatePath, DocsTemplatePath },
            context,
            _root,
            CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("TemplateMaterializer.TargetPathIsDirectory");
        result.Error.Message.Should().Contain(blockedDestination);
        result.Error.Message.Should().Contain(DocsTemplatePath);
        _renderer.Received(1).Render($"raw:{ClaudeTemplatePath}", context);
        _renderer.Received(1).Render($"raw:{AgentsTemplatePath}", context);
        await _provider.DidNotReceive().ReadTemplateAsync(DocsTemplatePath, Arg.Any<CancellationToken>());
        AssertNoWritesOrDirectories();
    }

    [Fact]
    public async Task MaterializeMissingAsync_does_not_probe_DirectoryExists_or_ancestors_for_an_existing_file_but_does_for_a_missing_one()
    {
        const string existingNested = "a/b/c.md";
        const string missingNested = "x/y.md";
        _fileSystem.FileExists(DestinationOf(existingNested)).Returns(true);

        var result = await CreateSut().MaterializeMissingAsync(
            new[] { existingNested, missingNested }, ContextFor(ProjectType.Api), _root, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.SkippedFiles.Should().Equal(DestinationOf(existingNested));
        result.Value.WrittenFiles.Should().Equal(DestinationOf(missingNested));
        _fileSystem.DidNotReceive().DirectoryExists(DestinationOf(existingNested));
        _fileSystem.DidNotReceive().FileExists(RootChild("a", "b"));
        _fileSystem.DidNotReceive().FileExists(RootChild("a"));
        _fileSystem.Received(1).DirectoryExists(DestinationOf(missingNested));
        _fileSystem.Received(1).FileExists(RootChild("x"));
    }

    // ---------------------------------------------------------------- Phase A: ancestor is a file (#53)

    [Theory]
    [InlineData("a")]
    [InlineData("a/b")]
    public async Task MaterializeMissingAsync_fails_with_AncestorPathIsFile_naming_the_blocking_ancestor_and_writes_nothing(
        string blockingRelative)
    {
        const string nested = "a/b/c.md";
        var blockingPath = DestinationOf(blockingRelative);
        _fileSystem.FileExists(blockingPath).Returns(true);

        var result = await CreateSut().MaterializeMissingAsync(
            new[] { ClaudeTemplatePath, nested }, ContextFor(ProjectType.Api), _root, CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("TemplateMaterializer.AncestorPathIsFile");
        result.Error.Message.Should().Contain(blockingPath);
        result.Error.Message.Should().Contain(nested);
        await _provider.DidNotReceive().ReadTemplateAsync(nested, Arg.Any<CancellationToken>());
        _fileSystem.Received(1).FileExists(NormalizedRoot());
        AssertNoWritesOrDirectories();
    }

    [Fact]
    public async Task MaterializeMissingAsync_walks_ancestors_of_a_nested_missing_file_up_to_but_excluding_the_root()
    {
        const string nested = "a/b/c.md";
        var root = NormalizedRoot();

        var result = await CreateSut().MaterializeMissingAsync(
            new[] { nested }, ContextFor(ProjectType.Api), _root, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        FileExistsProbes().Should().Equal(root, DestinationOf(nested), RootChild("a", "b"), RootChild("a"));
        _fileSystem.Received(1).FileExists(root);
        _fileSystem.DidNotReceive().FileExists(Path.GetDirectoryName(root)!);
        _fileSystem.Received(1).DirectoryExists(DestinationOf(nested));
    }

    [Fact]
    public async Task MaterializeMissingAsync_performs_no_ancestor_probe_for_a_top_level_missing_file()
    {
        var result = await CreateSut().MaterializeMissingAsync(
            new[] { ClaudeTemplatePath }, ContextFor(ProjectType.Api), _root, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        FileExistsProbes().Should().Equal(NormalizedRoot(), DestinationOf(ClaudeTemplatePath));
        _fileSystem.Received(1).DirectoryExists(DestinationOf(ClaudeTemplatePath));
    }

    // ---------------------------------------------------------------- Phase A: probe exception translation (#53)

    public static TheoryData<string, string> ProbeFailureCases()
    {
        var data = new TheoryData<string, string>();
        foreach (var probe in new[] { RootProbe, DestinationProbe, DirectoryProbe, AncestorProbe })
        {
            foreach (var kind in new[] { nameof(IOException), nameof(UnauthorizedAccessException) })
            {
                data.Add(probe, kind);
            }
        }

        return data;
    }

    public static TheoryData<string> ProbeKinds() => new()
    {
        RootProbe,
        DestinationProbe,
        DirectoryProbe,
        AncestorProbe,
    };

    [Theory]
    [MemberData(nameof(ProbeFailureCases))]
    public async Task MaterializeMissingAsync_maps_a_probe_exception_to_FileSystemAccessFailed_naming_the_inspected_path_and_message(
        string probe, string kind)
    {
        const string exceptionMessage = "probe refused";
        var inspectedPath = ArrangeProbeThrows(probe, () => CreateException(kind, exceptionMessage));

        var result = await CreateSut().MaterializeMissingAsync(
            new[] { ClaudeTemplatePath, ProbeNestedPath }, ContextFor(ProjectType.Api), _root, CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("TemplateMaterializer.FileSystemAccessFailed");
        result.Error.Message.Should().Contain(inspectedPath);
        result.Error.Message.Should().Contain(exceptionMessage);
        var expectedReads = probe == RootProbe ? 0 : 1;
        await _provider.ReceivedWithAnyArgs(expectedReads).ReadTemplateAsync(default!, default);
        await _provider.DidNotReceive().ReadTemplateAsync(ProbeNestedPath, Arg.Any<CancellationToken>());
        AssertNoWritesOrDirectories();
    }

    [Theory]
    [MemberData(nameof(ProbeKinds))]
    public async Task MaterializeMissingAsync_propagates_an_OperationCanceledException_thrown_by_a_probe_unmapped(string probe)
    {
        ArrangeProbeThrows(probe, () => new OperationCanceledException("probe cancelled"));

        var act = () => CreateSut().MaterializeMissingAsync(
            new[] { ClaudeTemplatePath, ProbeNestedPath }, ContextFor(ProjectType.Api), _root, CancellationToken.None);

        await act.Should().ThrowAsync<OperationCanceledException>().WithMessage("probe cancelled");
        await _provider.DidNotReceive().ReadTemplateAsync(ProbeNestedPath, Arg.Any<CancellationToken>());
        AssertNoWritesOrDirectories();
    }

    // ---------------------------------------------------------------- helpers

    private const string RootProbe = "root FileExists";
    private const string DestinationProbe = "destination FileExists";
    private const string DirectoryProbe = "destination DirectoryExists";
    private const string AncestorProbe = "ancestor FileExists";
    private const string ProbeNestedPath = "a/b/c.md";

    /// <summary>
    /// Arranges the named Phase A probe to throw and returns the path it inspects. The ancestor case fails on
    /// <c>root/a</c>, so <c>root/a/b</c> must have been probed (returning false) first.
    /// </summary>
    private string ArrangeProbeThrows(string probe, Func<Exception> exceptionFactory)
    {
        switch (probe)
        {
            case RootProbe:
                _fileSystem.FileExists(NormalizedRoot()).Returns(_ => throw exceptionFactory());
                return NormalizedRoot();
            case DestinationProbe:
                _fileSystem.FileExists(DestinationOf(ProbeNestedPath)).Returns(_ => throw exceptionFactory());
                return DestinationOf(ProbeNestedPath);
            case DirectoryProbe:
                _fileSystem.DirectoryExists(DestinationOf(ProbeNestedPath)).Returns(_ => throw exceptionFactory());
                return DestinationOf(ProbeNestedPath);
            default:
                _fileSystem.FileExists(RootChild("a")).Returns(_ => throw exceptionFactory());
                return RootChild("a");
        }
    }

    private string NormalizedRoot() => Path.GetFullPath(_root);

    private string RootChild(params string[] segments) =>
        Path.GetFullPath(Path.Combine(new[] { _root }.Concat(segments).ToArray()));

    private List<string> FileExistsProbes() =>
        _fileSystem.ReceivedCalls()
            .Where(call => call.GetMethodInfo().Name == nameof(IFileSystem.FileExists))
            .Select(call => (string)call.GetArguments()[0]!)
            .ToList();

    private TemplateMaterializer CreateSut() => new(_provider, _renderer, _fileSystem);

    private Task<Result<TemplateMaterializationResult>> MaterializeThreeMissingFilesAsync() =>
        CreateSut().MaterializeMissingAsync(
            new[] { "a/one.md", "b/two.md", "c/three.md" },
            ContextFor(ProjectType.Api),
            _root,
            CancellationToken.None);

    private string DestinationOf(string relativePath) => Path.GetFullPath(Path.Combine(_root, relativePath));

    private string ParentOf(string relativePath) => Path.GetDirectoryName(DestinationOf(relativePath))!;

    private List<(string Path, string Content)> Writes() =>
        _fileSystem.ReceivedCalls()
            .Where(call => call.GetMethodInfo().Name == nameof(IFileSystem.WriteAllTextUtf8NoBomAsync))
            .Select(call => ((string)call.GetArguments()[0]!, (string)call.GetArguments()[1]!))
            .ToList();

    private static Exception CreateException(string kind, string message) => kind switch
    {
        nameof(IOException) => new IOException(message),
        _ => new UnauthorizedAccessException(message),
    };

    private void AssertNoWritesOrDirectories()
    {
        _fileSystem.DidNotReceiveWithAnyArgs().CreateDirectory(default!);
        _ = _fileSystem.DidNotReceiveWithAnyArgs().WriteAllTextUtf8NoBomAsync(default!, default!, default(bool), default);
        AssertLegacyWriteOverloadNeverReceived();
    }

    /// <summary>The 3-argument overload overwrites by default and follows no CreateNew contract, so it must never be used.</summary>
    private void AssertLegacyWriteOverloadNeverReceived() =>
        _ = _fileSystem.DidNotReceiveWithAnyArgs().WriteAllTextUtf8NoBomAsync(default!, default!, default(CancellationToken));

    private void AssertNoPortCalls()
    {
        _fileSystem.ReceivedCalls().Should().BeEmpty();
        _provider.ReceivedCalls().Should().BeEmpty();
        _renderer.ReceivedCalls().Should().BeEmpty();
    }

    private static void AssertWriteFailed(Result<TemplateMaterializationResult> result, string destination, string exceptionMessage)
    {
        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("TemplateMaterializer.WriteFailed");
        result.Error.Message.Should().Contain(destination);
        result.Error.Message.Should().Contain(exceptionMessage);
    }

    private static void AssertReadOnly(IReadOnlyList<string> list)
    {
        var asList = (IList<string>)list;
        asList.IsReadOnly.Should().BeTrue();
        ((Action)(() => asList.Add("extra"))).Should().Throw<NotSupportedException>();
        ((Action)(() => asList.Clear())).Should().Throw<NotSupportedException>();
        ((Action)(() => asList[0] = "replaced")).Should().Throw<NotSupportedException>();
        ((Action)(() => asList.RemoveAt(0))).Should().Throw<NotSupportedException>();
    }

    private static TemplateRenderContext ContextFor(ProjectType projectType) =>
        new(RepositoryName.Create(RepoNameValue).Value, TemplateManifest.For(projectType));
}
