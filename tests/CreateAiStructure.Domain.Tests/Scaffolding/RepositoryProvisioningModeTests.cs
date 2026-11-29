using CreateAiStructure.Domain.Scaffolding;
using FluentAssertions;

namespace CreateAiStructure.Domain.Tests.Scaffolding;

public class RepositoryProvisioningModeTests
{
    public static TheoryData<RepositoryProvisioningMode, int> ExpectedValues => new()
    {
        { RepositoryProvisioningMode.Created, 0 },
        { RepositoryProvisioningMode.ClonedExistingRemote, 1 },
        { RepositoryProvisioningMode.UpdatedExistingLocal, 2 },
    };

    // ---- Integer values ----

    [Theory]
    [MemberData(nameof(ExpectedValues))]
    public void Each_member_has_its_exact_integer_value(RepositoryProvisioningMode mode, int expected)
    {
        ((int)mode).Should().Be(expected);
    }

    // ---- Members ----

    [Fact]
    public void GetValues_contains_exactly_the_three_members_in_declaration_order()
    {
        var values = Enum.GetValues<RepositoryProvisioningMode>();

        values.Should().HaveCount(3);
        values.Should().ContainInOrder(
            RepositoryProvisioningMode.Created,
            RepositoryProvisioningMode.ClonedExistingRemote,
            RepositoryProvisioningMode.UpdatedExistingLocal);
    }

    [Fact]
    public void GetNames_returns_the_exact_member_names_in_declaration_order()
    {
        Enum.GetNames<RepositoryProvisioningMode>().Should().Equal(
            "Created", "ClonedExistingRemote", "UpdatedExistingLocal");
    }

    // ---- Default ----

    [Fact]
    public void Default_value_is_Created()
    {
        default(RepositoryProvisioningMode).Should().Be(RepositoryProvisioningMode.Created);
    }

    // ---- Undefined values ----

    [Theory]
    [InlineData(3)]
    [InlineData(-1)]
    public void IsDefined_is_false_for_out_of_range_values(int rawValue)
    {
        Enum.IsDefined((RepositoryProvisioningMode)rawValue).Should().BeFalse();
    }

    // ---- Location ----

    [Fact]
    public void Enum_lives_in_the_domain_scaffolding_namespace_and_assembly()
    {
        var type = typeof(RepositoryProvisioningMode);

        type.Namespace.Should().Be("CreateAiStructure.Domain.Scaffolding");
        type.Assembly.GetName().Name.Should().Be("CreateAiStructure.Domain");
        type.IsPublic.Should().BeTrue();
    }
}
