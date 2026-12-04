using CreateAiStructure.Application.Orchestration;
using CreateAiStructure.Domain.Scaffolding;
using FluentAssertions;

namespace CreateAiStructure.Application.Tests.Orchestration;

public class ScaffoldResultTests
{
    [Fact]
    public void Constructor_exposes_values()
    {
        IReadOnlyList<string> files = [@"C:\work\repo\CLAUDE.md"];

        var result = new ScaffoldResult(@"C:\work\repo", files, true, "Import the repository in T3 Code.");

        result.RepositoryDirectory.Should().Be(@"C:\work\repo");
        result.MaterializedFiles.Should().BeSameAs(files);
        result.StartedT3DesktopApp.Should().BeTrue();
        result.T3ImportReminder.Should().Be("Import the repository in T3 Code.");
    }

    [Fact]
    public void Results_with_the_same_values_are_equal()
    {
        IReadOnlyList<string> files = [@"C:\work\repo\CLAUDE.md"];

        var first = new ScaffoldResult(@"C:\work\repo", files, false, "reminder");
        var second = new ScaffoldResult(@"C:\work\repo", files, false, "reminder");

        first.Should().Be(second);
        (first == second).Should().BeTrue();
        first.GetHashCode().Should().Be(second.GetHashCode());
    }

    [Fact]
    public void Four_parameter_constructor_defaults_new_properties()
    {
        IReadOnlyList<string> files = [@"C:\work\repo\CLAUDE.md"];

        var result = new ScaffoldResult(@"C:\work\repo", files, true, "reminder");

        result.ProvisioningMode.Should().Be(RepositoryProvisioningMode.Created);
        result.SkippedFiles.Should().NotBeNull().And.BeEmpty();
        result.CommittedChanges.Should().BeTrue();
    }

    [Fact]
    public void Four_parameter_results_with_the_same_values_are_equal()
    {
        IReadOnlyList<string> files = [@"C:\work\repo\CLAUDE.md"];

        var first = new ScaffoldResult(@"C:\work\repo", files, true, "reminder");
        var second = new ScaffoldResult(@"C:\work\repo", files, true, "reminder");

        first.Equals(second).Should().BeTrue();
        (first == second).Should().BeTrue();
        first.GetHashCode().Should().Be(second.GetHashCode());
    }

    [Theory]
    [InlineData(RepositoryProvisioningMode.Created, true)]
    [InlineData(RepositoryProvisioningMode.Created, false)]
    [InlineData(RepositoryProvisioningMode.ClonedExistingRemote, true)]
    [InlineData(RepositoryProvisioningMode.ClonedExistingRemote, false)]
    [InlineData(RepositoryProvisioningMode.UpdatedExistingLocal, true)]
    [InlineData(RepositoryProvisioningMode.UpdatedExistingLocal, false)]
    public void Seven_parameter_constructor_exposes_all_values(
        RepositoryProvisioningMode mode,
        bool committedChanges)
    {
        IReadOnlyList<string> files = [@"C:\work\repo\CLAUDE.md"];
        IReadOnlyList<string> skipped = [@"C:\work\repo\AGENTS.md"];

        var result = new ScaffoldResult(
            @"C:\work\repo", files, false, "reminder", mode, skipped, committedChanges);

        result.RepositoryDirectory.Should().Be(@"C:\work\repo");
        result.MaterializedFiles.Should().BeSameAs(files);
        result.StartedT3DesktopApp.Should().BeFalse();
        result.T3ImportReminder.Should().Be("reminder");
        result.ProvisioningMode.Should().Be(mode);
        result.SkippedFiles.Should().BeSameAs(skipped);
        result.CommittedChanges.Should().Be(committedChanges);
    }

    [Fact]
    public void Seven_parameter_constructor_rejects_null_skipped_files()
    {
        IReadOnlyList<string> files = [@"C:\work\repo\CLAUDE.md"];

        var act = () => new ScaffoldResult(
            @"C:\work\repo", files, true, "reminder", RepositoryProvisioningMode.Created, null!, true);

        act.Should().Throw<ArgumentNullException>().Which.ParamName.Should().Be("SkippedFiles");
    }

    [Fact]
    public void Seven_parameter_constructor_rejects_undefined_provisioning_mode()
    {
        IReadOnlyList<string> files = [@"C:\work\repo\CLAUDE.md"];

        var act = () => new ScaffoldResult(
            @"C:\work\repo", files, true, "reminder", (RepositoryProvisioningMode)999, [], true);

        act.Should().Throw<ArgumentOutOfRangeException>().Which.ParamName.Should().Be("ProvisioningMode");
    }

    [Fact]
    public void Seven_parameter_results_with_the_same_values_are_equal()
    {
        IReadOnlyList<string> files = [@"C:\work\repo\CLAUDE.md"];
        IReadOnlyList<string> skipped = [@"C:\work\repo\AGENTS.md"];

        var first = new ScaffoldResult(
            @"C:\work\repo", files, true, "reminder", RepositoryProvisioningMode.ClonedExistingRemote, skipped, false);
        var second = new ScaffoldResult(
            @"C:\work\repo", files, true, "reminder", RepositoryProvisioningMode.ClonedExistingRemote, skipped, false);

        first.Equals(second).Should().BeTrue();
        (first == second).Should().BeTrue();
        first.GetHashCode().Should().Be(second.GetHashCode());
    }

    [Fact]
    public void Results_with_different_provisioning_modes_are_not_equal()
    {
        IReadOnlyList<string> files = [@"C:\work\repo\CLAUDE.md"];
        IReadOnlyList<string> skipped = [];

        var first = new ScaffoldResult(
            @"C:\work\repo", files, true, "reminder", RepositoryProvisioningMode.Created, skipped, true);
        var second = new ScaffoldResult(
            @"C:\work\repo", files, true, "reminder", RepositoryProvisioningMode.UpdatedExistingLocal, skipped, true);

        first.Should().NotBe(second);
        (first != second).Should().BeTrue();
    }

    [Fact]
    public void Results_with_different_skipped_files_are_not_equal()
    {
        IReadOnlyList<string> files = [@"C:\work\repo\CLAUDE.md"];
        IReadOnlyList<string> firstSkipped = [@"C:\work\repo\AGENTS.md"];
        IReadOnlyList<string> secondSkipped = [@"C:\work\repo\AGENTS.md"];

        var first = new ScaffoldResult(
            @"C:\work\repo", files, true, "reminder", RepositoryProvisioningMode.Created, firstSkipped, true);
        var second = new ScaffoldResult(
            @"C:\work\repo", files, true, "reminder", RepositoryProvisioningMode.Created, secondSkipped, true);

        first.Should().NotBe(second);
        (first != second).Should().BeTrue();
    }

    [Fact]
    public void Results_with_different_committed_changes_are_not_equal()
    {
        IReadOnlyList<string> files = [@"C:\work\repo\CLAUDE.md"];
        IReadOnlyList<string> skipped = [];

        var first = new ScaffoldResult(
            @"C:\work\repo", files, true, "reminder", RepositoryProvisioningMode.Created, skipped, true);
        var second = new ScaffoldResult(
            @"C:\work\repo", files, true, "reminder", RepositoryProvisioningMode.Created, skipped, false);

        first.Should().NotBe(second);
        (first != second).Should().BeTrue();
    }

    [Fact]
    public void Four_parameter_constructor_defaults_overwritten_files_to_empty()
    {
        var result = new ScaffoldResult(@"C:\work\repo", [@"C:\work\repo\CLAUDE.md"], true, "reminder");

        result.OverwrittenFiles.Should().NotBeNull().And.BeEmpty();
    }

    [Fact]
    public void Seven_parameter_constructor_defaults_overwritten_files_to_empty()
    {
        IReadOnlyList<string> skipped = [@"C:\work\repo\AGENTS.md"];

        var result = new ScaffoldResult(
            @"C:\work\repo", [@"C:\work\repo\CLAUDE.md"], true, "reminder",
            RepositoryProvisioningMode.UpdatedExistingLocal, skipped, false);

        result.ProvisioningMode.Should().Be(RepositoryProvisioningMode.UpdatedExistingLocal);
        result.SkippedFiles.Should().BeSameAs(skipped);
        result.CommittedChanges.Should().BeFalse();
        result.OverwrittenFiles.Should().NotBeNull().And.BeEmpty();
    }

    [Theory]
    [InlineData(RepositoryProvisioningMode.Created, true)]
    [InlineData(RepositoryProvisioningMode.ClonedExistingRemote, false)]
    [InlineData(RepositoryProvisioningMode.UpdatedExistingLocal, true)]
    public void Eight_parameter_constructor_exposes_all_values(
        RepositoryProvisioningMode mode,
        bool committedChanges)
    {
        IReadOnlyList<string> files = [@"C:\work\repo\CLAUDE.md", @"C:\work\repo\README.md"];
        IReadOnlyList<string> skipped = [@"C:\work\repo\AGENTS.md"];
        IReadOnlyList<string> overwritten = [@"C:\work\repo\CLAUDE.md"];

        var result = new ScaffoldResult(
            @"C:\work\repo", files, true, "reminder", mode, skipped, committedChanges, overwritten);

        result.RepositoryDirectory.Should().Be(@"C:\work\repo");
        result.MaterializedFiles.Should().BeSameAs(files);
        result.StartedT3DesktopApp.Should().BeTrue();
        result.T3ImportReminder.Should().Be("reminder");
        result.ProvisioningMode.Should().Be(mode);
        result.SkippedFiles.Should().BeSameAs(skipped);
        result.CommittedChanges.Should().Be(committedChanges);
        result.OverwrittenFiles.Should().BeSameAs(overwritten);
    }

    [Fact]
    public void Eight_parameter_constructor_rejects_null_overwritten_files()
    {
        var act = () => new ScaffoldResult(
            @"C:\work\repo", [], true, "reminder", RepositoryProvisioningMode.Created, [], true, null!);

        act.Should().Throw<ArgumentNullException>().Which.ParamName.Should().Be("OverwrittenFiles");
    }

    [Fact]
    public void Eight_parameter_constructor_rejects_null_skipped_files()
    {
        var act = () => new ScaffoldResult(
            @"C:\work\repo", [], true, "reminder", RepositoryProvisioningMode.Created, null!, true, []);

        act.Should().Throw<ArgumentNullException>().Which.ParamName.Should().Be("SkippedFiles");
    }

    [Fact]
    public void Eight_parameter_constructor_rejects_undefined_provisioning_mode()
    {
        var act = () => new ScaffoldResult(
            @"C:\work\repo", [], true, "reminder", (RepositoryProvisioningMode)999, [], true, []);

        act.Should().Throw<ArgumentOutOfRangeException>().Which.ParamName.Should().Be("ProvisioningMode");
    }

    [Fact]
    public void Eight_parameter_results_with_the_same_values_are_equal()
    {
        IReadOnlyList<string> files = [@"C:\work\repo\CLAUDE.md"];
        IReadOnlyList<string> skipped = [];
        IReadOnlyList<string> overwritten = [@"C:\work\repo\CLAUDE.md"];

        var first = new ScaffoldResult(
            @"C:\work\repo", files, true, "reminder", RepositoryProvisioningMode.UpdatedExistingLocal, skipped, true, overwritten);
        var second = new ScaffoldResult(
            @"C:\work\repo", files, true, "reminder", RepositoryProvisioningMode.UpdatedExistingLocal, skipped, true, overwritten);

        first.Equals(second).Should().BeTrue();
        (first == second).Should().BeTrue();
        first.GetHashCode().Should().Be(second.GetHashCode());
    }

    [Fact]
    public void Seven_and_eight_parameter_results_with_empty_overwritten_files_are_equal()
    {
        IReadOnlyList<string> files = [@"C:\work\repo\CLAUDE.md"];
        IReadOnlyList<string> skipped = [];

        var first = new ScaffoldResult(
            @"C:\work\repo", files, true, "reminder", RepositoryProvisioningMode.Created, skipped, true);
        var second = new ScaffoldResult(
            @"C:\work\repo", files, true, "reminder", RepositoryProvisioningMode.Created, skipped, true, Array.Empty<string>());

        (first == second).Should().BeTrue();
        first.GetHashCode().Should().Be(second.GetHashCode());
    }

    [Fact]
    public void Results_with_different_overwritten_files_are_not_equal()
    {
        IReadOnlyList<string> files = [@"C:\work\repo\CLAUDE.md"];
        IReadOnlyList<string> skipped = [];

        var first = new ScaffoldResult(
            @"C:\work\repo", files, true, "reminder", RepositoryProvisioningMode.UpdatedExistingLocal, skipped, true, [@"C:\work\repo\CLAUDE.md"]);
        var second = new ScaffoldResult(
            @"C:\work\repo", files, true, "reminder", RepositoryProvisioningMode.UpdatedExistingLocal, skipped, true);

        first.Should().NotBe(second);
        (first != second).Should().BeTrue();
        first.Equals(second).Should().BeFalse();
    }
}
