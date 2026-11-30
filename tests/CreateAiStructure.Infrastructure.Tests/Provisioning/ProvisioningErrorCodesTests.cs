using System.Reflection;
using CreateAiStructure.Infrastructure.Provisioning;
using FluentAssertions;

namespace CreateAiStructure.Infrastructure.Tests.Provisioning;

public class ProvisioningErrorCodesTests
{
    [Theory]
    [InlineData(ProvisioningErrorCodes.WorkingDirectoryNotFound, "Provisioning.WorkingDirectoryNotFound")]
    [InlineData(ProvisioningErrorCodes.TargetDirectoryAlreadyExists, "Provisioning.TargetDirectoryAlreadyExists")]
    [InlineData(ProvisioningErrorCodes.RepositoryCreateFailed, "Provisioning.RepositoryCreateFailed")]
    [InlineData(ProvisioningErrorCodes.CloneDirectoryNotFound, "Provisioning.CloneDirectoryNotFound")]
    [InlineData(ProvisioningErrorCodes.DefaultBranchSetupFailed, "Provisioning.DefaultBranchSetupFailed")]
    [InlineData(ProvisioningErrorCodes.RemoteOriginLookupFailed, "Provisioning.RemoteOriginLookupFailed")]
    [InlineData(ProvisioningErrorCodes.RemoteOriginInvalid, "Provisioning.RemoteOriginInvalid")]
    [InlineData(ProvisioningErrorCodes.RepositoryDirectoryNotFound, "Provisioning.RepositoryDirectoryNotFound")]
    [InlineData(ProvisioningErrorCodes.DepvizInitFailed, "Provisioning.DepvizInitFailed")]
    [InlineData(ProvisioningErrorCodes.LabelCreateFailed, "Provisioning.LabelCreateFailed")]
    [InlineData(ProvisioningErrorCodes.GitAddFailed, "Provisioning.GitAddFailed")]
    [InlineData(ProvisioningErrorCodes.GitCommitFailed, "Provisioning.GitCommitFailed")]
    [InlineData(ProvisioningErrorCodes.GitPushFailed, "Provisioning.GitPushFailed")]
    [InlineData(ProvisioningErrorCodes.FileSystemAccessFailed, "Provisioning.FileSystemAccessFailed")]
    [InlineData(ProvisioningErrorCodes.EmptyMatchingWorkingDirectory, "Provisioning.EmptyMatchingWorkingDirectory")]
    [InlineData(ProvisioningErrorCodes.NotAGitRepository, "Provisioning.NotAGitRepository")]
    [InlineData(ProvisioningErrorCodes.GitStatusFailed, "Provisioning.GitStatusFailed")]
    [InlineData(ProvisioningErrorCodes.WorkingTreeDirty, "Provisioning.WorkingTreeDirty")]
    [InlineData(ProvisioningErrorCodes.GitFetchFailed, "Provisioning.GitFetchFailed")]
    [InlineData(ProvisioningErrorCodes.OriginMainNotFound, "Provisioning.OriginMainNotFound")]
    [InlineData(ProvisioningErrorCodes.GitCheckoutFailed, "Provisioning.GitCheckoutFailed")]
    [InlineData(ProvisioningErrorCodes.GitPullFailed, "Provisioning.GitPullFailed")]
    [InlineData(ProvisioningErrorCodes.GitHubUserLookupFailed, "Provisioning.GitHubUserLookupFailed")]
    [InlineData(ProvisioningErrorCodes.RemoteRepositoryLookupFailed, "Provisioning.RemoteRepositoryLookupFailed")]
    [InlineData(ProvisioningErrorCodes.RepositoryCloneFailed, "Provisioning.RepositoryCloneFailed")]
    [InlineData(ProvisioningErrorCodes.GitDiffCheckFailed, "Provisioning.GitDiffCheckFailed")]
    public void Constant_has_exact_stable_value(string actual, string expected)
    {
        actual.Should().Be(expected);
    }

    [Fact]
    public void All_codes_are_prefixed_with_provisioning_and_distinct()
    {
        var values = typeof(ProvisioningErrorCodes)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field.IsLiteral && !field.IsInitOnly && field.FieldType == typeof(string))
            .Select(field => (string)field.GetRawConstantValue()!)
            .ToList();

        values.Should().HaveCount(26);
        values.Should().AllSatisfy(value => value.Should().StartWith("Provisioning."));
        values.Should().OnlyHaveUniqueItems();
    }
}
