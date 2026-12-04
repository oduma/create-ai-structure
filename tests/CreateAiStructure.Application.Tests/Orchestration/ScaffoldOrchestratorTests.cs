using CreateAiStructure.Application.Launching;
using CreateAiStructure.Application.Orchestration;
using CreateAiStructure.Application.Provisioning;
using CreateAiStructure.Application.Templates;
using CreateAiStructure.Domain.Common;
using CreateAiStructure.Domain.Scaffolding;
using CreateAiStructure.Domain.Templates;
using CreateAiStructure.Domain.Tooling;
using CreateAiStructure.Domain.Workflow;
using FluentAssertions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace CreateAiStructure.Application.Tests.Orchestration;

public class ScaffoldOrchestratorTests
{
    private const string MissingRequiredToolsCode = "Orchestration.MissingRequiredTools";
    private const string WorkingDirectory = @"C:\work";
    private const string RepositoryDirectory = @"C:\work\repo";
    private const string RepositorySlug = "owner/repo";
    private const string Reminder = "Import the repository in T3 Code.";

    private readonly IToolValidator _toolValidator = Substitute.For<IToolValidator>();
    private readonly IRepositoryPreparer _preparer = Substitute.For<IRepositoryPreparer>();
    private readonly IIncrementalTemplateMaterializer _materializer = Substitute.For<IIncrementalTemplateMaterializer>();
    private readonly IRepositoryFinalizer _finalizer = Substitute.For<IRepositoryFinalizer>();
    private readonly IT3AppLauncher _launcher = Substitute.For<IT3AppLauncher>();
    private readonly IReadOnlyList<string> _writtenFiles = [@"C:\work\repo\CLAUDE.md", @"C:\work\repo\AGENTS.md"];
    private readonly IReadOnlyList<string> _skippedFiles = [@"C:\work\repo\README.md"];

    /// <summary>The pipeline ports, in invocation order.</summary>
    public enum Port
    {
        ToolValidator,
        RepositoryPreparer,
        TemplateMaterializer,
        RepositoryFinalizer,
        T3AppLauncher,
    }

    public static TheoryData<string, RepositoryProvisioningMode, bool, bool> PipelineMatrix()
    {
        var data = new TheoryData<string, RepositoryProvisioningMode, bool, bool>();
        foreach (var projectType in ProjectType.All)
        {
            foreach (var mode in Enum.GetValues<RepositoryProvisioningMode>())
            {
                foreach (var committedChanges in new[] { true, false })
                {
                    foreach (var startedDesktopApp in new[] { true, false })
                    {
                        data.Add(projectType.CanonicalName, mode, committedChanges, startedDesktopApp);
                    }
                }
            }
        }

        return data;
    }

    public static TheoryData<Port> AllPorts()
    {
        var data = new TheoryData<Port>();
        foreach (var port in Enum.GetValues<Port>())
        {
            data.Add(port);
        }

        return data;
    }

    [Fact]
    public void Pipeline_matrix_covers_every_project_type_mode_commit_and_launch_combination()
    {
        Enum.GetValues<RepositoryProvisioningMode>().Should().HaveCount(3);
        PipelineMatrix().Should().HaveCount(ProjectType.All.Count * 3 * 2 * 2);
    }

    [Theory]
    [MemberData(nameof(PipelineMatrix))]
    public async Task Happy_path_calls_every_port_once_in_order_with_exact_arguments(
        string projectTypeName,
        RepositoryProvisioningMode mode,
        bool committedChanges,
        bool startedDesktopApp)
    {
        var projectType = ProjectType.Parse(projectTypeName).Value;
        var request = CreateRequest(projectType);
        using var cancellation = new CancellationTokenSource();
        var token = cancellation.Token;
        TemplateManifest? capturedManifest = null;
        TemplateRenderContext? capturedContext = null;
        ArrangeHappyPath(mode, committedChanges, startedDesktopApp);
        _materializer
            .MaterializeMissingAsync(
                Arg.Do<TemplateManifest>(m => capturedManifest = m),
                Arg.Do<TemplateRenderContext>(c => capturedContext = c),
                Arg.Any<string>(),
                Arg.Any<bool>(),
                Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(Result<TemplateMaterializationResult>.Success(
                new TemplateMaterializationResult(_writtenFiles, _skippedFiles))));

        var result = await CreateSut().ExecuteAsync(request, token);

        result.IsSuccess.Should().BeTrue();
        result.Value.RepositoryDirectory.Should().Be(RepositoryDirectory);
        result.Value.MaterializedFiles.Should().BeSameAs(_writtenFiles);
        result.Value.StartedT3DesktopApp.Should().Be(startedDesktopApp);
        result.Value.T3ImportReminder.Should().Be(Reminder);
        result.Value.ProvisioningMode.Should().Be(mode);
        result.Value.SkippedFiles.Should().BeSameAs(_skippedFiles);
        result.Value.CommittedChanges.Should().Be(committedChanges);

        _ = _toolValidator.Received(1).ValidateRequiredToolsAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>());
        _ = _toolValidator.Received(1).ValidateRequiredToolsAsync(RequiredTools.All, token);
        _ = _preparer.Received(1).PrepareRepositoryAsync(Arg.Any<RepositoryName>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
        _ = _preparer.Received(1).PrepareRepositoryAsync(request.RepositoryName, WorkingDirectory, token);
        _ = _materializer.Received(1).MaterializeMissingAsync(
            Arg.Any<TemplateManifest>(), Arg.Any<TemplateRenderContext>(), Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<CancellationToken>());
        _ = _materializer.Received(1).MaterializeMissingAsync(
            Arg.Any<TemplateManifest>(), Arg.Any<TemplateRenderContext>(), RepositoryDirectory, false, token);
        _ = _materializer.DidNotReceive().MaterializeMissingAsync(
            Arg.Any<TemplateManifest>(), Arg.Any<TemplateRenderContext>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
        _ = _finalizer.Received(1).FinalizeIdempotentlyAsync(
            Arg.Any<string>(), Arg.Any<IReadOnlyList<WorkflowLabelDefinition>>(), Arg.Any<CancellationToken>());
        _ = _finalizer.Received(1).FinalizeIdempotentlyAsync(RepositoryDirectory, WorkflowLabelCatalog.All, token);
        _ = _launcher.Received(1).LaunchAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
        _ = _launcher.Received(1).LaunchAsync(RepositoryDirectory, token);

        var expectedManifest = TemplateManifest.For(projectType);
        capturedManifest.Should().NotBeNull();
        capturedManifest!.Should().BeEquivalentTo(expectedManifest);
        capturedContext.Should().NotBeNull();
        capturedContext!.RepositoryName.Should().Be(request.RepositoryName);
        capturedContext.RepositorySlug.Should().Be(RepositorySlug);
        capturedContext.ConstitutionFiles.Should().Equal(expectedManifest.ConstitutionFiles);
        capturedContext.AgentFiles.Should().Equal(expectedManifest.AgentFiles);

        Received.InOrder(() =>
        {
            _ = _toolValidator.ValidateRequiredToolsAsync(RequiredTools.All, token);
            _ = _preparer.PrepareRepositoryAsync(request.RepositoryName, WorkingDirectory, token);
            _ = _materializer.MaterializeMissingAsync(Arg.Any<TemplateManifest>(), Arg.Any<TemplateRenderContext>(), RepositoryDirectory, false, token);
            _ = _finalizer.FinalizeIdempotentlyAsync(RepositoryDirectory, WorkflowLabelCatalog.All, token);
            _ = _launcher.LaunchAsync(RepositoryDirectory, token);
        });
    }

    [Fact]
    public async Task Slug_from_the_prepared_repository_is_used_in_the_render_context()
    {
        const string preparedSlug = "someone-else/renamed-repo";
        ArrangeHappyPath(RepositoryProvisioningMode.ClonedExistingRemote, committedChanges: true, startedDesktopApp: true);
        _preparer
            .PrepareRepositoryAsync(Arg.Any<RepositoryName>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(Result<RepositoryPreparationResult>.Success(
                new RepositoryPreparationResult(RepositoryDirectory, preparedSlug, RepositoryProvisioningMode.ClonedExistingRemote))));

        var result = await CreateSut().ExecuteAsync(CreateRequest(ProjectType.Api));

        result.IsSuccess.Should().BeTrue();
        _ = _materializer.Received(1).MaterializeMissingAsync(
            Arg.Any<TemplateManifest>(),
            Arg.Is<TemplateRenderContext>(c => c.RepositorySlug == preparedSlug),
            RepositoryDirectory,
            false,
            Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Zero_missing_files_still_finalizes_and_launches(bool committedChanges)
    {
        ArrangeHappyPath(RepositoryProvisioningMode.UpdatedExistingLocal, committedChanges, startedDesktopApp: false);
        IReadOnlyList<string> noWrittenFiles = [];
        _materializer
            .MaterializeMissingAsync(Arg.Any<TemplateManifest>(), Arg.Any<TemplateRenderContext>(), Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(Result<TemplateMaterializationResult>.Success(
                new TemplateMaterializationResult(noWrittenFiles, _skippedFiles))));

        var result = await CreateSut().ExecuteAsync(CreateRequest(ProjectType.WebApp));

        result.IsSuccess.Should().BeTrue();
        result.Value.MaterializedFiles.Should().BeEmpty();
        result.Value.SkippedFiles.Should().BeSameAs(_skippedFiles).And.NotBeEmpty();
        result.Value.CommittedChanges.Should().Be(committedChanges);
        result.Value.ProvisioningMode.Should().Be(RepositoryProvisioningMode.UpdatedExistingLocal);
        result.Value.StartedT3DesktopApp.Should().BeFalse();
        result.Value.T3ImportReminder.Should().Be(Reminder);
        _ = _finalizer.Received(1).FinalizeIdempotentlyAsync(RepositoryDirectory, WorkflowLabelCatalog.All, Arg.Any<CancellationToken>());
        _ = _launcher.Received(1).LaunchAsync(RepositoryDirectory, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Default_cancellation_token_is_forwarded_to_every_port()
    {
        var request = CreateRequest(ProjectType.Console);
        ArrangeHappyPath(RepositoryProvisioningMode.Created, committedChanges: true, startedDesktopApp: true);

        var result = await CreateSut().ExecuteAsync(request);

        result.IsSuccess.Should().BeTrue();
        _ = _toolValidator.Received(1).ValidateRequiredToolsAsync(RequiredTools.All, CancellationToken.None);
        _ = _preparer.Received(1).PrepareRepositoryAsync(request.RepositoryName, WorkingDirectory, CancellationToken.None);
        _ = _materializer.Received(1).MaterializeMissingAsync(
            Arg.Any<TemplateManifest>(), Arg.Any<TemplateRenderContext>(), RepositoryDirectory, false, CancellationToken.None);
        _ = _finalizer.Received(1).FinalizeIdempotentlyAsync(RepositoryDirectory, WorkflowLabelCatalog.All, CancellationToken.None);
        _ = _launcher.Received(1).LaunchAsync(RepositoryDirectory, CancellationToken.None);
    }

    [Fact]
    public async Task Explicit_none_cancellation_token_is_forwarded_to_every_port()
    {
        var request = CreateRequest(ProjectType.Maui);
        ArrangeHappyPath(RepositoryProvisioningMode.ClonedExistingRemote, committedChanges: false, startedDesktopApp: false);

        var result = await CreateSut().ExecuteAsync(request, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        _ = _toolValidator.Received(1).ValidateRequiredToolsAsync(RequiredTools.All, CancellationToken.None);
        _ = _preparer.Received(1).PrepareRepositoryAsync(request.RepositoryName, WorkingDirectory, CancellationToken.None);
        _ = _materializer.Received(1).MaterializeMissingAsync(
            Arg.Any<TemplateManifest>(), Arg.Any<TemplateRenderContext>(), RepositoryDirectory, false, CancellationToken.None);
        _ = _finalizer.Received(1).FinalizeIdempotentlyAsync(RepositoryDirectory, WorkflowLabelCatalog.All, CancellationToken.None);
        _ = _launcher.Received(1).LaunchAsync(RepositoryDirectory, CancellationToken.None);
    }

    [Theory]
    [InlineData(new[] { "gh" }, "gh")]
    [InlineData(new[] { "git", "depviz", "t3" }, "git, depviz, t3")]
    [InlineData(new[] { "t3", "git" }, "t3, git")]
    public async Task Missing_tools_fail_fast_with_a_message_listing_them_in_returned_order(string[] missingTools, string expectedList)
    {
        ArrangeHappyPath(RepositoryProvisioningMode.Created, committedChanges: true, startedDesktopApp: true);
        _toolValidator
            .ValidateRequiredToolsAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new ToolValidationResult(["found"], missingTools)));

        var result = await CreateSut().ExecuteAsync(CreateRequest(ProjectType.Api));

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(MissingRequiredToolsCode);
        result.Error.Message.Should().Be(
            $"Missing required tools on PATH: {expectedList}. Install them and ensure they are available on PATH before retrying.");
        AssertNoCallsAfter(Port.ToolValidator);
    }

    [Fact]
    public async Task Prepare_failure_is_returned_unchanged_and_no_later_port_is_called()
    {
        ArrangeHappyPath(RepositoryProvisioningMode.Created, committedChanges: true, startedDesktopApp: true);
        var error = new DomainError("Provisioning.WorkingTreeDirty", "dirty");
        _preparer
            .PrepareRepositoryAsync(Arg.Any<RepositoryName>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(Result<RepositoryPreparationResult>.Failure(error)));

        var result = await CreateSut().ExecuteAsync(CreateRequest(ProjectType.WebApp));

        result.IsFailure.Should().BeTrue();
        result.Error.Should().BeSameAs(error);
        AssertNoCallsAfter(Port.RepositoryPreparer);
    }

    [Fact]
    public async Task Materialize_failure_is_returned_unchanged_and_no_later_port_is_called()
    {
        ArrangeHappyPath(RepositoryProvisioningMode.Created, committedChanges: true, startedDesktopApp: true);
        var error = new DomainError("TemplateMaterializer.TargetPathIsDirectory", "is a directory");
        _materializer
            .MaterializeMissingAsync(Arg.Any<TemplateManifest>(), Arg.Any<TemplateRenderContext>(), Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(Result<TemplateMaterializationResult>.Failure(error)));

        var result = await CreateSut().ExecuteAsync(CreateRequest(ProjectType.Maui));

        result.IsFailure.Should().BeTrue();
        result.Error.Should().BeSameAs(error);
        AssertNoCallsAfter(Port.TemplateMaterializer);
    }

    [Fact]
    public async Task Finalize_failure_is_returned_unchanged_and_launcher_is_not_called()
    {
        ArrangeHappyPath(RepositoryProvisioningMode.Created, committedChanges: true, startedDesktopApp: true);
        var error = new DomainError("Provisioning.GitPushFailed", "push failed");
        _finalizer
            .FinalizeIdempotentlyAsync(Arg.Any<string>(), Arg.Any<IReadOnlyList<WorkflowLabelDefinition>>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(Result<RepositoryFinalizationResult>.Failure(error)));

        var result = await CreateSut().ExecuteAsync(CreateRequest(ProjectType.Console));

        result.IsFailure.Should().BeTrue();
        result.Error.Should().BeSameAs(error);
        AssertNoCallsAfter(Port.RepositoryFinalizer);
    }

    [Fact]
    public async Task Launch_failure_is_returned_unchanged()
    {
        ArrangeHappyPath(RepositoryProvisioningMode.Created, committedChanges: true, startedDesktopApp: true);
        var error = new DomainError("Launching.Failed", "launch failed");
        _launcher
            .LaunchAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(Result<T3LaunchOutcome>.Failure(error)));

        var result = await CreateSut().ExecuteAsync(CreateRequest(ProjectType.Api));

        result.IsFailure.Should().BeTrue();
        result.Error.Should().BeSameAs(error);
        _ = _launcher.Received(1).LaunchAsync(RepositoryDirectory, Arg.Any<CancellationToken>());
        AssertNoCallsAfter(Port.T3AppLauncher);
    }

    [Theory]
    [MemberData(nameof(AllPorts))]
    public async Task Cancellation_thrown_by_a_port_propagates_and_later_ports_are_not_called(Port failingPort)
    {
        ArrangeHappyPath(RepositoryProvisioningMode.Created, committedChanges: true, startedDesktopApp: true);
        var cancelled = new OperationCanceledException();
        ArrangeThrow(failingPort, cancelled);

        var act = () => CreateSut().ExecuteAsync(CreateRequest(ProjectType.WebApp));

        (await act.Should().ThrowAsync<OperationCanceledException>()).Which.Should().BeSameAs(cancelled);
        ReceivedCallsOf(failingPort).Should().HaveCount(1);
        AssertNoCallsAfter(failingPort);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Force_overwrite_is_forwarded_verbatim_to_the_force_overwrite_overload(bool forceOverwrite)
    {
        var request = CreateRequest(ProjectType.Api, forceOverwrite);
        using var cancellation = new CancellationTokenSource();
        var token = cancellation.Token;
        ArrangeHappyPath(RepositoryProvisioningMode.UpdatedExistingLocal, committedChanges: true, startedDesktopApp: true);

        var result = await CreateSut().ExecuteAsync(request, token);

        result.IsSuccess.Should().BeTrue();
        request.ForceOverwrite.Should().Be(forceOverwrite);
        _ = _materializer.Received(1).MaterializeMissingAsync(
            Arg.Any<TemplateManifest>(), Arg.Any<TemplateRenderContext>(), Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<CancellationToken>());
        _ = _materializer.Received(1).MaterializeMissingAsync(
            Arg.Any<TemplateManifest>(), Arg.Any<TemplateRenderContext>(), RepositoryDirectory, forceOverwrite, token);
        _ = _materializer.DidNotReceive().MaterializeMissingAsync(
            Arg.Any<TemplateManifest>(), Arg.Any<TemplateRenderContext>(), Arg.Any<string>(), !forceOverwrite, Arg.Any<CancellationToken>());
        _ = _materializer.DidNotReceive().MaterializeMissingAsync(
            Arg.Any<TemplateManifest>(), Arg.Any<TemplateRenderContext>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Ports_are_called_once_in_order_with_force_overwrite_and_token(bool forceOverwrite)
    {
        var request = CreateRequest(ProjectType.WebApp, forceOverwrite);
        using var cancellation = new CancellationTokenSource();
        var token = cancellation.Token;
        ArrangeHappyPath(RepositoryProvisioningMode.ClonedExistingRemote, committedChanges: true, startedDesktopApp: false);

        var result = await CreateSut().ExecuteAsync(request, token);

        result.IsSuccess.Should().BeTrue();
        Received.InOrder(() =>
        {
            _ = _toolValidator.ValidateRequiredToolsAsync(RequiredTools.All, token);
            _ = _preparer.PrepareRepositoryAsync(request.RepositoryName, WorkingDirectory, token);
            _ = _materializer.MaterializeMissingAsync(
                Arg.Any<TemplateManifest>(), Arg.Any<TemplateRenderContext>(), RepositoryDirectory, forceOverwrite, token);
            _ = _finalizer.FinalizeIdempotentlyAsync(RepositoryDirectory, WorkflowLabelCatalog.All, token);
            _ = _launcher.LaunchAsync(RepositoryDirectory, token);
        });
        _ = _toolValidator.Received(1).ValidateRequiredToolsAsync(Arg.Any<IReadOnlyList<string>>(), token);
        _ = _preparer.Received(1).PrepareRepositoryAsync(Arg.Any<RepositoryName>(), Arg.Any<string>(), token);
        _ = _materializer.Received(1).MaterializeMissingAsync(
            Arg.Any<TemplateManifest>(), Arg.Any<TemplateRenderContext>(), Arg.Any<string>(), Arg.Any<bool>(), token);
        _ = _finalizer.Received(1).FinalizeIdempotentlyAsync(Arg.Any<string>(), Arg.Any<IReadOnlyList<WorkflowLabelDefinition>>(), token);
        _ = _launcher.Received(1).LaunchAsync(Arg.Any<string>(), token);
    }

    [Fact]
    public async Task Overwritten_files_are_propagated_verbatim_to_the_scaffold_result()
    {
        IReadOnlyList<string> overwrittenFiles = [@"C:\work\repo\AGENTS.md", @"C:\work\repo\CLAUDE.md"];
        IReadOnlyList<string> writtenFiles = [@"C:\work\repo\AGENTS.md", @"C:\work\repo\NEW.md", @"C:\work\repo\CLAUDE.md"];
        IReadOnlyList<string> noSkippedFiles = [];
        ArrangeHappyPath(RepositoryProvisioningMode.UpdatedExistingLocal, committedChanges: true, startedDesktopApp: true);
        _materializer
            .MaterializeMissingAsync(Arg.Any<TemplateManifest>(), Arg.Any<TemplateRenderContext>(), Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(Result<TemplateMaterializationResult>.Success(
                new TemplateMaterializationResult(writtenFiles, noSkippedFiles, overwrittenFiles))));

        var result = await CreateSut().ExecuteAsync(CreateRequest(ProjectType.Console, forceOverwrite: true));

        result.IsSuccess.Should().BeTrue();
        result.Value.OverwrittenFiles.Should().Equal(@"C:\work\repo\AGENTS.md", @"C:\work\repo\CLAUDE.md");
        result.Value.OverwrittenFiles.Should().BeSameAs(overwrittenFiles);
        result.Value.MaterializedFiles.Should().BeSameAs(writtenFiles);
        result.Value.SkippedFiles.Should().BeSameAs(noSkippedFiles);
        result.Value.ProvisioningMode.Should().Be(RepositoryProvisioningMode.UpdatedExistingLocal);
        result.Value.CommittedChanges.Should().BeTrue();
        result.Value.StartedT3DesktopApp.Should().BeTrue();
        result.Value.T3ImportReminder.Should().Be(Reminder);
        result.Value.RepositoryDirectory.Should().Be(RepositoryDirectory);
    }

    [Fact]
    public async Task Empty_overwritten_files_are_propagated_to_the_scaffold_result()
    {
        IReadOnlyList<string> noOverwrittenFiles = [];
        ArrangeHappyPath(RepositoryProvisioningMode.Created, committedChanges: true, startedDesktopApp: true);
        _materializer
            .MaterializeMissingAsync(Arg.Any<TemplateManifest>(), Arg.Any<TemplateRenderContext>(), Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(Result<TemplateMaterializationResult>.Success(
                new TemplateMaterializationResult(_writtenFiles, _skippedFiles, noOverwrittenFiles))));

        var result = await CreateSut().ExecuteAsync(CreateRequest(ProjectType.Maui));

        result.IsSuccess.Should().BeTrue();
        result.Value.OverwrittenFiles.Should().NotBeNull().And.BeEmpty();
        result.Value.OverwrittenFiles.Should().BeSameAs(noOverwrittenFiles);
        result.Value.MaterializedFiles.Should().BeSameAs(_writtenFiles);
        result.Value.SkippedFiles.Should().BeSameAs(_skippedFiles);
    }

    [Fact]
    public async Task Working_tree_dirty_failure_with_force_overwrite_is_returned_unchanged_and_no_later_port_is_called()
    {
        ArrangeHappyPath(RepositoryProvisioningMode.UpdatedExistingLocal, committedChanges: true, startedDesktopApp: true);
        var error = new DomainError("Provisioning.WorkingTreeDirty", "dirty");
        _preparer
            .PrepareRepositoryAsync(Arg.Any<RepositoryName>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(Result<RepositoryPreparationResult>.Failure(error)));
        var request = CreateRequest(ProjectType.Api, forceOverwrite: true);

        var result = await CreateSut().ExecuteAsync(request);

        request.ForceOverwrite.Should().BeTrue();
        result.IsFailure.Should().BeTrue();
        result.Error.Should().BeSameAs(error);
        result.Error.Code.Should().Be("Provisioning.WorkingTreeDirty");
        AssertNoCallsAfter(Port.RepositoryPreparer);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Reparse_point_failure_from_the_materializer_is_returned_unchanged_and_no_later_port_is_called(bool forceOverwrite)
    {
        ArrangeHappyPath(RepositoryProvisioningMode.UpdatedExistingLocal, committedChanges: true, startedDesktopApp: true);
        var error = new DomainError("TemplateMaterializer.ReparsePointNotAllowed", "reparse point");
        _materializer
            .MaterializeMissingAsync(Arg.Any<TemplateManifest>(), Arg.Any<TemplateRenderContext>(), Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(Result<TemplateMaterializationResult>.Failure(error)));

        var result = await CreateSut().ExecuteAsync(CreateRequest(ProjectType.WebApp, forceOverwrite));

        result.IsFailure.Should().BeTrue();
        result.Error.Should().BeSameAs(error);
        result.Error.Code.Should().Be("TemplateMaterializer.ReparsePointNotAllowed");
        _ = _materializer.Received(1).MaterializeMissingAsync(
            Arg.Any<TemplateManifest>(), Arg.Any<TemplateRenderContext>(), RepositoryDirectory, forceOverwrite, Arg.Any<CancellationToken>());
        AssertNoCallsAfter(Port.TemplateMaterializer);
    }

    [Fact]
    public void Constructor_rejects_null_tool_validator()
    {
        var act = () => new ScaffoldOrchestrator(null!, _preparer, _materializer, _finalizer, _launcher);

        act.Should().Throw<ArgumentNullException>().WithParameterName("toolValidator");
    }

    [Fact]
    public void Constructor_rejects_null_repository_preparer()
    {
        var act = () => new ScaffoldOrchestrator(_toolValidator, null!, _materializer, _finalizer, _launcher);

        act.Should().Throw<ArgumentNullException>().WithParameterName("repositoryPreparer");
    }

    [Fact]
    public void Constructor_rejects_null_template_materializer()
    {
        var act = () => new ScaffoldOrchestrator(_toolValidator, _preparer, null!, _finalizer, _launcher);

        act.Should().Throw<ArgumentNullException>().WithParameterName("templateMaterializer");
    }

    [Fact]
    public void Constructor_rejects_null_repository_finalizer()
    {
        var act = () => new ScaffoldOrchestrator(_toolValidator, _preparer, _materializer, null!, _launcher);

        act.Should().Throw<ArgumentNullException>().WithParameterName("repositoryFinalizer");
    }

    [Fact]
    public void Constructor_rejects_null_t3_app_launcher()
    {
        var act = () => new ScaffoldOrchestrator(_toolValidator, _preparer, _materializer, _finalizer, null!);

        act.Should().Throw<ArgumentNullException>().WithParameterName("t3AppLauncher");
    }

    [Fact]
    public async Task ExecuteAsync_rejects_null_request_without_calling_any_port()
    {
        var act = () => CreateSut().ExecuteAsync(null!);

        await act.Should().ThrowAsync<ArgumentNullException>().WithParameterName("request");
        AssertNoPortCalls();
    }

    [Fact]
    public async Task Pre_cancelled_token_throws_without_calling_any_port()
    {
        ArrangeHappyPath(RepositoryProvisioningMode.Created, committedChanges: true, startedDesktopApp: true);
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        var act = () => CreateSut().ExecuteAsync(CreateRequest(ProjectType.Console), cancellation.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        AssertNoPortCalls();
    }

    private ScaffoldOrchestrator CreateSut() => new(_toolValidator, _preparer, _materializer, _finalizer, _launcher);

    private static ScaffoldRequest CreateRequest(ProjectType projectType, bool forceOverwrite = false) =>
        ScaffoldRequest.Create(projectType, RepositoryName.Create("repo").Value, WorkingDirectory, forceOverwrite).Value;

    private void ArrangeHappyPath(RepositoryProvisioningMode mode, bool committedChanges, bool startedDesktopApp)
    {
        _toolValidator
            .ValidateRequiredToolsAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new ToolValidationResult(RequiredTools.All, [])));
        _preparer
            .PrepareRepositoryAsync(Arg.Any<RepositoryName>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(Result<RepositoryPreparationResult>.Success(
                new RepositoryPreparationResult(RepositoryDirectory, RepositorySlug, mode))));
        _materializer
            .MaterializeMissingAsync(Arg.Any<TemplateManifest>(), Arg.Any<TemplateRenderContext>(), Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(Result<TemplateMaterializationResult>.Success(
                new TemplateMaterializationResult(_writtenFiles, _skippedFiles))));
        _finalizer
            .FinalizeIdempotentlyAsync(Arg.Any<string>(), Arg.Any<IReadOnlyList<WorkflowLabelDefinition>>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(Result<RepositoryFinalizationResult>.Success(new RepositoryFinalizationResult(committedChanges))));
        _launcher
            .LaunchAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(Result<T3LaunchOutcome>.Success(new T3LaunchOutcome(startedDesktopApp, Reminder))));
    }

    private void ArrangeThrow(Port port, Exception exception)
    {
        switch (port)
        {
            case Port.ToolValidator:
                _toolValidator
                    .ValidateRequiredToolsAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>())
                    .ThrowsAsync(exception);
                break;
            case Port.RepositoryPreparer:
                _preparer
                    .PrepareRepositoryAsync(Arg.Any<RepositoryName>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
                    .ThrowsAsync(exception);
                break;
            case Port.TemplateMaterializer:
                _materializer
                    .MaterializeMissingAsync(Arg.Any<TemplateManifest>(), Arg.Any<TemplateRenderContext>(), Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
                    .ThrowsAsync(exception);
                break;
            case Port.RepositoryFinalizer:
                _finalizer
                    .FinalizeIdempotentlyAsync(Arg.Any<string>(), Arg.Any<IReadOnlyList<WorkflowLabelDefinition>>(), Arg.Any<CancellationToken>())
                    .ThrowsAsync(exception);
                break;
            default:
                _launcher
                    .LaunchAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
                    .ThrowsAsync(exception);
                break;
        }
    }

    private IEnumerable<NSubstitute.Core.ICall> ReceivedCallsOf(Port port) => port switch
    {
        Port.ToolValidator => _toolValidator.ReceivedCalls(),
        Port.RepositoryPreparer => _preparer.ReceivedCalls(),
        Port.TemplateMaterializer => _materializer.ReceivedCalls(),
        Port.RepositoryFinalizer => _finalizer.ReceivedCalls(),
        _ => _launcher.ReceivedCalls(),
    };

    private void AssertNoCallsAfter(Port port)
    {
        foreach (var later in Enum.GetValues<Port>().Where(candidate => candidate > port))
        {
            ReceivedCallsOf(later).Should().BeEmpty("'{0}' runs after '{1}' and must not be called", later, port);
        }
    }

    private void AssertNoPortCalls()
    {
        foreach (var port in Enum.GetValues<Port>())
        {
            ReceivedCallsOf(port).Should().BeEmpty("'{0}' must not be called", port);
        }
    }
}
