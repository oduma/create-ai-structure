using CreateAiStructure.Application.Launching;
using CreateAiStructure.Application.Provisioning;
using CreateAiStructure.Application.Templates;
using CreateAiStructure.Domain.Common;
using CreateAiStructure.Domain.Scaffolding;
using CreateAiStructure.Domain.Templates;
using CreateAiStructure.Domain.Tooling;
using CreateAiStructure.Domain.Workflow;

namespace CreateAiStructure.Application.Orchestration;

/// <summary>
/// Runs the unified, idempotent scaffolding pipeline as a strict, fail-fast sequence: validate the required tools,
/// prepare the repository (create, clone or sync it), materialize only the missing templates (optionally force-overwriting
/// existing templates when <see cref="ScaffoldRequest.ForceOverwrite"/> is set), finalize the repository idempotently
/// and launch T3 Code. The first failing step's <see cref="DomainError"/> is returned unchanged and no
/// later step runs. A run that writes no files still finalizes and launches.
/// </summary>
public sealed class ScaffoldOrchestrator : IScaffoldOrchestrator
{
    private readonly IToolValidator _toolValidator;
    private readonly IRepositoryPreparer _repositoryPreparer;
    private readonly IIncrementalTemplateMaterializer _templateMaterializer;
    private readonly IRepositoryFinalizer _repositoryFinalizer;
    private readonly IT3AppLauncher _t3AppLauncher;

    /// <summary>Initializes a new instance of the <see cref="ScaffoldOrchestrator"/> class.</summary>
    /// <param name="toolValidator">Checks that the required command-line tools are installed.</param>
    /// <param name="repositoryPreparer">Creates, clones or syncs the GitHub repository and reports the provisioning mode.</param>
    /// <param name="templateMaterializer">Renders and writes only the templates missing from the repository.</param>
    /// <param name="repositoryFinalizer">Ensures the workflow labels and commits and pushes any staged changes.</param>
    /// <param name="t3AppLauncher">Launches T3 Code for the scaffolded repository.</param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public ScaffoldOrchestrator(
        IToolValidator toolValidator,
        IRepositoryPreparer repositoryPreparer,
        IIncrementalTemplateMaterializer templateMaterializer,
        IRepositoryFinalizer repositoryFinalizer,
        IT3AppLauncher t3AppLauncher)
    {
        ArgumentNullException.ThrowIfNull(toolValidator);
        ArgumentNullException.ThrowIfNull(repositoryPreparer);
        ArgumentNullException.ThrowIfNull(templateMaterializer);
        ArgumentNullException.ThrowIfNull(repositoryFinalizer);
        ArgumentNullException.ThrowIfNull(t3AppLauncher);

        _toolValidator = toolValidator;
        _repositoryPreparer = repositoryPreparer;
        _templateMaterializer = templateMaterializer;
        _repositoryFinalizer = repositoryFinalizer;
        _t3AppLauncher = t3AppLauncher;
    }

    /// <inheritdoc />
    /// <exception cref="ArgumentNullException"><paramref name="request"/> is <see langword="null"/>.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> is cancelled.</exception>
    public async Task<Result<ScaffoldResult>> ExecuteAsync(
        ScaffoldRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        var tools = await _toolValidator.ValidateRequiredToolsAsync(RequiredTools.All, cancellationToken).ConfigureAwait(false);
        if (!tools.IsValid)
        {
            return Result<ScaffoldResult>.Failure(new DomainError(
                OrchestrationErrorCodes.MissingRequiredTools,
                $"Missing required tools on PATH: {string.Join(", ", tools.MissingTools)}. Install them and ensure they are available on PATH before retrying."));
        }

        var prepared = await _repositoryPreparer.PrepareRepositoryAsync(
            request.RepositoryName,
            request.WorkingDirectory,
            cancellationToken).ConfigureAwait(false);
        if (prepared.IsFailure)
        {
            return Result<ScaffoldResult>.Failure(prepared.Error);
        }

        var repositoryDirectory = prepared.Value.RepositoryDirectory;
        var manifest = TemplateManifest.For(request.ProjectType);
        var context = new TemplateRenderContext(request.RepositoryName, manifest, prepared.Value.RepositorySlug);

        var materialized = await _templateMaterializer.MaterializeMissingAsync(
            manifest,
            context,
            repositoryDirectory,
            request.ForceOverwrite,
            cancellationToken).ConfigureAwait(false);
        if (materialized.IsFailure)
        {
            return Result<ScaffoldResult>.Failure(materialized.Error);
        }

        var finalized = await _repositoryFinalizer.FinalizeIdempotentlyAsync(
            repositoryDirectory,
            WorkflowLabelCatalog.All,
            cancellationToken).ConfigureAwait(false);
        if (finalized.IsFailure)
        {
            return Result<ScaffoldResult>.Failure(finalized.Error);
        }

        var launch = await _t3AppLauncher.LaunchAsync(repositoryDirectory, cancellationToken).ConfigureAwait(false);
        if (launch.IsFailure)
        {
            return Result<ScaffoldResult>.Failure(launch.Error);
        }

        return Result<ScaffoldResult>.Success(new ScaffoldResult(
            repositoryDirectory,
            materialized.Value.WrittenFiles,
            launch.Value.StartedDesktopApp,
            launch.Value.ReminderMessage,
            prepared.Value.Mode,
            materialized.Value.SkippedFiles,
            finalized.Value.CommittedChanges,
            materialized.Value.OverwrittenFiles));
    }
}
