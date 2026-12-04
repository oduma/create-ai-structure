using CreateAiStructure.Application.Templates;
using CreateAiStructure.Domain.Common;
using CreateAiStructure.Domain.Scaffolding;
using CreateAiStructure.Domain.Templates;
using FluentAssertions;
using NSubstitute;

namespace CreateAiStructure.Application.Tests.Templates;

public class TemplateContractTests
{
    private static TemplateManifest Manifest() => TemplateManifest.For(ProjectType.Api);

    private static TemplateRenderContext Context() =>
        new(RepositoryName.Create("repo").Value, Manifest());

    [Fact]
    public async Task Template_resource_provider_is_mockable()
    {
        var provider = Substitute.For<ITemplateResourceProvider>();
        var expected = Result<string>.Success("# {{REPOSITORY_NAME}}");
        IReadOnlyCollection<string> available = ["CLAUDE.md", "AGENTS.md"];
        using var cancellation = new CancellationTokenSource();
        provider.ReadTemplateAsync("CLAUDE.md", cancellation.Token).Returns(Task.FromResult(expected));
        provider.ReadTemplateAsync("AGENTS.md").Returns(Task.FromResult(expected));
        provider.ListAvailableTemplates().Returns(available);

        var withToken = await provider.ReadTemplateAsync("CLAUDE.md", cancellation.Token);
        var withDefault = await provider.ReadTemplateAsync("AGENTS.md");
        var listed = provider.ListAvailableTemplates();

        withToken.Should().BeSameAs(expected);
        withDefault.Should().BeSameAs(expected);
        listed.Should().BeSameAs(available);
        _ = provider.Received(1).ReadTemplateAsync("CLAUDE.md", cancellation.Token);
        _ = provider.Received(1).ReadTemplateAsync("AGENTS.md");
        provider.Received(1).ListAvailableTemplates();
    }

    [Fact]
    public void Template_renderer_is_mockable()
    {
        var renderer = Substitute.For<ITemplateRenderer>();
        var context = Context();
        renderer.Render("template", context).Returns("rendered");

        var actual = renderer.Render("template", context);

        actual.Should().Be("rendered");
        renderer.Received(1).Render("template", context);
    }

    [Fact]
    public async Task Template_materializer_is_mockable()
    {
        var materializer = Substitute.For<ITemplateMaterializer>();
        var manifest = Manifest();
        var context = Context();
        IReadOnlyList<string> written = [@"C:\work\repo\CLAUDE.md"];
        var expected = Result<IReadOnlyList<string>>.Success(written);
        using var cancellation = new CancellationTokenSource();
        materializer.MaterializeAsync(manifest, context, @"C:\work\repo", cancellation.Token)
            .Returns(Task.FromResult(expected));
        materializer.MaterializeAsync(manifest, context, @"C:\work\other")
            .Returns(Task.FromResult(expected));

        var withToken = await materializer.MaterializeAsync(manifest, context, @"C:\work\repo", cancellation.Token);
        var withDefault = await materializer.MaterializeAsync(manifest, context, @"C:\work\other");

        withToken.Should().BeSameAs(expected);
        withDefault.Should().BeSameAs(expected);
        _ = materializer.Received(1).MaterializeAsync(manifest, context, @"C:\work\repo", cancellation.Token);
        _ = materializer.Received(1).MaterializeAsync(manifest, context, @"C:\work\other");
    }

    [Fact]
    public async Task Incremental_template_materializer_is_mockable()
    {
        var materializer = Substitute.For<IIncrementalTemplateMaterializer>();
        var manifest = Manifest();
        var context = Context();
        var expected = Result<TemplateMaterializationResult>.Success(
            new TemplateMaterializationResult([@"C:\work\repo\CLAUDE.md"], [@"C:\work\repo\AGENTS.md"]));
        using var cancellation = new CancellationTokenSource();
        materializer.MaterializeMissingAsync(manifest, context, @"C:\work\repo", cancellation.Token)
            .Returns(Task.FromResult(expected));
        materializer.MaterializeMissingAsync(manifest, context, @"C:\work\other")
            .Returns(Task.FromResult(expected));

        var withToken = await materializer.MaterializeMissingAsync(
            manifest, context, @"C:\work\repo", cancellation.Token);
        var withDefault = await materializer.MaterializeMissingAsync(manifest, context, @"C:\work\other");

        withToken.Should().BeSameAs(expected);
        withDefault.Should().BeSameAs(expected);
        _ = materializer.Received(1).MaterializeMissingAsync(manifest, context, @"C:\work\repo", cancellation.Token);
        _ = materializer.Received(1).MaterializeMissingAsync(manifest, context, @"C:\work\other");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Incremental_template_materializer_force_overwrite_overload_is_mockable(bool forceOverwrite)
    {
        var materializer = Substitute.For<IIncrementalTemplateMaterializer>();
        var manifest = Manifest();
        var context = Context();
        IReadOnlyList<string> written = [@"C:\work\repo\CLAUDE.md", @"C:\work\repo\AGENTS.md"];
        IReadOnlyList<string> overwritten = [@"C:\work\repo\AGENTS.md"];
        var expected = Result<TemplateMaterializationResult>.Success(
            new TemplateMaterializationResult(written, [], overwritten));
        using var cancellation = new CancellationTokenSource();
        materializer.MaterializeMissingAsync(manifest, context, @"C:\work\repo", forceOverwrite, cancellation.Token)
            .Returns(Task.FromResult(expected));
        materializer.MaterializeMissingAsync(manifest, context, @"C:\work\other", forceOverwrite)
            .Returns(Task.FromResult(expected));

        var withToken = await materializer.MaterializeMissingAsync(
            manifest, context, @"C:\work\repo", forceOverwrite, cancellation.Token);
        var withDefault = await materializer.MaterializeMissingAsync(manifest, context, @"C:\work\other", forceOverwrite);
        var otherFlag = await materializer.MaterializeMissingAsync(
            manifest, context, @"C:\work\repo", !forceOverwrite, cancellation.Token);

        withToken.Should().BeSameAs(expected);
        withDefault.Should().BeSameAs(expected);
        withToken.Value.OverwrittenFiles.Should().BeSameAs(overwritten);
        otherFlag.Should().NotBeSameAs(expected);
        _ = materializer.Received(1).MaterializeMissingAsync(
            manifest, context, @"C:\work\repo", forceOverwrite, cancellation.Token);
        _ = materializer.Received(1).MaterializeMissingAsync(manifest, context, @"C:\work\other", forceOverwrite);
        _ = materializer.Received(1).MaterializeMissingAsync(
            manifest, context, @"C:\work\repo", !forceOverwrite, cancellation.Token);
        _ = materializer.DidNotReceive().MaterializeMissingAsync(
            Arg.Any<TemplateManifest>(), Arg.Any<TemplateRenderContext>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Incremental_template_materializer_overloads_are_configured_independently()
    {
        var materializer = Substitute.For<IIncrementalTemplateMaterializer>();
        var manifest = Manifest();
        var context = Context();
        var fourParam = Result<TemplateMaterializationResult>.Success(
            new TemplateMaterializationResult([], [@"C:\work\repo\CLAUDE.md"]));
        var fiveParam = Result<TemplateMaterializationResult>.Success(
            new TemplateMaterializationResult([@"C:\work\repo\CLAUDE.md"], [], [@"C:\work\repo\CLAUDE.md"]));
        materializer.MaterializeMissingAsync(manifest, context, @"C:\work\repo").Returns(Task.FromResult(fourParam));
        materializer.MaterializeMissingAsync(manifest, context, @"C:\work\repo", true).Returns(Task.FromResult(fiveParam));

        var viaFour = await materializer.MaterializeMissingAsync(manifest, context, @"C:\work\repo");
        var viaFive = await materializer.MaterializeMissingAsync(manifest, context, @"C:\work\repo", true);

        viaFour.Should().BeSameAs(fourParam);
        viaFive.Should().BeSameAs(fiveParam);
        _ = materializer.Received(1).MaterializeMissingAsync(manifest, context, @"C:\work\repo");
        _ = materializer.Received(1).MaterializeMissingAsync(manifest, context, @"C:\work\repo", true);
    }
}
