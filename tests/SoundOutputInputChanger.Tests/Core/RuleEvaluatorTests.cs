using SoundOutputInputChanger.Core.Engine;
using SoundOutputInputChanger.Core.Models;

namespace SoundOutputInputChanger.Tests.Core;

public class RuleEvaluatorTests
{
    private readonly RuleEvaluator _evaluator = new();

    [Fact]
    public void Evaluate_HighestPriorityMatchingRuleWins()
    {
        var profileA = Guid.NewGuid();
        var profileB = Guid.NewGuid();
        var ruleA = new AutomationRule(Guid.NewGuid(), "Spotify", true, 1, "spotify.exe", TriggerMode.ProcessRunning, profileA);
        var ruleB = new AutomationRule(Guid.NewGuid(), "Zoom", true, 0, "zoom.exe", TriggerMode.ActiveAudioSession, profileB);

        var state = new TriggerStateStore();
        state.UpdateRunningExes(["spotify.exe", "zoom.exe"]);
        state.UpdateActiveAudioSessions(["zoom.exe"]);

        var (kind, decision) = _evaluator.Evaluate([ruleA, ruleB], state, isPaused: false, manualLockedProfileId: null, RuleDecision.Idle);

        Assert.Equal(TransitionKind.RuleActivated, kind);
        Assert.Equal(ruleB.Id, decision.RuleId);
        Assert.Equal(profileB, decision.ProfileId);
        Assert.Equal("zoom.exe", decision.TriggerExeName);
        Assert.Equal(TriggerMode.ActiveAudioSession, decision.TriggerMode);
        Assert.False(decision.IsManualLock);
        Assert.False(decision.IsPaused);
    }

    [Fact]
    public void Evaluate_DisabledRuleIsSkipped()
    {
        var profileDisabled = Guid.NewGuid();
        var profileEnabled = Guid.NewGuid();
        var disabledRule = new AutomationRule(Guid.NewGuid(), "Zoom", false, 0, "zoom.exe", TriggerMode.ProcessRunning, profileDisabled);
        var enabledRule = new AutomationRule(Guid.NewGuid(), "Spotify", true, 1, "spotify.exe", TriggerMode.ProcessRunning, profileEnabled);

        var state = new TriggerStateStore();
        state.UpdateRunningExes(["zoom.exe", "spotify.exe"]);

        var (kind, decision) = _evaluator.Evaluate([disabledRule, enabledRule], state, isPaused: false, manualLockedProfileId: null, RuleDecision.Idle);

        Assert.Equal(TransitionKind.RuleActivated, kind);
        Assert.Equal(enabledRule.Id, decision.RuleId);
        Assert.Equal(profileEnabled, decision.ProfileId);
    }

    [Fact]
    public void Evaluate_MultiProcessAppAudioSession_MatchesAndStaysMatchedUntilLastSessionEnds()
    {
        var profileId = Guid.NewGuid();
        var chromeRule = new AutomationRule(Guid.NewGuid(), "Chrome", true, 0, "chrome.exe", TriggerMode.ActiveAudioSession, profileId);
        var state = new TriggerStateStore();

        state.UpdateActiveAudioSessions(["chrome.exe", "chrome.exe"]);
        var (firstKind, firstDecision) = _evaluator.Evaluate([chromeRule], state, isPaused: false, manualLockedProfileId: null, RuleDecision.Idle);

        Assert.Equal(TransitionKind.RuleActivated, firstKind);
        Assert.Equal(chromeRule.Id, firstDecision.RuleId);
        Assert.Equal(profileId, firstDecision.ProfileId);

        state.UpdateActiveAudioSessions(["chrome.exe"]);
        var (secondKind, secondDecision) = _evaluator.Evaluate([chromeRule], state, isPaused: false, manualLockedProfileId: null, firstDecision);

        Assert.Equal(TransitionKind.NoChange, secondKind);
        Assert.Equal(profileId, secondDecision.ProfileId);
        Assert.Equal(chromeRule.Id, secondDecision.RuleId);

        state.UpdateActiveAudioSessions([]);
        var (thirdKind, thirdDecision) = _evaluator.Evaluate([chromeRule], state, isPaused: false, manualLockedProfileId: null, secondDecision);

        Assert.Equal(TransitionKind.RevertedToIdle, thirdKind);
        Assert.Equal(RuleDecision.Idle, thirdDecision);
    }

    [Fact]
    public void Evaluate_NormalizedCaseAndPathMatching()
    {
        var profileId = Guid.NewGuid();
        var rule = new AutomationRule(Guid.NewGuid(), "Zoom", true, 0, @"C:\Zoom\Zoom.EXE", TriggerMode.ForegroundWindow, profileId);

        var state = new TriggerStateStore();
        state.UpdateForegroundExe("zoom.exe");

        var (kind, decision) = _evaluator.Evaluate([rule], state, isPaused: false, manualLockedProfileId: null, RuleDecision.Idle);

        Assert.Equal(TransitionKind.RuleActivated, kind);
        Assert.Equal(rule.Id, decision.RuleId);
        Assert.Equal("zoom.exe", decision.TriggerExeName);
    }

    [Fact]
    public void Evaluate_SharedProfileTransition_ClassifiesAsSharedProfileRuleSwitched()
    {
        var sharedProfile = Guid.NewGuid();
        var zoomRule = new AutomationRule(Guid.NewGuid(), "Zoom", true, 0, "zoom.exe", TriggerMode.ActiveAudioSession, sharedProfile);
        var teamsRule = new AutomationRule(Guid.NewGuid(), "Teams", true, 1, "teams.exe", TriggerMode.ActiveAudioSession, sharedProfile);

        var state = new TriggerStateStore();
        state.UpdateActiveAudioSessions(["zoom.exe"]);

        var (firstKind, firstDecision) = _evaluator.Evaluate([zoomRule, teamsRule], state, isPaused: false, manualLockedProfileId: null, RuleDecision.Idle);
        Assert.Equal(TransitionKind.RuleActivated, firstKind);

        state.UpdateActiveAudioSessions(["teams.exe"]);
        var (secondKind, secondDecision) = _evaluator.Evaluate([zoomRule, teamsRule], state, isPaused: false, manualLockedProfileId: null, firstDecision);

        Assert.Equal(TransitionKind.SharedProfileRuleSwitched, secondKind);
        Assert.Equal(teamsRule.Id, secondDecision.RuleId);
        Assert.Equal(sharedProfile, secondDecision.ProfileId);
        Assert.Equal("teams.exe", secondDecision.TriggerExeName);
    }

    [Fact]
    public void Evaluate_WhenPaused_ReturnsNoChange()
    {
        var profileA = Guid.NewGuid();
        var profileB = Guid.NewGuid();
        var ruleA = new AutomationRule(Guid.NewGuid(), "Zoom", true, 0, "zoom.exe", TriggerMode.ProcessRunning, profileA);
        var ruleB = new AutomationRule(Guid.NewGuid(), "Spotify", true, 1, "spotify.exe", TriggerMode.ProcessRunning, profileB);

        var current = new RuleDecision(ruleA.Id, profileA, "zoom.exe", TriggerMode.ProcessRunning, IsManualLock: false, IsPaused: false);

        var state = new TriggerStateStore();
        state.UpdateRunningExes(["spotify.exe"]);

        var (kind, next) = _evaluator.Evaluate([ruleA, ruleB], state, isPaused: true, manualLockedProfileId: null, current);

        Assert.Equal(TransitionKind.NoChange, kind);
        Assert.Equal(ruleA.Id, next.RuleId);
        Assert.Equal(profileA, next.ProfileId);
        Assert.True(next.IsPaused);
    }

    [Fact]
    public void Evaluate_WhenManualLockActive_OverridesAutomaticRules()
    {
        var profileAuto = Guid.NewGuid();
        var profileLocked = Guid.NewGuid();
        var autoRule = new AutomationRule(Guid.NewGuid(), "Spotify", true, 0, "spotify.exe", TriggerMode.ProcessRunning, profileAuto);

        var state = new TriggerStateStore();
        state.UpdateRunningExes(["spotify.exe"]);

        var (lockKind, lockDecision) = _evaluator.Evaluate([autoRule], state, isPaused: false, manualLockedProfileId: profileLocked, RuleDecision.Idle);

        Assert.Equal(TransitionKind.ManualLockApplied, lockKind);
        Assert.Null(lockDecision.RuleId);
        Assert.Equal(profileLocked, lockDecision.ProfileId);
        Assert.True(lockDecision.IsManualLock);
        Assert.False(lockDecision.IsPaused);

        var (sameLockKind, sameLockDecision) = _evaluator.Evaluate([autoRule], state, isPaused: false, manualLockedProfileId: profileLocked, lockDecision);

        Assert.Equal(TransitionKind.NoChange, sameLockKind);
        Assert.Equal(profileLocked, sameLockDecision.ProfileId);
        Assert.True(sameLockDecision.IsManualLock);

        var (unlockKind, unlockDecision) = _evaluator.Evaluate([autoRule], state, isPaused: false, manualLockedProfileId: null, sameLockDecision);

        Assert.Equal(TransitionKind.RuleSwitched, unlockKind);
        Assert.Equal(autoRule.Id, unlockDecision.RuleId);
        Assert.Equal(profileAuto, unlockDecision.ProfileId);
        Assert.False(unlockDecision.IsManualLock);

        state.UpdateRunningExes([]);
        var (idleLockKind, idleLockDecision) = _evaluator.Evaluate([autoRule], state, isPaused: false, manualLockedProfileId: profileLocked, RuleDecision.Idle);
        Assert.Equal(TransitionKind.ManualLockApplied, idleLockKind);

        var (revertKind, revertDecision) = _evaluator.Evaluate([autoRule], state, isPaused: false, manualLockedProfileId: null, idleLockDecision);
        Assert.Equal(TransitionKind.RevertedToIdle, revertKind);
        Assert.Equal(RuleDecision.Idle, revertDecision);
    }
}
