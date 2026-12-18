using GitVersion.Extensions;

namespace GitVersion.VersionCalculation.Mainline.Trunk;

internal abstract class MergeCommitOnTrunkBase(
    MainlineHistory history, MainlineVersionCalculator calculator)
    : IIncrementer
{
    public virtual bool MatchPrecondition(MainlineIteration iteration, MainlineCommit commit, MainlineContext context)
        => context.SemanticVersion is null && history.HasChildHistory(commit, context.TargetLabel, context.IncludeSharedHistory) && !context.IsMainlineMerge
            && context.EffectiveConfiguration.IsMainBranch;

    public virtual IEnumerable<IBaseVersionIncrement> GetIncrements(
        MainlineIteration iteration, MainlineCommit commit, MainlineContext context)
    {
        if (commit.ChildIteration is null)
        {
            throw new InvalidOperationException("The commit child iteration is null.");
        }

        return GetIncrementsInternal();

        IEnumerable<IBaseVersionIncrement> GetIncrementsInternal()
        {
            var baseVersion = calculator.CalculateBaseVersion(
                commit.ChildIteration, context.TargetLabel,
                includeSharedHistory: context.IncludeSharedHistory);

            context.Label ??= baseVersion.Operator?.Label;

            context.Increment = ConsolidateIncrement(context, baseVersion);

            if (baseVersion.BaseVersionSource is not null)
            {
                context.BaseVersionSource = baseVersion.BaseVersionSource;
                context.SemanticVersion = baseVersion.SemanticVersion;
                context.SemVerSource = baseVersion.GetBaselineSemVerSource();
                context.ForceIncrement = baseVersion.Operator?.ForceIncrement ?? false;
            }
            else if (baseVersion.Operator?.AlternativeSemanticVersion is not null)
            {
                context.AddAlternativeSemanticVersion(baseVersion.Operator.AlternativeSemanticVersion,
                    baseVersion.Operator.AlternativeSemVerSource ?? new SemanticVersionSource(
                        "Alternative semantic version", baseVersion.Operator.AlternativeSemanticVersion,
                        null, VersionField.None));
            }

            if (context.SemanticVersion is not null)
            {
                yield return new BaseVersionOperand
                {
                    Source = GetType().Name,
                    BaseVersionSource = context.BaseVersionSource,
                    SemanticVersion = context.SemanticVersion.NotNull(),
                    SemVerSource = context.SemVerSource
                };
            }

            yield return new BaseVersionOperator
            {
                Source = GetType().Name,
                BaseVersionSource = context.BaseVersionSource,
                Increment = context.Increment,
                ForceIncrement = context.ForceIncrement,
                Label = context.Label,
                AlternativeSemanticVersion = context.AlternativeSemanticVersions.Max(),
                AlternativeSemVerSource = context.GetAlternativeSemVerSource()
            };

            context.BaseVersionSource = commit.Value;
        }
    }

    private static VersionField ConsolidateIncrement(MainlineContext context, BaseVersion baseVersion)
    {
        var increment = VersionField.None;

        var effectiveConfiguration1 = context.EffectiveConfiguration;
        if (!effectiveConfiguration1.PreventIncrementOfMergedBranch)
        {
            increment = increment.Consolidate(context.Increment);
        }

        var effectiveConfiguration2 = context.ChildConfiguration.NotNull();
        if (!effectiveConfiguration2.PreventIncrementWhenBranchMerged)
        {
            increment = increment.Consolidate(baseVersion.Operator?.Increment);
        }

        if (effectiveConfiguration1.PreventIncrementOfMergedBranch
            && effectiveConfiguration2.PreventIncrementWhenBranchMerged)
        {
            increment = increment.Consolidate(context.Increment);
        }

        if (effectiveConfiguration1.CommitMessageIncrementing != CommitMessageIncrementMode.Disabled)
        {
            increment = increment.Consolidate(context.CommitIncrement);
        }

        return increment;
    }
}
