using System.Text.Encodings.Web;
using System.Text.Json;
using Trpg.Multiplayer.Api.Gameplay;
using Trpg.Multiplayer.Api.Scenario;
using Xunit;

namespace Trpg.Multiplayer.Api.Tests.Scenario;

public sealed class ScenarioProgressionAndIsolationTests
{
    private static readonly JsonSerializerOptions UnescapedJsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly CocCheckResolutionEngine CheckEngine = new();

    private static ScenarioServerCheckOutcome ResolveWithServerContract(
        Guid playerId,
        Guid characterId,
        string runtimeCheckKey,
        string difficulty,
        int target,
        int roll,
        long gameRevision = 1)
    {
        var resolution = CheckEngine.Resolve(new CheckResolutionInput(
            target,
            difficulty,
            BonusDice: 0,
            PenaltyDice: 0,
            roll));
        var record = new GameCheckRecord(
            Guid.NewGuid(),
            playerId,
            characterId,
            runtimeCheckKey,
            resolution.Target,
            resolution.Roll,
            resolution.SuccessLevel,
            resolution.Passed,
            gameRevision,
            DateTimeOffset.UtcNow);
        return ScenarioCheckOutcomeAdapter.FromServerCheck(record, resolution);
    }

    [Fact]
    public void InitialProjection_ExposesOnlyPublicSceneFacts_AndHidesSecretsAndLockedExits()
    {
        var package = BuiltInExampleScenario.LoadValidatedPackage();
        var engine = new ScenarioProgressionEngine();
        var state = engine.CreateInitialState(package);
        var roomId = Guid.NewGuid();
        var playerA = ScenarioCallerContext.ForMember(roomId, Guid.NewGuid());
        var charA = Guid.NewGuid();

        var initialProjection = engine.BuildViewerProjection(package, state, playerA);
        Assert.True(initialProjection.IsSuccess);
        var view = initialProjection.Projection!;
        Assert.Equal("tower-foyer", view.CurrentScene.SceneId);
        Assert.Equal(1, view.ProgressionRevision);
        Assert.Equal(0, view.TransitionCount);
        Assert.False(view.CurrentScene.IsEnding);
        Assert.Equal(2, view.AvailableActions.Count);
        Assert.Equal(2, view.AvailableExits.Count);
        Assert.Null(view.ViewerLastAttempt);
        Assert.Empty(view.ViewerDiscoveredClues);

        // Move to clock-stairwell where stairwell-to-gears requires ev-gears-unlocked.
        var toStairwell = engine.ApplySceneTransition(
            package,
            state,
            new ScenarioTransitionCommand(playerA, charA, 1, 0, "tower-foyer", "foyer-to-stairwell"));
        Assert.True(toStairwell.IsSuccess);
        var stairwellView = engine.BuildViewerProjection(package, toStairwell.State!, playerA).Projection!;

        // Locked exit stairwell-to-gears MUST be completely hidden from projection.
        Assert.DoesNotContain(stairwellView.AvailableExits, exit => exit.ExitId == "stairwell-to-gears");
        Assert.Contains(stairwellView.AvailableExits, exit => exit.ExitId == "stairwell-to-failure-ending");

        var json = JsonSerializer.Serialize(stairwellView, UnescapedJsonOptions);
        Assert.Contains("盘旋楼梯与钟室夹层", json, StringComparison.Ordinal);
        Assert.DoesNotContain("stairwell-to-gears", json, StringComparison.Ordinal);
        Assert.DoesNotContain("ev-gears-unlocked", json, StringComparison.Ordinal);
        Assert.DoesNotContain("【仅服务端秘密】", json, StringComparison.Ordinal);
        Assert.DoesNotContain("镇流共振器", json, StringComparison.Ordinal);
        Assert.DoesNotContain("黄铜扳手", json, StringComparison.Ordinal);
    }

    [Fact]
    public void PassedAction_UsesServerCheckAdapter_GrantsPrivateClueOnlyToActor_AndNeverAutoTransitions()
    {
        var package = BuiltInExampleScenario.LoadValidatedPackage();
        var engine = new ScenarioProgressionEngine();
        var state = engine.CreateInitialState(package);

        var roomId = Guid.NewGuid();
        var playerA = ScenarioCallerContext.ForMember(roomId, Guid.NewGuid());
        var playerB = ScenarioCallerContext.ForMember(roomId, Guid.NewGuid());
        var hostObserver = ScenarioCallerContext.ForHost(roomId, Guid.NewGuid());
        var charA = Guid.NewGuid();

        // Action inspect-logbook uses SP skillId "spot_hidden" -> runtimeCheckKey "spotHidden".
        var checkOutcome = ResolveWithServerContract(
            playerA.PlayerId,
            charA,
            ScenarioSkillCatalog.ToRuntimeCheckKey("spot_hidden"),
            "regular",
            target: 65,
            roll: 22);
        Assert.Equal("spotHidden", checkOutcome.RuntimeCheckKey);
        Assert.True(checkOutcome.Passed);

        var applied = engine.ApplyActionAttempt(
            package,
            state,
            new ScenarioActionAttemptCommand(
                playerA,
                charA,
                ExpectedProgressionRevision: 1,
                ExpectedSceneId: "tower-foyer",
                ActionId: "inspect-logbook",
                CheckOutcome: checkOutcome));

        Assert.True(applied.IsSuccess);
        Assert.NotNull(applied.GrantedPrivateClue);
        Assert.Equal("clue-torn-log", applied.GrantedPrivateClue!.ClueId);
        Assert.Equal("tower-foyer", applied.State!.CurrentSceneId);
        Assert.Equal(0, applied.State.TransitionCount); // Never auto-transitions.
        Assert.Equal(2, applied.State.ProgressionRevision);

        // Player A sees their own clue and last attempt, and no longer sees inspect-logbook as available.
        var projA = engine.BuildViewerProjection(package, applied.State, playerA).Projection!;
        Assert.Single(projA.ViewerDiscoveredClues, clue => clue.ClueId == "clue-torn-log");
        Assert.NotNull(projA.ViewerLastAttempt);
        Assert.Equal(checkOutcome.CheckId, projA.ViewerLastAttempt!.CheckId);
        Assert.DoesNotContain(projA.AvailableActions, action => action.ActionId == "inspect-logbook");

        // Player B and non-owner Host NEVER see Player A's private clue or attempt details.
        var projB = engine.BuildViewerProjection(package, applied.State, playerB).Projection!;
        var projHost = engine.BuildViewerProjection(
            package,
            applied.State,
            hostObserver,
            viewerHasEligibleCharacter: false).Projection!;

        Assert.Empty(projB.ViewerDiscoveredClues);
        Assert.Null(projB.ViewerLastAttempt);
        Assert.Contains(projB.AvailableActions, action => action.ActionId == "inspect-logbook");

        Assert.Empty(projHost.ViewerDiscoveredClues);
        Assert.Null(projHost.ViewerLastAttempt);
        Assert.Empty(projHost.AvailableActions);
        Assert.Empty(projHost.AvailableExits);

        var jsonB = JsonSerializer.Serialize(projB, UnescapedJsonOptions);
        var jsonHost = JsonSerializer.Serialize(projHost, UnescapedJsonOptions);
        Assert.DoesNotContain("clue-torn-log", jsonB, StringComparison.Ordinal);
        Assert.DoesNotContain("镇流共振器", jsonB, StringComparison.Ordinal);
        Assert.DoesNotContain("【仅服务端秘密】", jsonB, StringComparison.Ordinal);
        Assert.DoesNotContain("clue-torn-log", jsonHost, StringComparison.Ordinal);
        Assert.DoesNotContain("镇流共振器", jsonHost, StringComparison.Ordinal);
        Assert.DoesNotContain("【仅服务端秘密】", jsonHost, StringComparison.Ordinal);
    }

    [Fact]
    public void RejectsStaleInvalidDuplicateAndMismatchedRequests_AndNeverGrantsDuplicateClueAcrossCycles()
    {
        var package = BuiltInExampleScenario.LoadValidatedPackage();
        var engine = new ScenarioProgressionEngine();
        var state = engine.CreateInitialState(package);

        var roomId = Guid.NewGuid();
        var playerA = ScenarioCallerContext.ForMember(roomId, Guid.NewGuid());
        var playerB = ScenarioCallerContext.ForMember(roomId, Guid.NewGuid());
        var charA = Guid.NewGuid();

        // Check outcome mismatch: wrong runtime check key ("library_use" instead of "spotHidden").
        var wrongSkillOutcome = ResolveWithServerContract(playerA.PlayerId, charA, "library_use", "regular", 60, 15);
        var mismatchSkill = engine.ApplyActionAttempt(
            package,
            state,
            new ScenarioActionAttemptCommand(playerA, charA, 1, "tower-foyer", "inspect-logbook", wrongSkillOutcome));
        Assert.Equal(ScenarioProgressionErrorCode.CheckOutcomeMismatch, mismatchSkill.Error);

        // Check outcome mismatch: outcome belongs to Player B while Player A submits.
        var wrongPlayerOutcome = ResolveWithServerContract(playerB.PlayerId, charA, "spotHidden", "regular", 60, 15);
        var mismatchPlayer = engine.ApplyActionAttempt(
            package,
            state,
            new ScenarioActionAttemptCommand(playerA, charA, 1, "tower-foyer", "inspect-logbook", wrongPlayerOutcome));
        Assert.Equal(ScenarioProgressionErrorCode.CheckOutcomeMismatch, mismatchPlayer.Error);

        // Valid attempt in tower-foyer (rev 1 -> 2).
        var validOutcome = ResolveWithServerContract(playerA.PlayerId, charA, "spotHidden", "regular", 65, 18);
        var step1 = engine.ApplyActionAttempt(
            package,
            state,
            new ScenarioActionAttemptCommand(playerA, charA, 1, "tower-foyer", "inspect-logbook", validOutcome));
        Assert.True(step1.IsSuccess);
        state = step1.State!;

        // Stale revision rejected.
        var staleAttempt = engine.ApplyActionAttempt(
            package,
            state,
            new ScenarioActionAttemptCommand(playerA, charA, 1, "tower-foyer", "question-lin", validOutcome));
        Assert.Equal(ScenarioProgressionErrorCode.StaleProgressionRevision, staleAttempt.Error);
        Assert.Equal(2, staleAttempt.CurrentProgressionRevision);

        // Duplicate same (scene, action, player) rejected.
        var duplicateAttempt = engine.ApplyActionAttempt(
            package,
            state,
            new ScenarioActionAttemptCommand(playerA, charA, 2, "tower-foyer", "inspect-logbook", validOutcome));
        Assert.Equal(ScenarioProgressionErrorCode.AlreadyAttempted, duplicateAttempt.Error);

        // Stale scene rejected.
        var staleScene = engine.ApplyActionAttempt(
            package,
            state,
            new ScenarioActionAttemptCommand(playerA, charA, 2, "telegraph-room", "decode-tape", validOutcome));
        Assert.Equal(ScenarioProgressionErrorCode.StaleScene, staleScene.Error);

        // Action from another scene rejected.
        var wrongSceneAction = engine.ApplyActionAttempt(
            package,
            state,
            new ScenarioActionAttemptCommand(playerA, charA, 2, "tower-foyer", "decode-tape", validOutcome));
        Assert.Equal(ScenarioProgressionErrorCode.InvalidAction, wrongSceneAction.Error);

        // Transition tower-foyer -> clock-stairwell (rev 2 -> 3, transition 0 -> 1).
        var toStairwell = engine.ApplySceneTransition(
            package,
            state,
            new ScenarioTransitionCommand(playerA, charA, 2, 0, "tower-foyer", "foyer-to-stairwell"));
        Assert.True(toStairwell.IsSuccess);
        state = toStairwell.State!;

        // Locked exit stairwell-to-gears rejected before ev-gears-unlocked is triggered.
        var lockedExit = engine.ApplySceneTransition(
            package,
            state,
            new ScenarioTransitionCommand(playerA, charA, 3, 1, "clock-stairwell", "stairwell-to-gears"));
        Assert.Equal(ScenarioProgressionErrorCode.ExitNotAvailable, lockedExit.Error);

        // Stale transition counter rejected.
        var staleTransition = engine.ApplySceneTransition(
            package,
            state,
            new ScenarioTransitionCommand(playerA, charA, 3, 0, "clock-stairwell", "stairwell-to-foyer"));
        Assert.Equal(ScenarioProgressionErrorCode.StaleTransitionCount, staleTransition.Error);

        // Cycle back clock-stairwell -> tower-foyer (rev 3 -> 4, transition 1 -> 2).
        var backToFoyer = engine.ApplySceneTransition(
            package,
            state,
            new ScenarioTransitionCommand(playerA, charA, 3, 1, "clock-stairwell", "stairwell-to-foyer"));
        Assert.True(backToFoyer.IsSuccess);
        state = backToFoyer.State!;

        // Returning to tower-foyer via cycle STILL retains clue and blocks duplicate attempt/grant.
        var retryAfterCycle = engine.ApplyActionAttempt(
            package,
            state,
            new ScenarioActionAttemptCommand(playerA, charA, 4, "tower-foyer", "inspect-logbook", validOutcome));
        Assert.Equal(ScenarioProgressionErrorCode.AlreadyAttempted, retryAfterCycle.Error);

        var projAfterCycle = engine.BuildViewerProjection(package, state, playerA).Projection!;
        Assert.Single(projAfterCycle.ViewerDiscoveredClues, clue => clue.ClueId == "clue-torn-log");
    }

    [Fact]
    public void FailedChecks_StillPermitFailForwardPathToExplicitFailureEnding_AndLockFurtherMutations()
    {
        var package = BuiltInExampleScenario.LoadValidatedPackage();
        var engine = new ScenarioProgressionEngine();
        var state = engine.CreateInitialState(package);
        var roomId = Guid.NewGuid();
        var playerA = ScenarioCallerContext.ForMember(roomId, Guid.NewGuid());
        var charA = Guid.NewGuid();

        // Fail spot_hidden check in tower-foyer.
        var failedSpot = ResolveWithServerContract(playerA.PlayerId, charA, "spotHidden", "regular", target: 40, roll: 88);
        Assert.False(failedSpot.Passed);
        var failStep1 = engine.ApplyActionAttempt(
            package,
            state,
            new ScenarioActionAttemptCommand(playerA, charA, 1, "tower-foyer", "inspect-logbook", failedSpot));
        Assert.True(failStep1.IsSuccess);
        Assert.Null(failStep1.GrantedPrivateClue);
        Assert.Null(failStep1.TriggeredPublicEventId);
        state = failStep1.State!;

        // Unconditional travel tower-foyer -> clock-stairwell.
        var toStairwell = engine.ApplySceneTransition(
            package,
            state,
            new ScenarioTransitionCommand(playerA, charA, 2, 0, "tower-foyer", "foyer-to-stairwell"));
        Assert.True(toStairwell.IsSuccess);
        state = toStairwell.State!;

        // Fail mechanical_repair hard check in clock-stairwell.
        var failedMech = ResolveWithServerContract(playerA.PlayerId, charA, "mechanical_repair", "hard", target: 50, roll: 91);
        Assert.False(failedMech.Passed);
        var failStep2 = engine.ApplyActionAttempt(
            package,
            state,
            new ScenarioActionAttemptCommand(playerA, charA, 3, "clock-stairwell", "pry-hatch", failedMech));
        Assert.True(failStep2.IsSuccess);
        Assert.Empty(failStep2.State!.TriggeredPublicEventIds);
        state = failStep2.State!;

        // Even with zero passed checks and zero unlocked events, fail-forward exit reaches explicit failure ending.
        var toFailureEnding = engine.ApplySceneTransition(
            package,
            state,
            new ScenarioTransitionCommand(playerA, charA, 4, 1, "clock-stairwell", "stairwell-to-failure-ending"));
        Assert.True(toFailureEnding.IsSuccess);
        state = toFailureEnding.State!;

        var endingView = engine.BuildViewerProjection(package, state, playerA).Projection!;
        Assert.Equal("ending-silent-retreat", endingView.CurrentScene.SceneId);
        Assert.True(endingView.CurrentScene.IsEnding);
        Assert.Equal(ScenarioEndingOutcomes.Failure, endingView.CurrentScene.EndingOutcome);
        Assert.Empty(endingView.AvailableActions);
        Assert.Empty(endingView.AvailableExits);

        // Further actions or transitions after reaching an ending must be rejected.
        var postEndingTransition = engine.ApplySceneTransition(
            package,
            state,
            new ScenarioTransitionCommand(playerA, charA, state.ProgressionRevision, state.TransitionCount, "ending-silent-retreat", "stairwell-to-foyer"));
        Assert.Equal(ScenarioProgressionErrorCode.ScenarioAlreadyEnded, postEndingTransition.Error);
    }

    [Fact]
    public void PublicEventUnlock_RevealsLockedExit_RetainsCluesAcrossScenes_AndReachesResolvedEnding()
    {
        var package = BuiltInExampleScenario.LoadValidatedPackage();
        var engine = new ScenarioProgressionEngine();
        var state = engine.CreateInitialState(package);
        var roomId = Guid.NewGuid();
        var playerA = ScenarioCallerContext.ForMember(roomId, Guid.NewGuid());
        var charA = Guid.NewGuid();

        // 1. Discover clue in tower-foyer.
        var foyerCheck = ResolveWithServerContract(playerA.PlayerId, charA, "spotHidden", "regular", 70, 20);
        state = engine.ApplyActionAttempt(
            package,
            state,
            new ScenarioActionAttemptCommand(playerA, charA, 1, "tower-foyer", "inspect-logbook", foyerCheck)).State!;

        // 2. Travel to telegraph-room and pass decode-tape (grants ev-gears-unlocked + private clue).
        state = engine.ApplySceneTransition(
            package,
            state,
            new ScenarioTransitionCommand(playerA, charA, 2, 0, "tower-foyer", "foyer-to-telegraph")).State!;

        var decodeCheck = ResolveWithServerContract(playerA.PlayerId, charA, "library_use", "regular", 65, 19);
        var decodeResult = engine.ApplyActionAttempt(
            package,
            state,
            new ScenarioActionAttemptCommand(playerA, charA, 3, "telegraph-room", "decode-tape", decodeCheck));
        Assert.True(decodeResult.IsSuccess);
        Assert.Equal("ev-gears-unlocked", decodeResult.TriggeredPublicEventId);
        state = decodeResult.State!;

        // 3. Travel telegraph-room -> clock-stairwell; stairwell-to-gears is now visible & usable.
        state = engine.ApplySceneTransition(
            package,
            state,
            new ScenarioTransitionCommand(playerA, charA, 4, 1, "telegraph-room", "telegraph-to-stairwell")).State!;

        var stairwellProj = engine.BuildViewerProjection(package, state, playerA).Projection!;
        Assert.Contains(stairwellProj.AvailableExits, exit => exit.ExitId == "stairwell-to-gears");
        Assert.Single(stairwellProj.TriggeredPublicEvents, ev => ev.EventId == "ev-gears-unlocked");

        // 4. Enter gear-chamber and transition to resolved ending while retaining both private clues.
        state = engine.ApplySceneTransition(
            package,
            state,
            new ScenarioTransitionCommand(playerA, charA, 5, 2, "clock-stairwell", "stairwell-to-gears")).State!;

        state = engine.ApplySceneTransition(
            package,
            state,
            new ScenarioTransitionCommand(playerA, charA, 6, 3, "gear-chamber", "gears-to-resolved-ending")).State!;

        var finalProj = engine.BuildViewerProjection(package, state, playerA).Projection!;
        Assert.Equal("ending-bell-silenced", finalProj.CurrentScene.SceneId);
        Assert.True(finalProj.CurrentScene.IsEnding);
        Assert.Equal(ScenarioEndingOutcomes.Resolved, finalProj.CurrentScene.EndingOutcome);
        Assert.Equal(2, finalProj.ViewerDiscoveredClues.Count);
        Assert.Equal("clue-torn-log", finalProj.ViewerDiscoveredClues[0].ClueId);
        Assert.Equal("clue-cipher-strip", finalProj.ViewerDiscoveredClues[1].ClueId);
    }

    [Fact]
    public void EnforcesBoundedCycleTransitionLimitAndCombatHiding()
    {
        var package = BuiltInExampleScenario.LoadValidatedPackage();
        var engine = new ScenarioProgressionEngine(maxTransitions: 3);
        var state = engine.CreateInitialState(package);
        var roomId = Guid.NewGuid();
        var playerA = ScenarioCallerContext.ForMember(roomId, Guid.NewGuid());
        var charA = Guid.NewGuid();

        // Combat hides available actions & exits without losing state.
        var combatProj = engine.BuildViewerProjection(package, state, playerA, combatActive: true).Projection!;
        Assert.Empty(combatProj.AvailableActions);
        Assert.Empty(combatProj.AvailableExits);

        // Cycle 3 times: foyer -> telegraph -> foyer -> telegraph.
        state = engine.ApplySceneTransition(package, state, new ScenarioTransitionCommand(playerA, charA, 1, 0, "tower-foyer", "foyer-to-telegraph")).State!;
        state = engine.ApplySceneTransition(package, state, new ScenarioTransitionCommand(playerA, charA, 2, 1, "telegraph-room", "telegraph-to-foyer")).State!;
        state = engine.ApplySceneTransition(package, state, new ScenarioTransitionCommand(playerA, charA, 3, 2, "tower-foyer", "foyer-to-telegraph")).State!;

        // 4th transition hits bounded runtime cycle limit.
        var limitHit = engine.ApplySceneTransition(
            package,
            state,
            new ScenarioTransitionCommand(playerA, charA, 4, 3, "telegraph-room", "telegraph-to-foyer"));
        Assert.False(limitHit.IsSuccess);
        Assert.Equal(ScenarioProgressionErrorCode.TransitionLimitReached, limitHit.Error);

        var cappedProj = engine.BuildViewerProjection(package, state, playerA).Projection!;
        Assert.Empty(cappedProj.AvailableExits);
    }

    [Fact]
    public void CheckOutcomeAdapter_RejectsInconsistentServerRecords()
    {
        var resolution = CheckEngine.Resolve(new CheckResolutionInput(60, "regular", 0, 0, 25));
        var inconsistentRecord = new GameCheckRecord(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            "spotHidden",
            Target: 60,
            Roll: 99,
            SuccessLevel: "failure",
            Passed: false,
            GameRevision: 1,
            DateTimeOffset.UtcNow);

        Assert.False(ScenarioCheckOutcomeAdapter.TryFromServerCheck(inconsistentRecord, resolution, out var parsed));
        Assert.Null(parsed);
        Assert.Throws<ArgumentException>(() => ScenarioCheckOutcomeAdapter.FromServerCheck(inconsistentRecord, resolution));
    }
}
