using GitVersion.VersionCalculation;

namespace GitVersion.Configuration;

internal sealed class ConfigurationBuilder : ConfigurationBuilderBase<ConfigurationBuilder>
{
    public static ConfigurationBuilder New => new();

    private ConfigurationBuilder() => WithConfiguration(new GitVersionConfiguration
    {
        AssemblyFileVersioningScheme = ConfigurationConstants.DefaultAssemblyFileVersioningScheme,
        AssemblyVersioningScheme = ConfigurationConstants.DefaultAssemblyVersioningScheme,
        CommitDateFormat = ConfigurationConstants.DefaultCommitDateFormat,
        MajorVersionBumpMessage = RegexPatterns.VersionCalculation.DefaultMajorRegexPattern,
        MinorVersionBumpMessage = RegexPatterns.VersionCalculation.DefaultMinorRegexPattern,
        NoBumpMessage = RegexPatterns.VersionCalculation.DefaultNoBumpRegexPattern,
        VersionBumpResetMessage = RegexPatterns.VersionCalculation.DefaultVersionBumpResetRegexPattern,
        PatchVersionBumpMessage = RegexPatterns.VersionCalculation.DefaultPatchRegexPattern,
        SemanticVersionFormat = ConfigurationConstants.DefaultSemanticVersionFormat,
        VersionStrategies = ConfigurationConstants.DefaultVersionStrategies,
        TagPrefixPattern = RegexPatterns.Configuration.DefaultTagPrefixRegexPattern,
        VersionInBranchPattern = RegexPatterns.Configuration.DefaultVersionInBranchRegexPattern,
        TagPreReleaseWeight = ConfigurationConstants.DefaultTagPreReleaseWeight,
        UpdateBuildNumber = ConfigurationConstants.DefaultUpdateBuildNumber,
        DeploymentMode = DeploymentMode.ContinuousDelivery,
        RegularExpression = string.Empty,
        Label = ConfigurationConstants.BranchNamePlaceholder,
        Increment = IncrementStrategy.Inherit,
        CommitMessageIncrementing = CommitMessageIncrementMode.Enabled,
        PreventIncrement = new PreventIncrementConfiguration
        {
            OfMergedBranch = false,
            WhenBranchMerged = false,
            WhenCurrentCommitTagged = true
        },
        TrackMergeTarget = false,
        TrackMergeMessage = true,
        TracksReleaseBranches = false,
        IsReleaseBranch = false,
        IsMainBranch = false
    });
}
