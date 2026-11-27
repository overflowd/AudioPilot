using SoundOutputInputChanger.Core.Models;
using SoundOutputInputChanger.Core.Services;

namespace SoundOutputInputChanger.Core.Engine;

public sealed record RuleDecision(
    Guid? RuleId,
    Guid? ProfileId,
    string? TriggerExeName,
    TriggerMode? TriggerMode,
    bool IsManualLock,
    bool IsPaused)
{
    public static RuleDecision Idle => new(null, null, null, null, false, false);
}

public enum TransitionKind
{
    NoChange,
    RuleActivated,
    RuleSwitched,
    SharedProfileRuleSwitched,
    RevertedToIdle,
    ManualLockApplied
}

public sealed class RuleEvaluator
{
    public (TransitionKind Kind, RuleDecision NextDecision) Evaluate(
        IReadOnlyList<AutomationRule> rules,
        TriggerStateStore state,
        bool isPaused,
        Guid? manualLockedProfileId,
        RuleDecision currentDecision)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(currentDecision);

        if (isPaused)
        {
            return (TransitionKind.NoChange, currentDecision with { IsPaused = true });
        }

        if (manualLockedProfileId is Guid lockedId)
        {
            if (currentDecision.IsManualLock && currentDecision.ProfileId == lockedId)
            {
                return (TransitionKind.NoChange, currentDecision with { IsPaused = false });
            }

            return (
                TransitionKind.ManualLockApplied,
                new RuleDecision(null, lockedId, null, null, IsManualLock: true, IsPaused: false));
        }

        AutomationRule? matched = null;
        foreach (var rule in rules.OrderBy(r => r.PriorityOrder))
        {
            if (rule.Enabled && state.IsRuleMatched(rule))
            {
                matched = rule;
                break;
            }
        }

        if (matched is null)
        {
            if (currentDecision.ProfileId is null && !currentDecision.IsManualLock)
            {
                return (TransitionKind.NoChange, RuleDecision.Idle);
            }

            return (TransitionKind.RevertedToIdle, RuleDecision.Idle);
        }

        var normalizedExe = ExeNameNormalizer.Normalize(matched.TargetExeName);
        var next = new RuleDecision(
            matched.Id,
            matched.ProfileId,
            normalizedExe,
            matched.TriggerMode,
            IsManualLock: false,
            IsPaused: false);

        if (!currentDecision.IsManualLock &&
            currentDecision.RuleId == next.RuleId &&
            currentDecision.ProfileId == next.ProfileId)
        {
            return (TransitionKind.NoChange, next);
        }

        if (currentDecision.ProfileId is null)
        {
            return (TransitionKind.RuleActivated, next);
        }

        if (!currentDecision.IsManualLock &&
            currentDecision.ProfileId == next.ProfileId &&
            currentDecision.RuleId != next.RuleId)
        {
            return (TransitionKind.SharedProfileRuleSwitched, next);
        }

        return (TransitionKind.RuleSwitched, next);
    }
}
