using CreateAiStructure.Application.Provisioning;
using CreateAiStructure.Domain.Scaffolding;
using FluentAssertions;

namespace CreateAiStructure.Application.Tests.Provisioning;

public class RepositoryPreparationResultTests
{
    public static TheoryData<string> WhitespaceValues => new()
    {
        "",
        " ",
        "\t",
        "\r\n",
    };

    public static TheoryData<RepositoryProvisioningMode> Modes => new()
    {
        RepositoryProvisioningMode.Created,
        RepositoryProvisioningMode.ClonedExistingRemote,
        RepositoryProvisioningMode.UpdatedExistingLocal,
    };

    [Fact]
    public void Constructor_rejects_null_repository_directory()
    {
        var act = () => new RepositoryPreparationResult(null!, "owner/repo", RepositoryProvisioningMode.Created);

        act.Should().Throw<ArgumentNullException>().WithParameterName("RepositoryDirectory");
    }

    [Theory]
    [MemberData(nameof(WhitespaceValues))]
    public void Constructor_rejects_empty_or_whitespace_repository_directory(string repositoryDirectory)
    {
        var act = () => new RepositoryPreparationResult(repositoryDirectory, "owner/repo", RepositoryProvisioningMode.Created);

        act.Should().ThrowExactly<ArgumentException>().WithParameterName("RepositoryDirectory");
    }

    [Fact]
    public void Constructor_rejects_null_repository_slug()
    {
        var act = () => new RepositoryPreparationResult(@"C:\work\repo", null!, RepositoryProvisioningMode.Created);

        act.Should().Throw<ArgumentNullException>().WithParameterName("RepositorySlug");
    }

    [Theory]
    [MemberData(nameof(WhitespaceValues))]
    public void Constructor_rejects_empty_or_whitespace_repository_slug(string repositorySlug)
    {
        var act = () => new RepositoryPreparationResult(@"C:\work\repo", repositorySlug, RepositoryProvisioningMode.Created);

        act.Should().ThrowExactly<ArgumentException>().WithParameterName("RepositorySlug");
    }

    [Fact]
    public void Constructor_rejects_undefined_mode()
    {
        var act = () => new RepositoryPreparationResult(@"C:\work\repo", "owner/repo", (RepositoryProvisioningMode)999);

        act.Should().Throw<ArgumentOutOfRangeException>().WithParameterName("Mode");
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void Constructor_exposes_values(RepositoryProvisioningMode mode)
    {
        var result = new RepositoryPreparationResult(@"C:\work\repo", "owner/repo", mode);

        result.RepositoryDirectory.Should().Be(@"C:\work\repo");
        result.RepositorySlug.Should().Be("owner/repo");
        result.Mode.Should().Be(mode);
    }

    [Fact]
    public void Results_with_the_same_values_are_equal()
    {
        var first = new RepositoryPreparationResult(@"C:\work\repo", "owner/repo", RepositoryProvisioningMode.ClonedExistingRemote);
        var second = new RepositoryPreparationResult(@"C:\work\repo", "owner/repo", RepositoryProvisioningMode.ClonedExistingRemote);

        first.Should().Be(second);
        (first == second).Should().BeTrue();
        first.GetHashCode().Should().Be(second.GetHashCode());
    }

    [Fact]
    public void Results_with_different_repository_directories_are_not_equal()
    {
        var first = new RepositoryPreparationResult(@"C:\work\repo", "owner/repo", RepositoryProvisioningMode.Created);
        var second = new RepositoryPreparationResult(@"C:\other\repo", "owner/repo", RepositoryProvisioningMode.Created);

        first.Should().NotBe(second);
        (first != second).Should().BeTrue();
    }

    [Fact]
    public void Results_with_different_repository_slugs_are_not_equal()
    {
        var first = new RepositoryPreparationResult(@"C:\work\repo", "owner/repo", RepositoryProvisioningMode.Created);
        var second = new RepositoryPreparationResult(@"C:\work\repo", "other/repo", RepositoryProvisioningMode.Created);

        first.Should().NotBe(second);
        (first != second).Should().BeTrue();
    }

    [Fact]
    public void Results_with_different_modes_are_not_equal()
    {
        var first = new RepositoryPreparationResult(@"C:\work\repo", "owner/repo", RepositoryProvisioningMode.Created);
        var second = new RepositoryPreparationResult(@"C:\work\repo", "owner/repo", RepositoryProvisioningMode.UpdatedExistingLocal);

        first.Should().NotBe(second);
        (first != second).Should().BeTrue();
    }
}
