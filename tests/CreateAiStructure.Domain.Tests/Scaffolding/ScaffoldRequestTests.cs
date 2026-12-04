using CreateAiStructure.Domain.Scaffolding;
using FluentAssertions;

namespace CreateAiStructure.Domain.Tests.Scaffolding;

public class ScaffoldRequestTests
{
    private const string ValidWorkingDirectory = @"C:\work";

    public static TheoryData<string?> BlankDirectories => new()
    {
        null,
        "",
        " ",
        "   ",
        "\t",
        "\r\n",
    };

    public static TheoryData<string, bool> ProjectTypesWithForceOverwrite
    {
        get
        {
            var data = new TheoryData<string, bool>();
            foreach (var projectType in ProjectType.All)
            {
                data.Add(projectType.CanonicalName, false);
                data.Add(projectType.CanonicalName, true);
            }

            return data;
        }
    }

    public static TheoryData<string?, bool> BlankDirectoriesWithForceOverwrite
    {
        get
        {
            var data = new TheoryData<string?, bool>();
            foreach (string? directory in BlankDirectories)
            {
                data.Add(directory, false);
                data.Add(directory, true);
            }

            return data;
        }
    }

    private static RepositoryName ValidRepositoryName() => RepositoryName.Create("my-repo").Value;

    // ---- Create: success ----

    [Fact]
    public void Create_succeeds_and_exposes_values()
    {
        var repositoryName = ValidRepositoryName();

        var result = ScaffoldRequest.Create(ProjectType.Api, repositoryName, ValidWorkingDirectory);

        result.IsSuccess.Should().BeTrue();
        result.Value.ProjectType.Should().BeSameAs(ProjectType.Api);
        result.Value.RepositoryName.Should().BeSameAs(repositoryName);
        result.Value.WorkingDirectory.Should().Be(ValidWorkingDirectory);
    }

    [Fact]
    public void Create_succeeds_for_every_project_type()
    {
        foreach (var projectType in ProjectType.All)
        {
            var result = ScaffoldRequest.Create(projectType, ValidRepositoryName(), ValidWorkingDirectory);

            result.IsSuccess.Should().BeTrue();
            result.Value.ProjectType.Should().Be(projectType);
        }
    }

    [Fact]
    public void Create_stores_working_directory_as_given()
    {
        var result = ScaffoldRequest.Create(ProjectType.Console, ValidRepositoryName(), " relative/dir ");

        result.IsSuccess.Should().BeTrue();
        result.Value.WorkingDirectory.Should().Be(" relative/dir ");
    }

    [Fact]
    public void Create_does_not_check_the_filesystem()
    {
        var missing = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "does-not-exist");

        var result = ScaffoldRequest.Create(ProjectType.Maui, ValidRepositoryName(), missing);

        result.IsSuccess.Should().BeTrue();
        result.Value.WorkingDirectory.Should().Be(missing);
    }

    // ---- Create: failure ----

    [Fact]
    public void Create_fails_when_project_type_is_null()
    {
        var result = ScaffoldRequest.Create(null, ValidRepositoryName(), ValidWorkingDirectory);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("ScaffoldRequest.ProjectTypeRequired");
        result.Error.Message.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void Create_fails_when_repository_name_is_null()
    {
        var result = ScaffoldRequest.Create(ProjectType.WebApp, null, ValidWorkingDirectory);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("ScaffoldRequest.RepositoryNameRequired");
        result.Error.Message.Should().NotBeNullOrWhiteSpace();
    }

    [Theory]
    [MemberData(nameof(BlankDirectories))]
    public void Create_fails_when_working_directory_is_blank(string? workingDirectory)
    {
        var result = ScaffoldRequest.Create(ProjectType.WebApp, ValidRepositoryName(), workingDirectory);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("ScaffoldRequest.WorkingDirectoryRequired");
        result.Error.Message.Should().NotBeNullOrWhiteSpace();
    }

    // ---- Create: ForceOverwrite ----

    [Fact]
    public void Create_with_three_arguments_defaults_force_overwrite_to_false()
    {
        var result = ScaffoldRequest.Create(ProjectType.Api, ValidRepositoryName(), ValidWorkingDirectory);

        result.IsSuccess.Should().BeTrue();
        result.Value.ForceOverwrite.Should().BeFalse();
    }

    [Theory]
    [MemberData(nameof(ProjectTypesWithForceOverwrite))]
    public void Create_exposes_force_overwrite_for_every_project_type(string projectTypeName, bool forceOverwrite)
    {
        var projectType = ProjectType.Parse(projectTypeName).Value;
        var repositoryName = ValidRepositoryName();

        var result = ScaffoldRequest.Create(projectType, repositoryName, ValidWorkingDirectory, forceOverwrite);

        result.IsSuccess.Should().BeTrue();
        result.Value.ForceOverwrite.Should().Be(forceOverwrite);
        result.Value.ProjectType.Should().BeSameAs(projectType);
        result.Value.RepositoryName.Should().BeSameAs(repositoryName);
        result.Value.WorkingDirectory.Should().Be(ValidWorkingDirectory);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Create_fails_when_project_type_is_null_regardless_of_force_overwrite(bool forceOverwrite)
    {
        var result = ScaffoldRequest.Create(null, ValidRepositoryName(), ValidWorkingDirectory, forceOverwrite);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("ScaffoldRequest.ProjectTypeRequired");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Create_fails_when_repository_name_is_null_regardless_of_force_overwrite(bool forceOverwrite)
    {
        var result = ScaffoldRequest.Create(ProjectType.WebApp, null, ValidWorkingDirectory, forceOverwrite);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("ScaffoldRequest.RepositoryNameRequired");
    }

    [Theory]
    [MemberData(nameof(BlankDirectoriesWithForceOverwrite))]
    public void Create_fails_when_working_directory_is_blank_regardless_of_force_overwrite(
        string? workingDirectory, bool forceOverwrite)
    {
        var result = ScaffoldRequest.Create(ProjectType.WebApp, ValidRepositoryName(), workingDirectory, forceOverwrite);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("ScaffoldRequest.WorkingDirectoryRequired");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Create_reports_project_type_first_when_all_inputs_are_missing(bool forceOverwrite)
    {
        var result = ScaffoldRequest.Create(null, null, null, forceOverwrite);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("ScaffoldRequest.ProjectTypeRequired");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Create_reports_repository_name_before_working_directory(bool forceOverwrite)
    {
        var result = ScaffoldRequest.Create(ProjectType.Console, null, " ", forceOverwrite);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("ScaffoldRequest.RepositoryNameRequired");
    }
}
