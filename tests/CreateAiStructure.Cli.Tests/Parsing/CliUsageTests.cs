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

    [Theory]
    [InlineData("--type")]
    [InlineData("--repo")]
    [InlineData("-h|--help")]
    [InlineData("-v|--version")]
    [InlineData("--type=")]
    [InlineData("--repo=")]
    public void Text_lists_every_flag(string flag)
    {
        CliUsage.Text.Should().Contain(flag);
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
