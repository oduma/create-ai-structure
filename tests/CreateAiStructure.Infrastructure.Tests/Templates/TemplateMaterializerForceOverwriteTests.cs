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
/// Specifies the force-overwrite mode of <see cref="TemplateMaterializer"/> (Epic #75 FR-3, FR-4, AC-5, AC-6;
/// Sub-Issue #79): the 5-parameter <c>MaterializeMissingAsync</c> overload, parity of the 4-parameter overload with
/// <c>forceOverwrite: false</c>, overwriting existing files with subset semantics, a zero-write Phase A even when
/// earlier existing files were queued for overwrite, <c>WriteFailed</c> mapping in Phase B, cancellation propagation,
/// and genuinely read-only result lists — all over NSubstitute ports.
/// </summary>
public class TemplateMaterializerForceOverwriteTests
{
    private const string RepoNameValue = "force-overwrite-repo";
    private const string ClaudeTemplatePath = "CLAUDE.md";
    private const string AgentsTemplatePath = "AGENTS.md";
    private const string DocsTemplatePath = "docs/guide.md";
    private const string AgentTemplatePath = ".claude/agents/reviewer.md";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "cas-force-overwrite-tests", Guid.NewGuid().ToString("N"));
    private readonly ITemplateResourceProvider _provider = Substitute.For<ITemplateResourceProvider>();
    private readonly ITemplateRenderer _renderer = Substitute.For<ITemplateRenderer>();
    private readonly IFileSystem _fileSystem = Substitute.For<IFileSystem>();

    public TemplateMaterializerForceOverwriteTests()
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
        Path.Combine(Path.GetTempPath(), "cas-force-overwrite-tests", "pre-cancelled"),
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

    public static TheoryData<string> NonForcingCallModes() => new()
    {
        FourParameterMode,
        FiveParameterFalseMode,
    };

    // ---------------------------------------------------------------- argument null guards

    [Fact]
    public async Task MaterializeMissingAsync_with_force_overwrite_throws_ArgumentNullException_when_manifest_is_null()
    {
        var act = () => CreateSut().MaterializeMissingAsync(
            (TemplateManifest)null!, ContextFor(ProjectType.Api), _root, forceOverwrite: true);

        await act.Should().ThrowAsync<ArgumentNullException>().WithParameterName("manifest");
        AssertNoPortCalls();
    }

    [Fact]
    public async Task MaterializeMissingAsync_with_force_overwrite_throws_ArgumentNullException_when_context_is_null()
    {
        var act = () => CreateSut().MaterializeMissingAsync(
            TemplateManifest.For(ProjectType.Api), null!, _root, forceOverwrite: true);

        await act.Should().ThrowAsync<ArgumentNullException>().WithParameterName("context");
        AssertNoPortCalls();
    }

    [Fact]
    public async Task MaterializeMissingAsync_force_overwrite_seam_throws_ArgumentNullException_when_context_is_null()
    {
        var act = () => CreateSut().MaterializeMissingAsync(
            new[] { ClaudeTemplatePath }, null!, _root, forceOverwrite: true, CancellationToken.None);

        await act.Should().ThrowAsync<ArgumentNullException>().WithParameterName("context");
        AssertNoPortCalls();
    }

    // ---------------------------------------------------------------- cancellation

    [Theory]
    [MemberData(nameof(AnyTargetDirectories))]
    public async Task MaterializeMissingAsync_with_force_overwrite_throws_OperationCanceledException_for_a_pre_cancelled_token_before_validating_the_target_directory(
        string? targetDirectory)
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var act = () => CreateSut().MaterializeMissingAsync(
            TemplateManifest.For(ProjectType.Api), ContextFor(ProjectType.Api), targetDirectory!, forceOverwrite: true, cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        AssertNoPortCalls();
    }

    [Fact]
    public async Task MaterializeMissingAsync_with_force_overwrite_throws_OperationCanceledException_when_cancelled_during_Phase_A_after_queueing_an_overwrite()
    {
        using var cts = new CancellationTokenSource();
        _fileSystem.FileExists(DestinationOf(ClaudeTemplatePath)).Returns(true);
        _provider.ReadTemplateAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                cts.Cancel();
                return Task.FromResult(Result<string>.Success($"raw:{call.ArgAt<string>(0)}"));
            });

        var act = () => CreateSut().MaterializeMissingAsync(
            new[] { ClaudeTemplatePath, AgentsTemplatePath }, ContextFor(ProjectType.Api), _root, forceOverwrite: true, cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        await _provider.Received(1).ReadTemplateAsync(ClaudeTemplatePath, Arg.Any<CancellationToken>());
        await _provider.ReceivedWithAnyArgs(1).ReadTemplateAsync(default!, default);
        AssertNoWritesOrDirectories();
    }

    [Fact]
    public async Task MaterializeMissingAsync_with_force_overwrite_throws_OperationCanceledException_when_cancelled_in_Phase_B_before_the_second_overwrite()
    {
        using var cts = new CancellationTokenSource();
        _fileSystem.FileExists(DestinationOf(ClaudeTemplatePath)).Returns(true);
        _fileSystem.FileExists(DestinationOf(AgentsTemplatePath)).Returns(true);
        _fileSystem.WriteAllTextUtf8NoBomAsync(Arg.Any<string>(), Arg.Any<string>(), true, Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                cts.Cancel();
                return Task.CompletedTask;
            });

        var act = () => CreateSut().MaterializeMissingAsync(
            new[] { ClaudeTemplatePath, AgentsTemplatePath }, ContextFor(ProjectType.Api), _root, forceOverwrite: true, cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        Writes().Should().ContainSingle().Which.Path.Should().Be(DestinationOf(ClaudeTemplatePath));
        _fileSystem.ReceivedWithAnyArgs(1).CreateDirectory(default!);
    }

    [Fact]
    public async Task MaterializeMissingAsync_with_force_overwrite_propagates_a_cancelled_overwrite_task_instead_of_mapping_it_to_WriteFailed()
    {
        _fileSystem.FileExists(DestinationOf(ClaudeTemplatePath)).Returns(true);
        _fileSystem.WriteAllTextUtf8NoBomAsync(DestinationOf(ClaudeTemplatePath), Arg.Any<string>(), true, Arg.Any<CancellationToken>())
            .Returns(Task.FromCanceled(new CancellationToken(canceled: true)));

        var act = () => CreateSut().MaterializeMissingAsync(
            new[] { ClaudeTemplatePath, AgentsTemplatePath }, ContextFor(ProjectType.Api), _root, forceOverwrite: true, CancellationToken.None);

        await act.Should().ThrowAsync<OperationCanceledException>();
        Writes().Should().ContainSingle().Which.Path.Should().Be(DestinationOf(ClaudeTemplatePath));
    }

    [Fact]
    public async Task MaterializeMissingAsync_with_force_overwrite_passes_the_cancellation_token_to_the_provider_and_the_file_system()
    {
        using var cts = new CancellationTokenSource();
        var manifest = TemplateManifest.For(ProjectType.Api);
        _fileSystem.FileExists(DestinationOf(manifest.Files[0])).Returns(true);

        var result = await CreateSut().MaterializeMissingAsync(
            manifest, ContextFor(ProjectType.Api), _root, forceOverwrite: true, cts.Token);

        result.IsSuccess.Should().BeTrue();
        await _provider.Received(manifest.Files.Count).ReadTemplateAsync(Arg.Any<string>(), cts.Token);
        await _fileSystem.Received(1)
            .WriteAllTextUtf8NoBomAsync(DestinationOf(manifest.Files[0]), Arg.Any<string>(), true, cts.Token);
        await _fileSystem.Received(manifest.Files.Count - 1)
            .WriteAllTextUtf8NoBomAsync(Arg.Any<string>(), Arg.Any<string>(), false, cts.Token);
        AssertLegacyWriteOverloadNeverReceived();
    }

    // ---------------------------------------------------------------- target directory validation

    [Theory]
    [MemberData(nameof(BlankTargetDirectories))]
    public async Task MaterializeMissingAsync_with_force_overwrite_fails_with_TargetDirectoryRequired_for_a_blank_target_directory(
        string? targetDirectory)
    {
        var result = await CreateSut().MaterializeMissingAsync(
            TemplateManifest.For(ProjectType.Api), ContextFor(ProjectType.Api), targetDirectory!, forceOverwrite: true);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("TemplateMaterializer.TargetDirectoryRequired");
        AssertNoPortCalls();
    }

    [Fact]
    public async Task MaterializeMissingAsync_with_force_overwrite_fails_with_InvalidTargetDirectory_when_the_target_directory_cannot_be_normalized()
    {
        var result = await CreateSut().MaterializeMissingAsync(
            TemplateManifest.For(ProjectType.Api), ContextFor(ProjectType.Api), "a\0b", forceOverwrite: true);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("TemplateMaterializer.InvalidTargetDirectory");
        AssertNoPortCalls();
    }

    [Fact]
    public async Task MaterializeMissingAsync_with_force_overwrite_fails_with_InvalidTargetDirectory_naming_the_root_when_the_target_root_is_an_existing_file()
    {
        var normalizedRoot = NormalizedRoot();
        _fileSystem.FileExists(normalizedRoot).Returns(true);

        var result = await CreateSut().MaterializeMissingAsync(
            TemplateManifest.For(ProjectType.Api), ContextFor(ProjectType.Api), _root, forceOverwrite: true);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("TemplateMaterializer.InvalidTargetDirectory");
        result.Error.Message.Should().Contain(normalizedRoot);
        FileExistsProbes().Should().Equal(normalizedRoot);
        await _provider.DidNotReceiveWithAnyArgs().ReadTemplateAsync(default!, default);
        _renderer.DidNotReceiveWithAnyArgs().Render(default!, default!);
        AssertNoWritesOrDirectories();
    }

    // ---------------------------------------------------------------- Phase A atomicity with a queued overwrite

    [Theory]
    [MemberData(nameof(UnsafeRelativePaths))]
    public async Task MaterializeMissingAsync_with_force_overwrite_fails_with_UnsafeTemplatePath_and_writes_nothing_after_queueing_an_overwrite(
        string unsafePath)
    {
        _fileSystem.FileExists(DestinationOf(ClaudeTemplatePath)).Returns(true);

        var result = await CreateSut().MaterializeMissingAsync(
            new[] { ClaudeTemplatePath, AgentsTemplatePath, unsafePath },
            ContextFor(ProjectType.Api),
            _root,
            forceOverwrite: true,
            CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("TemplateMaterializer.UnsafeTemplatePath");
        result.Error.Message.Should().Contain(unsafePath);
        await _provider.Received(1).ReadTemplateAsync(ClaudeTemplatePath, Arg.Any<CancellationToken>());
        await _provider.DidNotReceive().ReadTemplateAsync(unsafePath, Arg.Any<CancellationToken>());
        AssertNoWritesOrDirectories();
    }

    [Fact]
    public async Task MaterializeMissingAsync_with_force_overwrite_fails_with_DuplicateDestination_for_a_case_only_collision_when_the_first_path_exists()
    {
        _fileSystem.FileExists(DestinationOf(ClaudeTemplatePath)).Returns(true);

        var result = await CreateSut().MaterializeMissingAsync(
            new[] { ClaudeTemplatePath, "claude.md" },
            ContextFor(ProjectType.Api),
            _root,
            forceOverwrite: true,
            CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("TemplateMaterializer.DuplicateDestination");
        result.Error.Message.Should().Contain("claude.md");
        _fileSystem.Received(1).FileExists(DestinationOf(ClaudeTemplatePath));
        _fileSystem.DidNotReceive().FileExists(DestinationOf("claude.md"));
        await _provider.DidNotReceive().ReadTemplateAsync("claude.md", Arg.Any<CancellationToken>());
        AssertNoWritesOrDirectories();
    }

    [Fact]
    public async Task MaterializeMissingAsync_with_force_overwrite_fails_with_DuplicateDestination_for_a_case_only_collision_of_missing_paths()
    {
        var result = await CreateSut().MaterializeMissingAsync(
            new[] { ClaudeTemplatePath, "claude.md" },
            ContextFor(ProjectType.Api),
            _root,
            forceOverwrite: true,
            CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("TemplateMaterializer.DuplicateDestination");
        AssertNoWritesOrDirectories();
    }

    [Fact]
    public async Task MaterializeMissingAsync_with_force_overwrite_fails_with_TargetPathIsDirectory_and_writes_nothing_after_queueing_an_overwrite()
    {
        var blockedDestination = DestinationOf(DocsTemplatePath);
        _fileSystem.FileExists(DestinationOf(ClaudeTemplatePath)).Returns(true);
        _fileSystem.DirectoryExists(blockedDestination).Returns(true);

        var result = await CreateSut().MaterializeMissingAsync(
            new[] { ClaudeTemplatePath, AgentsTemplatePath, DocsTemplatePath },
            ContextFor(ProjectType.Api),
            _root,
            forceOverwrite: true,
            CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("TemplateMaterializer.TargetPathIsDirectory");
        result.Error.Message.Should().Contain(blockedDestination);
        result.Error.Message.Should().Contain(DocsTemplatePath);
        _renderer.Received(1).Render($"raw:{ClaudeTemplatePath}", Arg.Any<TemplateRenderContext>());
        await _provider.DidNotReceive().ReadTemplateAsync(DocsTemplatePath, Arg.Any<CancellationToken>());
        AssertNoWritesOrDirectories();
    }

    [Theory]
    [InlineData("a")]
    [InlineData("a/b")]
    public async Task MaterializeMissingAsync_with_force_overwrite_fails_with_AncestorPathIsFile_and_writes_nothing_after_queueing_an_overwrite(
        string blockingRelative)
    {
        const string nested = "a/b/c.md";
        var blockingPath = DestinationOf(blockingRelative);
        _fileSystem.FileExists(DestinationOf(ClaudeTemplatePath)).Returns(true);
        _fileSystem.FileExists(blockingPath).Returns(true);

        var result = await CreateSut().MaterializeMissingAsync(
            new[] { ClaudeTemplatePath, nested }, ContextFor(ProjectType.Api), _root, forceOverwrite: true, CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("TemplateMaterializer.AncestorPathIsFile");
        result.Error.Message.Should().Contain(blockingPath);
        result.Error.Message.Should().Contain(nested);
        await _provider.Received(1).ReadTemplateAsync(ClaudeTemplatePath, Arg.Any<CancellationToken>());
        await _provider.DidNotReceive().ReadTemplateAsync(nested, Arg.Any<CancellationToken>());
        AssertNoWritesOrDirectories();
    }

    [Fact]
    public async Task MaterializeMissingAsync_with_force_overwrite_returns_the_provider_error_unchanged_and_writes_nothing_after_queueing_an_overwrite()
    {
        var error = new DomainError("TemplateResource.NotFound", $"Template '{DocsTemplatePath}' was not found.");
        _fileSystem.FileExists(DestinationOf(ClaudeTemplatePath)).Returns(true);
        _provider.ReadTemplateAsync(DocsTemplatePath, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(Result<string>.Failure(error)));

        var result = await CreateSut().MaterializeMissingAsync(
            new[] { ClaudeTemplatePath, AgentsTemplatePath, DocsTemplatePath },
            ContextFor(ProjectType.Api),
            _root,
            forceOverwrite: true,
            CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Should().BeSameAs(error);
        await _provider.Received(1).ReadTemplateAsync(ClaudeTemplatePath, Arg.Any<CancellationToken>());
        await _provider.Received(1).ReadTemplateAsync(AgentsTemplatePath, Arg.Any<CancellationToken>());
        AssertNoWritesOrDirectories();
    }

    [Fact]
    public async Task MaterializeMissingAsync_with_force_overwrite_returns_the_provider_error_unchanged_when_reading_an_existing_file_fails()
    {
        var error = new DomainError("TemplateResource.NotFound", $"Template '{AgentsTemplatePath}' was not found.");
        _fileSystem.FileExists(DestinationOf(ClaudeTemplatePath)).Returns(true);
        _fileSystem.FileExists(DestinationOf(AgentsTemplatePath)).Returns(true);
        _provider.ReadTemplateAsync(AgentsTemplatePath, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(Result<string>.Failure(error)));

        var result = await CreateSut().MaterializeMissingAsync(
            new[] { ClaudeTemplatePath, AgentsTemplatePath, DocsTemplatePath },
            ContextFor(ProjectType.Api),
            _root,
            forceOverwrite: true,
            CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Should().BeSameAs(error);
        await _provider.DidNotReceive().ReadTemplateAsync(DocsTemplatePath, Arg.Any<CancellationToken>());
        AssertNoWritesOrDirectories();
    }

    // ---------------------------------------------------------------- Phase A: probe exception translation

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
    public async Task MaterializeMissingAsync_with_force_overwrite_maps_a_probe_exception_to_FileSystemAccessFailed_and_writes_nothing_after_queueing_an_overwrite(
        string probe, string kind)
    {
        const string exceptionMessage = "probe refused";
        _fileSystem.FileExists(DestinationOf(ClaudeTemplatePath)).Returns(true);
        var inspectedPath = ArrangeProbeThrows(probe, () => CreateException(kind, exceptionMessage));

        var result = await CreateSut().MaterializeMissingAsync(
            new[] { ClaudeTemplatePath, ProbeNestedPath }, ContextFor(ProjectType.Api), _root, forceOverwrite: true, CancellationToken.None);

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
    public async Task MaterializeMissingAsync_with_force_overwrite_propagates_an_OperationCanceledException_thrown_by_a_probe_unmapped(string probe)
    {
        _fileSystem.FileExists(DestinationOf(ClaudeTemplatePath)).Returns(true);
        ArrangeProbeThrows(probe, () => new OperationCanceledException("probe cancelled"));

        var act = () => CreateSut().MaterializeMissingAsync(
            new[] { ClaudeTemplatePath, ProbeNestedPath }, ContextFor(ProjectType.Api), _root, forceOverwrite: true, CancellationToken.None);

        await act.Should().ThrowAsync<OperationCanceledException>().WithMessage("probe cancelled");
        await _provider.DidNotReceive().ReadTemplateAsync(ProbeNestedPath, Arg.Any<CancellationToken>());
        AssertNoWritesOrDirectories();
    }

    // ---------------------------------------------------------------- overwrite behaviour

    [Fact]
    public async Task MaterializeMissingAsync_with_force_overwrite_reads_renders_and_writes_missing_and_existing_files_in_input_order()
    {
        var context = ContextFor(ProjectType.Api);
        _fileSystem.FileExists(DestinationOf(ClaudeTemplatePath)).Returns(true);
        _fileSystem.FileExists(DestinationOf(AgentTemplatePath)).Returns(true);
        var paths = new[] { ClaudeTemplatePath, DocsTemplatePath, AgentTemplatePath, AgentsTemplatePath };

        var result = await CreateSut().MaterializeMissingAsync(paths, context, _root, forceOverwrite: true, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.WrittenFiles.Should().Equal(paths.Select(DestinationOf));
        result.Value.OverwrittenFiles.Should().Equal(DestinationOf(ClaudeTemplatePath), DestinationOf(AgentTemplatePath));
        result.Value.SkippedFiles.Should().BeEmpty();

        var preExisting = new HashSet<string> { ClaudeTemplatePath, AgentTemplatePath };
        Received.InOrder(() =>
        {
            foreach (var path in paths)
            {
                _ = _provider.ReadTemplateAsync(path, Arg.Any<CancellationToken>());
            }

            foreach (var path in paths)
            {
                _fileSystem.CreateDirectory(ParentOf(path));
                _ = _fileSystem.WriteAllTextUtf8NoBomAsync(
                    DestinationOf(path), Arg.Any<string>(), preExisting.Contains(path), Arg.Any<CancellationToken>());
            }
        });

        AssertLegacyWriteOverloadNeverReceived();

        foreach (var path in paths)
        {
            _renderer.Received(1).Render($"raw:{path}", context);
        }

        Writes().Should().Equal(paths.Select(path => (DestinationOf(path), $"rendered:raw:{path}")));
    }

    [Fact]
    public async Task MaterializeMissingAsync_with_force_overwrite_overwrites_the_existing_subset_of_a_manifest_in_manifest_order()
    {
        var manifest = TemplateManifest.For(ProjectType.Console);
        var existing = manifest.Files.Where((_, index) => index % 3 == 0).ToList();
        foreach (var file in existing)
        {
            _fileSystem.FileExists(DestinationOf(file)).Returns(true);
        }

        var result = await CreateSut().MaterializeMissingAsync(
            manifest, ContextFor(ProjectType.Console), _root, forceOverwrite: true);

        result.IsSuccess.Should().BeTrue();
        result.Value.WrittenFiles.Should().Equal(manifest.Files.Select(DestinationOf));
        result.Value.OverwrittenFiles.Should().Equal(existing.Select(DestinationOf));
        result.Value.OverwrittenFiles.Should().BeSubsetOf(result.Value.WrittenFiles);
        result.Value.SkippedFiles.Should().BeEmpty();
        Writes().Select(write => write.Path).Should().Equal(manifest.Files.Select(DestinationOf));
        await _provider.ReceivedWithAnyArgs(manifest.Files.Count).ReadTemplateAsync(default!, default);
        foreach (var file in manifest.Files)
        {
            await _fileSystem.Received(1).WriteAllTextUtf8NoBomAsync(
                DestinationOf(file), Arg.Any<string>(), existing.Contains(file), Arg.Any<CancellationToken>());
        }

        AssertLegacyWriteOverloadNeverReceived();
    }

    [Fact]
    public async Task MaterializeMissingAsync_with_force_overwrite_returns_empty_OverwrittenFiles_when_no_file_exists()
    {
        var manifest = TemplateManifest.For(ProjectType.WebApp);

        var result = await CreateSut().MaterializeMissingAsync(
            manifest, ContextFor(ProjectType.WebApp), _root, forceOverwrite: true);

        result.IsSuccess.Should().BeTrue();
        result.Value.WrittenFiles.Should().Equal(manifest.Files.Select(DestinationOf));
        result.Value.OverwrittenFiles.Should().BeEmpty();
        result.Value.SkippedFiles.Should().BeEmpty();
        Writes().Should().Equal(manifest.Files.Select(file => (DestinationOf(file), $"rendered:raw:{file}")));
        await _fileSystem.Received(manifest.Files.Count)
            .WriteAllTextUtf8NoBomAsync(Arg.Any<string>(), Arg.Any<string>(), false, Arg.Any<CancellationToken>());
        await _fileSystem.DidNotReceive()
            .WriteAllTextUtf8NoBomAsync(Arg.Any<string>(), Arg.Any<string>(), true, Arg.Any<CancellationToken>());
        AssertLegacyWriteOverloadNeverReceived();
    }

    [Fact]
    public async Task MaterializeMissingAsync_with_force_overwrite_succeeds_with_three_empty_read_only_lists_and_no_read_render_or_write_for_an_empty_path_list()
    {
        var result = await CreateSut().MaterializeMissingAsync(
            Array.Empty<string>(), ContextFor(ProjectType.Api), _root, forceOverwrite: true, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.WrittenFiles.Should().BeEmpty();
        result.Value.SkippedFiles.Should().BeEmpty();
        result.Value.OverwrittenFiles.Should().BeEmpty();
        AssertReadOnly(result.Value.WrittenFiles);
        AssertReadOnly(result.Value.SkippedFiles);
        AssertReadOnly(result.Value.OverwrittenFiles);
        FileExistsProbes().Should().Equal(NormalizedRoot());
        _fileSystem.DidNotReceiveWithAnyArgs().DirectoryExists(default!);
        _provider.ReceivedCalls().Should().BeEmpty();
        _renderer.ReceivedCalls().Should().BeEmpty();
        AssertNoWritesOrDirectories();
    }

    [Fact]
    public async Task MaterializeMissingAsync_with_force_overwrite_does_not_probe_DirectoryExists_or_ancestors_for_an_existing_file_but_does_for_a_missing_one()
    {
        const string existingNested = "a/b/c.md";
        const string missingNested = "x/y.md";
        _fileSystem.FileExists(DestinationOf(existingNested)).Returns(true);

        var result = await CreateSut().MaterializeMissingAsync(
            new[] { existingNested, missingNested }, ContextFor(ProjectType.Api), _root, forceOverwrite: true, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.OverwrittenFiles.Should().Equal(DestinationOf(existingNested));
        result.Value.WrittenFiles.Should().Equal(DestinationOf(existingNested), DestinationOf(missingNested));
        FileExistsProbes().Should().Equal(
            NormalizedRoot(), DestinationOf(existingNested), DestinationOf(missingNested), RootChild("x"));
        _fileSystem.DidNotReceive().DirectoryExists(DestinationOf(existingNested));
        _fileSystem.Received(1).DirectoryExists(DestinationOf(missingNested));
        _fileSystem.ReceivedWithAnyArgs(1).DirectoryExists(default!);
    }

    // ---------------------------------------------------------------- non-forcing parity

    [Theory]
    [MemberData(nameof(NonForcingCallModes))]
    public async Task MaterializeMissingAsync_without_force_skips_existing_files_without_reading_rendering_or_writing_them(string mode)
    {
        var context = ContextFor(ProjectType.Api);
        var manifest = TemplateManifest.For(ProjectType.Api);
        var existing = manifest.Files.Where((_, index) => index % 2 == 0).ToList();
        var missing = manifest.Files.Except(existing).ToList();
        foreach (var file in existing)
        {
            _fileSystem.FileExists(DestinationOf(file)).Returns(true);
        }

        var result = await InvokePublicAsync(mode, manifest, context);

        result.IsSuccess.Should().BeTrue();
        result.Value.SkippedFiles.Should().Equal(existing.Select(DestinationOf));
        result.Value.WrittenFiles.Should().Equal(missing.Select(DestinationOf));
        result.Value.OverwrittenFiles.Should().BeEmpty();
        AssertReadOnly(result.Value.WrittenFiles);
        AssertReadOnly(result.Value.SkippedFiles);
        AssertReadOnly(result.Value.OverwrittenFiles);
        foreach (var file in existing)
        {
            await _provider.DidNotReceive().ReadTemplateAsync(file, Arg.Any<CancellationToken>());
            _renderer.DidNotReceive().Render($"raw:{file}", Arg.Any<TemplateRenderContext>());
            await _fileSystem.DidNotReceive()
                .WriteAllTextUtf8NoBomAsync(DestinationOf(file), Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<CancellationToken>());
            _fileSystem.DidNotReceive().DirectoryExists(DestinationOf(file));
        }

        foreach (var file in missing)
        {
            await _fileSystem.Received(1)
                .WriteAllTextUtf8NoBomAsync(DestinationOf(file), Arg.Any<string>(), false, Arg.Any<CancellationToken>());
        }

        await _fileSystem.DidNotReceive()
            .WriteAllTextUtf8NoBomAsync(Arg.Any<string>(), Arg.Any<string>(), true, Arg.Any<CancellationToken>());
        AssertLegacyWriteOverloadNeverReceived();
    }

    [Theory]
    [MemberData(nameof(NonForcingCallModes))]
    public async Task MaterializeMissingAsync_without_force_returns_three_read_only_lists_when_every_file_exists(string mode)
    {
        var manifest = TemplateManifest.For(ProjectType.Api);
        foreach (var file in manifest.Files)
        {
            _fileSystem.FileExists(DestinationOf(file)).Returns(true);
        }

        var result = await InvokePublicAsync(mode, manifest, ContextFor(ProjectType.Api));

        result.IsSuccess.Should().BeTrue();
        result.Value.WrittenFiles.Should().BeEmpty();
        result.Value.SkippedFiles.Should().Equal(manifest.Files.Select(DestinationOf));
        result.Value.OverwrittenFiles.Should().BeEmpty();
        AssertReadOnly(result.Value.WrittenFiles);
        AssertReadOnly(result.Value.SkippedFiles);
        AssertReadOnly(result.Value.OverwrittenFiles);
        await _provider.DidNotReceiveWithAnyArgs().ReadTemplateAsync(default!, default);
        _renderer.DidNotReceiveWithAnyArgs().Render(default!, default!);
        AssertNoWritesOrDirectories();
    }

    [Fact]
    public async Task MaterializeMissingAsync_four_parameter_overload_matches_five_parameter_overload_with_force_overwrite_false()
    {
        var manifest = TemplateManifest.For(ProjectType.Maui);
        var context = ContextFor(ProjectType.Maui);
        foreach (var file in manifest.Files.Where((_, index) => index % 4 == 1))
        {
            _fileSystem.FileExists(DestinationOf(file)).Returns(true);
        }

        var viaFour = await CreateSut().MaterializeMissingAsync(manifest, context, _root);
        var fourCalls = PortCallSignatures();
        ClearAllReceivedCalls();
        var viaFive = await CreateSut().MaterializeMissingAsync(manifest, context, _root, forceOverwrite: false);
        var fiveCalls = PortCallSignatures();

        viaFour.IsSuccess.Should().BeTrue();
        viaFive.IsSuccess.Should().BeTrue();
        viaFive.Value.WrittenFiles.Should().Equal(viaFour.Value.WrittenFiles);
        viaFive.Value.SkippedFiles.Should().Equal(viaFour.Value.SkippedFiles);
        viaFive.Value.OverwrittenFiles.Should().BeEmpty().And.Equal(viaFour.Value.OverwrittenFiles);
        fiveCalls.Should().Equal(fourCalls);
    }

    [Fact]
    public async Task MaterializeMissingAsync_four_parameter_seam_matches_five_parameter_seam_with_force_overwrite_false()
    {
        var paths = new[] { ClaudeTemplatePath, DocsTemplatePath, AgentTemplatePath, AgentsTemplatePath };
        var context = ContextFor(ProjectType.Api);
        _fileSystem.FileExists(DestinationOf(DocsTemplatePath)).Returns(true);

        var viaFour = await CreateSut().MaterializeMissingAsync(paths, context, _root, CancellationToken.None);
        var fourCalls = PortCallSignatures();
        ClearAllReceivedCalls();
        var viaFive = await CreateSut().MaterializeMissingAsync(paths, context, _root, forceOverwrite: false, CancellationToken.None);
        var fiveCalls = PortCallSignatures();

        viaFour.Value.SkippedFiles.Should().Equal(DestinationOf(DocsTemplatePath));
        viaFive.Value.WrittenFiles.Should().Equal(viaFour.Value.WrittenFiles);
        viaFive.Value.SkippedFiles.Should().Equal(viaFour.Value.SkippedFiles);
        viaFive.Value.OverwrittenFiles.Should().BeEmpty().And.Equal(viaFour.Value.OverwrittenFiles);
        fiveCalls.Should().Equal(fourCalls);
    }

    // ---------------------------------------------------------------- Phase B: overwrite failures

    [Theory]
    [MemberData(nameof(PhaseBExceptionKinds))]
    public async Task MaterializeMissingAsync_with_force_overwrite_fails_with_WriteFailed_when_CreateDirectory_throws_for_an_overwrite_and_writes_no_later_file(
        string kind)
    {
        _fileSystem.When(fs => fs.CreateDirectory(ParentOf("b/two.md"))).Do(_ => throw CreateException(kind, "mkdir refused"));

        var result = await OverwriteThreeExistingFilesAsync();

        AssertWriteFailed(result, DestinationOf("b/two.md"), "mkdir refused");
        Writes().Select(write => write.Path).Should().Equal(DestinationOf("a/one.md"));
        _fileSystem.DidNotReceive().CreateDirectory(ParentOf("c/three.md"));
    }

    [Theory]
    [MemberData(nameof(PhaseBExceptionKinds))]
    public async Task MaterializeMissingAsync_with_force_overwrite_fails_with_WriteFailed_when_an_overwrite_throws_synchronously_and_writes_no_later_file(
        string kind)
    {
        var failingDestination = DestinationOf("b/two.md");
        _fileSystem.WriteAllTextUtf8NoBomAsync(failingDestination, Arg.Any<string>(), true, Arg.Any<CancellationToken>())
            .Returns<Task>(_ => throw CreateException(kind, "sync overwrite refused"));

        var result = await OverwriteThreeExistingFilesAsync();

        AssertWriteFailed(result, failingDestination, "sync overwrite refused");
        Writes().Select(write => write.Path).Should().Equal(DestinationOf("a/one.md"), failingDestination);
        _fileSystem.DidNotReceive().CreateDirectory(ParentOf("c/three.md"));
    }

    [Theory]
    [MemberData(nameof(PhaseBExceptionKinds))]
    public async Task MaterializeMissingAsync_with_force_overwrite_fails_with_WriteFailed_when_an_overwrite_returns_a_faulted_task_and_writes_no_later_file(
        string kind)
    {
        var failingDestination = DestinationOf("b/two.md");
        _fileSystem.WriteAllTextUtf8NoBomAsync(failingDestination, Arg.Any<string>(), true, Arg.Any<CancellationToken>())
            .Returns(Task.FromException(CreateException(kind, "async overwrite refused")));

        var result = await OverwriteThreeExistingFilesAsync();

        AssertWriteFailed(result, failingDestination, "async overwrite refused");
        Writes().Select(write => write.Path).Should().Equal(DestinationOf("a/one.md"), failingDestination);
        _fileSystem.DidNotReceive().CreateDirectory(ParentOf("c/three.md"));
    }

    // ---------------------------------------------------------------- result invariants

    [Fact]
    public async Task MaterializeMissingAsync_with_force_overwrite_returns_read_only_lists_of_normalized_full_paths_with_subset_semantics()
    {
        var paths = new[] { ClaudeTemplatePath, DocsTemplatePath, AgentTemplatePath, AgentsTemplatePath };
        _fileSystem.FileExists(DestinationOf(DocsTemplatePath)).Returns(true);
        _fileSystem.FileExists(DestinationOf(AgentsTemplatePath)).Returns(true);
        var unnormalizedRoot = Path.Combine(_root, "nested", "..");

        var result = await CreateSut().MaterializeMissingAsync(
            paths, ContextFor(ProjectType.Api), unnormalizedRoot, forceOverwrite: true, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var written = result.Value.WrittenFiles;
        var skipped = result.Value.SkippedFiles;
        var overwritten = result.Value.OverwrittenFiles;
        written.Should().Equal(paths.Select(DestinationOf));
        overwritten.Should().Equal(DestinationOf(DocsTemplatePath), DestinationOf(AgentsTemplatePath));
        overwritten.Should().BeSubsetOf(written);
        skipped.Should().BeEmpty();
        written.Count.Should().Be(paths.Length);
        written.Should().OnlyContain(path => Path.IsPathFullyQualified(path) && path == Path.GetFullPath(path));

        AssertReadOnly(written);
        AssertReadOnly(skipped);
        AssertReadOnly(overwritten);
    }

    // ---------------------------------------------------------------- helpers

    private const string FourParameterMode = "4-parameter";
    private const string FiveParameterFalseMode = "5-parameter forceOverwrite: false";
    private const string RootProbe = "root FileExists";
    private const string DestinationProbe = "destination FileExists";
    private const string DirectoryProbe = "destination DirectoryExists";
    private const string AncestorProbe = "ancestor FileExists";
    private const string ProbeNestedPath = "a/b/c.md";

    private Task<Result<TemplateMaterializationResult>> InvokePublicAsync(
        string mode, TemplateManifest manifest, TemplateRenderContext context) => mode switch
    {
        FourParameterMode => CreateSut().MaterializeMissingAsync(manifest, context, _root),
        _ => CreateSut().MaterializeMissingAsync(manifest, context, _root, forceOverwrite: false),
    };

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

    private Task<Result<TemplateMaterializationResult>> OverwriteThreeExistingFilesAsync()
    {
        var paths = new[] { "a/one.md", "b/two.md", "c/three.md" };
        foreach (var path in paths)
        {
            _fileSystem.FileExists(DestinationOf(path)).Returns(true);
        }

        return CreateSut().MaterializeMissingAsync(
            paths, ContextFor(ProjectType.Api), _root, forceOverwrite: true, CancellationToken.None);
    }

    private TemplateMaterializer CreateSut() => new(_provider, _renderer, _fileSystem);

    private string NormalizedRoot() => Path.GetFullPath(_root);

    private string RootChild(params string[] segments) =>
        Path.GetFullPath(Path.Combine(new[] { _root }.Concat(segments).ToArray()));

    private string DestinationOf(string relativePath) => Path.GetFullPath(Path.Combine(_root, relativePath));

    private string ParentOf(string relativePath) => Path.GetDirectoryName(DestinationOf(relativePath))!;

    private List<string> FileExistsProbes() =>
        _fileSystem.ReceivedCalls()
            .Where(call => call.GetMethodInfo().Name == nameof(IFileSystem.FileExists))
            .Select(call => (string)call.GetArguments()[0]!)
            .ToList();

    private List<(string Path, string Content)> Writes() =>
        _fileSystem.ReceivedCalls()
            .Where(call => call.GetMethodInfo().Name == nameof(IFileSystem.WriteAllTextUtf8NoBomAsync))
            .Select(call => ((string)call.GetArguments()[0]!, (string)call.GetArguments()[1]!))
            .ToList();

    private List<string> PortCallSignatures() =>
        _fileSystem.ReceivedCalls()
            .Concat(_provider.ReceivedCalls())
            .Concat(_renderer.ReceivedCalls())
            .Select(call => $"{call.GetMethodInfo().Name}({string.Join(", ", call.GetArguments().Select(arg => arg?.ToString()))})")
            .ToList();

    private void ClearAllReceivedCalls()
    {
        _fileSystem.ClearReceivedCalls();
        _provider.ClearReceivedCalls();
        _renderer.ClearReceivedCalls();
    }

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
