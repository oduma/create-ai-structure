using CreateAiStructure.Cli.Parsing;
using FluentAssertions;

namespace CreateAiStructure.Cli.Tests.Parsing;

public class CliErrorCodesTests
{
    [Fact]
    public void Error_codes_match_the_specification()
    {
        CliErrorCodes.UnexpectedError.Should().Be("Cli.UnexpectedError");
        CliErrorCodes.MissingRequiredOptions.Should().Be("Cli.MissingRequiredOptions");
        CliErrorCodes.MissingRequiredOption.Should().Be("Cli.MissingRequiredOption");
        CliErrorCodes.MissingOptionValue.Should().Be("Cli.MissingOptionValue");
        CliErrorCodes.DuplicateOption.Should().Be("Cli.DuplicateOption");
        CliErrorCodes.UnknownArgument.Should().Be("Cli.UnknownArgument");
    }

    [Fact]
    public void Invalid_option_value_code_matches_the_specification()
    {
        CliErrorCodes.InvalidOptionValue.Should().Be("Cli.InvalidOptionValue");
    }
}
