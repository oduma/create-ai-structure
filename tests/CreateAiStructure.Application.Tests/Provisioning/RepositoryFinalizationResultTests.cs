using CreateAiStructure.Application.Provisioning;
using FluentAssertions;

namespace CreateAiStructure.Application.Tests.Provisioning;

public class RepositoryFinalizationResultTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Constructor_exposes_committed_changes(bool committedChanges)
    {
        var result = new RepositoryFinalizationResult(committedChanges);

        result.CommittedChanges.Should().Be(committedChanges);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Results_with_the_same_values_are_equal(bool committedChanges)
    {
        var first = new RepositoryFinalizationResult(committedChanges);
        var second = new RepositoryFinalizationResult(committedChanges);

        first.Should().Be(second);
        (first == second).Should().BeTrue();
        first.GetHashCode().Should().Be(second.GetHashCode());
    }

    [Fact]
    public void Results_with_different_values_are_not_equal()
    {
        var first = new RepositoryFinalizationResult(true);
        var second = new RepositoryFinalizationResult(false);

        first.Should().NotBe(second);
        (first != second).Should().BeTrue();
    }
}
