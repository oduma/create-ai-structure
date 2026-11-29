using CreateAiStructure.Application.Templates;
using FluentAssertions;

namespace CreateAiStructure.Application.Tests.Templates;

public class TemplateMaterializationResultTests
{
    [Fact]
    public void Constructor_rejects_null_written_files()
    {
        var act = () => new TemplateMaterializationResult(null!, []);

        act.Should().Throw<ArgumentNullException>().WithParameterName("WrittenFiles");
    }

    [Fact]
    public void Constructor_rejects_null_skipped_files()
    {
        var act = () => new TemplateMaterializationResult([], null!);

        act.Should().Throw<ArgumentNullException>().WithParameterName("SkippedFiles");
    }

    [Fact]
    public void Constructor_exposes_non_empty_values()
    {
        IReadOnlyList<string> written = [@"C:\work\repo\CLAUDE.md"];
        IReadOnlyList<string> skipped = [@"C:\work\repo\AGENTS.md"];

        var result = new TemplateMaterializationResult(written, skipped);

        result.WrittenFiles.Should().BeSameAs(written);
        result.SkippedFiles.Should().BeSameAs(skipped);
    }

    [Fact]
    public void Constructor_exposes_empty_values()
    {
        IReadOnlyList<string> written = [];
        IReadOnlyList<string> skipped = [];

        var result = new TemplateMaterializationResult(written, skipped);

        result.WrittenFiles.Should().BeSameAs(written);
        result.SkippedFiles.Should().BeSameAs(skipped);
    }

    [Fact]
    public void Results_with_the_same_values_are_equal()
    {
        IReadOnlyList<string> written = [@"C:\work\repo\CLAUDE.md"];
        IReadOnlyList<string> skipped = [@"C:\work\repo\AGENTS.md"];

        var first = new TemplateMaterializationResult(written, skipped);
        var second = new TemplateMaterializationResult(written, skipped);

        first.Should().Be(second);
        (first == second).Should().BeTrue();
        first.GetHashCode().Should().Be(second.GetHashCode());
    }

    [Fact]
    public void Results_with_different_written_files_are_not_equal()
    {
        IReadOnlyList<string> skipped = [@"C:\work\repo\AGENTS.md"];

        var first = new TemplateMaterializationResult([@"C:\work\repo\CLAUDE.md"], skipped);
        var second = new TemplateMaterializationResult([@"C:\work\repo\README.md"], skipped);

        first.Should().NotBe(second);
        (first != second).Should().BeTrue();
    }

    [Fact]
    public void Results_with_different_skipped_files_are_not_equal()
    {
        IReadOnlyList<string> written = [@"C:\work\repo\CLAUDE.md"];

        var first = new TemplateMaterializationResult(written, [@"C:\work\repo\AGENTS.md"]);
        var second = new TemplateMaterializationResult(written, [@"C:\work\repo\README.md"]);

        first.Should().NotBe(second);
        (first != second).Should().BeTrue();
    }
}
