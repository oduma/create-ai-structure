using CreateAiStructure.Cli.Parsing;
using CreateAiStructure.Domain.Scaffolding;
using FluentAssertions;

namespace CreateAiStructure.Cli.Tests.Parsing;

public class CliUsageTests
{
    [Fact]
    public void Text_starts_with_the_synopsis()
    {
        CliUsage.Text.Should().StartWith(
            "Usage: create-ai-structure --type <webApp|api|console|MAUI> --repo <repository-name>");
    }

    [Fact]
    public void Text_starts_with_the_synopsis_including_the_optional_force_overwrite_flag()
    {
        CliUsage.Text.Should().StartWith(
            "Usage: create-ai-structure --type <webApp|api|console|MAUI> --repo <repository-name> [--force-overwrite [true|false]]");
    }

    [Theory]
    [InlineData("--type")]
    [InlineData("--repo")]
    [InlineData("-h|--help")]
    [InlineData("-v|--version")]
    [InlineData("--type=")]
    [InlineData("--repo=")]
    [InlineData("--force-overwrite")]
    [InlineData("--force-overwrite=")]
    public void Text_lists_every_flag(string flag)
    {
        CliUsage.Text.Should().Contain(flag);
    }

    [Fact]
    public void Text_documents_the_force_overwrite_option_in_the_options_section()
    {
        var options = OptionsSection();

        options.Should().Contain("--force-overwrite [true|false]");
        options.Should().Contain("--force-overwrite=<true|false>");
    }

    [Fact]
    public void Text_explains_that_force_overwrite_overwrites_existing_template_files_and_defaults_to_false()
    {
        var options = OptionsSection();
        var forceOverwriteDescription = options[options.IndexOf("--force-overwrite [true|false]", StringComparison.Ordinal)..];

        forceOverwriteDescription.Should().ContainEquivalentOf("overwrite");
        forceOverwriteDescription.Should().ContainEquivalentOf("existing template files");
        forceOverwriteDescription.Should().ContainEquivalentOf("default");
        forceOverwriteDescription.Should().Contain("false");
    }

    private static string OptionsSection()
    {
        var text = CliUsage.Text;
        var start = text.IndexOf("Options:", StringComparison.Ordinal);
        var end = text.IndexOf("Supported project types:", StringComparison.Ordinal);
        start.Should().BeGreaterThanOrEqualTo(0);
        end.Should().BeGreaterThan(start);
        return text[start..end];
    }

    [Fact]
    public void Text_describes_the_repo_flag_as_create_or_update()
    {
        CliUsage.Text.Should().Contain(
            "--repo <name>     The name of the repository to create or update. Also accepts --repo=<name>.");
        CliUsage.Text.Should().NotContain("The name of the repository to create. ");
    }

    [Fact]
    public void Text_preserves_the_other_option_descriptions()
    {
        CliUsage.Text.Should().ContainAll(
            "--type <type>     The project type to scaffold (case-insensitive). Also accepts --type=<type>.",
            "-h|--help         Show this help text and exit.",
            "-v|--version      Show the tool version and exit.");
    }

    [Fact]
    public void Text_lists_every_supported_project_type()
    {
        CliUsage.Text.Should().ContainAll(ProjectType.All.Select(type => type.CanonicalName));
        CliUsage.Text.Should().Contain("webApp, api, console, MAUI");
    }

    [Fact]
    public void Text_includes_an_example()
    {
        CliUsage.Text.Should().Contain("Example:")
            .And.Contain("create-ai-structure --type webApp --repo my-app");
    }
}
