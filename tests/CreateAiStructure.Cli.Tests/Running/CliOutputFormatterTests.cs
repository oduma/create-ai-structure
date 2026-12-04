using CreateAiStructure.Application.Orchestration;
using CreateAiStructure.Domain.Common;
using CreateAiStructure.Domain.Scaffolding;
using FluentAssertions;

namespace CreateAiStructure.Cli.Tests.Running;

public class CliOutputFormatterTests
{
    private const string RepositoryDirectory = "/repos/demo";
    private const string Reminder = "Reminder text.";

    private static IReadOnlyList<string> Paths(int count, string prefix) =>
        Enumerable.Range(1, count).Select(index => $"{RepositoryDirectory}/{prefix}{index}.md").ToArray();

    private static ScaffoldResult Result(
        RepositoryProvisioningMode mode = RepositoryProvisioningMode.Created,
        int written = 2,
        int skipped = 0,
        bool committedChanges = true,
        bool startedT3 = true,
        string reminder = Reminder) =>
        new(RepositoryDirectory, Paths(written, "written"), startedT3, reminder, mode, Paths(skipped, "skipped"), committedChanges);

    [Fact]
    public void FormatVersion_prefixes_the_tool_name()
    {
        CliOutputFormatter.FormatVersion("1.2.3").Should().Be("create-ai-structure 1.2.3");
    }

    [Fact]
    public void FormatError_renders_code_and_message()
    {
        CliOutputFormatter.FormatError(new DomainError("Some.Code", "Something failed."))
            .Should().Be("Error [Some.Code]: Something failed.");
    }

    [Fact]
    public void FormatError_throws_when_error_is_null()
    {
        var act = () => CliOutputFormatter.FormatError(null!);

        act.Should().Throw<ArgumentNullException>().WithParameterName("error");
    }

    // ---- FormatSuccess: full shape ----

    [Theory]
    [InlineData(true, "Started the T3 Code desktop app.")]
    [InlineData(false, "T3 Code desktop app was already running.")]
    public void FormatSuccess_returns_exactly_five_summary_lines_in_order_for_the_legacy_constructor(bool startedT3, string t3Status)
    {
        var result = new ScaffoldResult(RepositoryDirectory, ["a", "b"], startedT3, Reminder);

        CliOutputFormatter.FormatSuccess(result).Should().Equal(
            "Repository created at /repos/demo",
            "Materialized 2 files.",
            "Committed and pushed scaffold changes to origin/main.",
            t3Status,
            "Reminder text.");
    }

    [Fact]
    public void FormatSuccess_returns_exactly_five_summary_lines_for_a_reused_repository_with_no_changes()
    {
        var result = Result(
            RepositoryProvisioningMode.UpdatedExistingLocal,
            written: 0,
            skipped: 24,
            committedChanges: false,
            startedT3: false);

        CliOutputFormatter.FormatSuccess(result).Should().Equal(
            "Reused existing local repository at /repos/demo (synced with origin/main)",
            "No missing template files to write (24 existing files skipped).",
            "No new changes to commit; repository is already up to date.",
            "T3 Code desktop app was already running.",
            "Reminder text.");
    }

    // ---- Line 1: provisioning ----

    [Theory]
    [InlineData(RepositoryProvisioningMode.Created, "Repository created at /repos/demo")]
    [InlineData(RepositoryProvisioningMode.ClonedExistingRemote, "Cloned existing remote repository to /repos/demo (synced with origin/main)")]
    [InlineData(RepositoryProvisioningMode.UpdatedExistingLocal, "Reused existing local repository at /repos/demo (synced with origin/main)")]
    public void FormatSuccess_line_one_describes_how_the_repository_was_provisioned(RepositoryProvisioningMode mode, string expected)
    {
        var lines = CliOutputFormatter.FormatSuccess(Result(mode));

        lines.Should().HaveCount(5);
        lines[0].Should().Be(expected);
    }

    [Fact]
    public void FormatSuccess_throws_when_the_provisioning_mode_is_undefined()
    {
        var result = Result() with { ProvisioningMode = (RepositoryProvisioningMode)99 };

        var act = () => CliOutputFormatter.FormatSuccess(result);

        act.Should().Throw<ArgumentOutOfRangeException>().WithParameterName("result");
    }

    // ---- Line 2: materialization ----

    [Theory]
    [InlineData(0, 0, "No missing template files to write (0 existing files skipped).")]
    [InlineData(0, 1, "No missing template files to write (1 existing file skipped).")]
    [InlineData(0, 24, "No missing template files to write (24 existing files skipped).")]
    [InlineData(1, 0, "Materialized 1 file.")]
    [InlineData(24, 0, "Materialized 24 files.")]
    [InlineData(1, 1, "Materialized 1 missing file (1 existing file skipped).")]
    [InlineData(1, 23, "Materialized 1 missing file (23 existing files skipped).")]
    [InlineData(23, 1, "Materialized 23 missing files (1 existing file skipped).")]
    [InlineData(3, 21, "Materialized 3 missing files (21 existing files skipped).")]
    public void FormatSuccess_line_two_reports_written_and_skipped_files(int written, int skipped, string expected)
    {
        var lines = CliOutputFormatter.FormatSuccess(Result(written: written, skipped: skipped));

        lines.Should().HaveCount(5);
        lines[1].Should().Be(expected);
    }

    private static ScaffoldResult ResultWithOverwrites(int written, int skipped, int overwritten) =>
        new(
            RepositoryDirectory,
            Paths(written, "written"),
            StartedT3DesktopApp: true,
            Reminder,
            RepositoryProvisioningMode.UpdatedExistingLocal,
            Paths(skipped, "skipped"),
            CommittedChanges: true,
            Paths(overwritten, "written"));

    [Theory]
    [InlineData(0, 0, "No missing template files to write (0 existing files skipped).")]
    [InlineData(0, 1, "No missing template files to write (1 existing file skipped).")]
    [InlineData(0, 24, "No missing template files to write (24 existing files skipped).")]
    [InlineData(1, 0, "Materialized 1 file.")]
    [InlineData(24, 0, "Materialized 24 files.")]
    [InlineData(1, 1, "Materialized 1 missing file (1 existing file skipped).")]
    [InlineData(23, 1, "Materialized 23 missing files (1 existing file skipped).")]
    [InlineData(21, 3, "Materialized 21 missing files (3 existing files skipped).")]
    public void FormatSuccess_line_two_is_unchanged_when_zero_files_were_overwritten_via_the_full_constructor(
        int written, int skipped, string expected)
    {
        var lines = CliOutputFormatter.FormatSuccess(ResultWithOverwrites(written, skipped, overwritten: 0));

        lines.Should().HaveCount(5);
        lines[1].Should().Be(expected);
    }

    [Theory]
    [InlineData(1, 1, "Materialized 1 file (1 overwritten).")]
    [InlineData(2, 1, "Materialized 2 files (1 overwritten).")]
    [InlineData(24, 1, "Materialized 24 files (1 overwritten).")]
    [InlineData(24, 3, "Materialized 24 files (3 overwritten).")]
    [InlineData(24, 24, "Materialized 24 files (24 overwritten).")]
    public void FormatSuccess_line_two_reports_overwritten_files_when_none_were_skipped(
        int written, int overwritten, string expected)
    {
        var lines = CliOutputFormatter.FormatSuccess(ResultWithOverwrites(written, skipped: 0, overwritten));

        lines.Should().HaveCount(5);
        lines[1].Should().Be(expected);
    }

    [Theory]
    [InlineData(4, 1, 2, "Materialized 4 files (2 overwritten, 1 existing file skipped).")]
    [InlineData(4, 2, 2, "Materialized 4 files (2 overwritten, 2 existing files skipped).")]
    [InlineData(1, 1, 1, "Materialized 1 file (1 overwritten, 1 existing file skipped).")]
    [InlineData(24, 3, 1, "Materialized 24 files (1 overwritten, 3 existing files skipped).")]
    public void FormatSuccess_line_two_reports_overwritten_and_skipped_files_defensively(
        int written, int skipped, int overwritten, string expected)
    {
        var lines = CliOutputFormatter.FormatSuccess(ResultWithOverwrites(written, skipped, overwritten));

        lines.Should().HaveCount(5);
        lines[1].Should().Be(expected);
    }

    [Theory]
    [InlineData(0, 1, "No missing template files to write (0 existing files skipped).")]
    [InlineData(1, 3, "No missing template files to write (1 existing file skipped).")]
    [InlineData(24, 2, "No missing template files to write (24 existing files skipped).")]
    public void FormatSuccess_line_two_checks_zero_written_files_first_even_when_overwritten_files_are_reported(
        int skipped, int overwritten, string expected)
    {
        var lines = CliOutputFormatter.FormatSuccess(ResultWithOverwrites(written: 0, skipped, overwritten));

        lines.Should().HaveCount(5);
        lines[1].Should().Be(expected);
    }

    [Fact]
    public void FormatSuccess_returns_exactly_five_summary_lines_in_order_when_files_were_overwritten()
    {
        var lines = CliOutputFormatter.FormatSuccess(ResultWithOverwrites(written: 24, skipped: 0, overwritten: 3));

        lines.Should().Equal(
            "Reused existing local repository at /repos/demo (synced with origin/main)",
            "Materialized 24 files (3 overwritten).",
            "Committed and pushed scaffold changes to origin/main.",
            "Started the T3 Code desktop app.",
            "Reminder text.");
    }

    // ---- Line 3: commit status ----

    [Theory]
    [InlineData(true, "Committed and pushed scaffold changes to origin/main.")]
    [InlineData(false, "No new changes to commit; repository is already up to date.")]
    public void FormatSuccess_line_three_reports_the_commit_status(bool committedChanges, string expected)
    {
        var lines = CliOutputFormatter.FormatSuccess(Result(committedChanges: committedChanges));

        lines.Should().HaveCount(5);
        lines[2].Should().Be(expected);
    }

    // ---- Line 4: T3 status ----

    [Theory]
    [InlineData(true, "Started the T3 Code desktop app.")]
    [InlineData(false, "T3 Code desktop app was already running.")]
    public void FormatSuccess_line_four_reports_the_t3_desktop_app_status(bool startedT3, string expected)
    {
        var lines = CliOutputFormatter.FormatSuccess(Result(startedT3: startedT3));

        lines.Should().HaveCount(5);
        lines[3].Should().Be(expected);
    }

    // ---- Line 5: reminder ----

    [Fact]
    public void FormatSuccess_line_five_passes_the_import_reminder_through_unchanged()
    {
        const string reminder = "  Import {{repo}} in T3 Code: Settings > Projects > Add.  ";

        var lines = CliOutputFormatter.FormatSuccess(Result(reminder: reminder));

        lines.Should().HaveCount(5);
        lines[4].Should().Be(reminder);
    }

    [Fact]
    public void FormatSuccess_throws_when_result_is_null()
    {
        var act = () => CliOutputFormatter.FormatSuccess(null!);

        act.Should().Throw<ArgumentNullException>().WithParameterName("result");
    }

    [Fact]
    public void Message_constants_match_the_specification()
    {
        CliOutputFormatter.CancelledMessage.Should().Be("Operation cancelled.");
        CliOutputFormatter.T3StartedMessage.Should().Be("Started the T3 Code desktop app.");
        CliOutputFormatter.T3AlreadyRunningMessage.Should().Be("T3 Code desktop app was already running.");
        CliOutputFormatter.ChangesCommittedMessage.Should().Be("Committed and pushed scaffold changes to origin/main.");
        CliOutputFormatter.NoChangesToCommitMessage.Should().Be("No new changes to commit; repository is already up to date.");
    }
}
