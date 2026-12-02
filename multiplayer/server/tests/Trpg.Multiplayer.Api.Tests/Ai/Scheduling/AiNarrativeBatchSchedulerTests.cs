using System.Text;
using Trpg.Multiplayer.Api.Ai.Scheduling;
using Xunit;

namespace Trpg.Multiplayer.Api.Tests.Ai.Scheduling;

public sealed class AiNarrativeBatchSchedulerTests
{
    [Fact]
    public void SubmitAndSeal_OrderedBatchWithMultiplePlayers_PreservesSubmissionOrderAndIdentity()
    {
        var scheduler = new AiNarrativeBatchScheduler();

        var first = scheduler.SubmitDeclaration("room-1", 1, "player-b", "char-b", "I inspect the locked drawer.");
        var second = scheduler.SubmitDeclaration("room-1", 1, "player-a", "char-a", "I guard the doorway.");
        var third = scheduler.SubmitDeclaration("room-1", 1, "player-c", "char-c", "我翻看桌上的旧日记。");

        Assert.True(first.Succeeded);
        Assert.True(second.Succeeded);
        Assert.True(third.Succeeded);
        Assert.NotNull(third.BatchSnapshot);
        Assert.Equal(3, third.BatchSnapshot.Declarations.Count);

        var beforeSeal = scheduler.TryGetRoomSnapshot("room-1");
        Assert.NotNull(beforeSeal);
        Assert.Equal(AiRoomBatchState.Collecting, beforeSeal.State);
        Assert.Null(beforeSeal.InFlightRequest);
        Assert.NotNull(beforeSeal.CollectingBatch);
        Assert.Equal(3, beforeSeal.CollectingBatch.Declarations.Count);

        var sealedResult = scheduler.SealBatch("room-1", 1);
        Assert.True(sealedResult.Succeeded);
        Assert.Null(sealedResult.ErrorCode);
        Assert.NotNull(sealedResult.Request);

        var request = sealedResult.Request;
        Assert.Equal("room-1", request.RoomId);
        Assert.NotEqual(Guid.Empty, request.RequestId);
        Assert.Equal(1, request.BaseRevision);
        Assert.Equal(3, request.Declarations.Count);

        Assert.Equal(1, request.Declarations[0].Order);
        Assert.Equal("player-b", request.Declarations[0].PlayerId);
        Assert.Equal("char-b", request.Declarations[0].CharacterId);
        Assert.Equal("I inspect the locked drawer.", request.Declarations[0].ActionText);
        Assert.Equal(Encoding.UTF8.GetByteCount("I inspect the locked drawer."), request.Declarations[0].TextUtf8Bytes);

        Assert.Equal(2, request.Declarations[1].Order);
        Assert.Equal("player-a", request.Declarations[1].PlayerId);
        Assert.Equal("char-a", request.Declarations[1].CharacterId);
        Assert.Equal("I guard the doorway.", request.Declarations[1].ActionText);

        Assert.Equal(3, request.Declarations[2].Order);
        Assert.Equal("player-c", request.Declarations[2].PlayerId);
        Assert.Equal("char-c", request.Declarations[2].CharacterId);
        Assert.Equal("我翻看桌上的旧日记。", request.Declarations[2].ActionText);
        Assert.Equal(Encoding.UTF8.GetByteCount("我翻看桌上的旧日记。"), request.Declarations[2].TextUtf8Bytes);

        var expectedTotalBytes = request.Declarations.Sum(d => d.TextUtf8Bytes);
        Assert.Equal(expectedTotalBytes, request.TotalTextUtf8Bytes);

        var afterSeal = scheduler.TryGetRoomSnapshot("room-1");
        Assert.NotNull(afterSeal);
        Assert.Equal(AiRoomBatchState.InFlight, afterSeal.State);
        Assert.Null(afterSeal.CollectingBatch);
        Assert.NotNull(afterSeal.InFlightRequest);
        Assert.Equal(request.RequestId, afterSeal.InFlightRequest.RequestId);
        Assert.Equal(1, afterSeal.InFlightRequest.BaseRevision);
        Assert.Equal(3, afterSeal.InFlightRequest.DeclarationCount);
        Assert.Equal(expectedTotalBytes, afterSeal.InFlightRequest.TotalTextUtf8Bytes);
    }

    [Fact]
    public void DeclarationsDoNotAutoSeal_AndEmptySealIsRejectedWithoutTrackingRoom()
    {
        var scheduler = new AiNarrativeBatchScheduler();

        var emptyUntracked = scheduler.SealBatch("room-empty", 1);
        Assert.False(emptyUntracked.Succeeded);
        Assert.Equal(AiBatchSchedulerErrorCodes.EmptyBatch, emptyUntracked.ErrorCode);
        Assert.Null(emptyUntracked.Request);
        Assert.Equal(0, scheduler.TrackedRoomCount);
        Assert.Null(scheduler.TryGetRoomSnapshot("room-empty"));

        var submit1 = scheduler.SubmitDeclaration("room-1", 1, "p1", "c1", "Action one.");
        var submit2 = scheduler.SubmitDeclaration("room-1", 1, "p2", "c2", "Action two.");
        Assert.True(submit1.Succeeded);
        Assert.True(submit2.Succeeded);

        var snapshot = scheduler.TryGetRoomSnapshot("room-1");
        Assert.NotNull(snapshot);
        Assert.Equal(AiRoomBatchState.Collecting, snapshot.State);
        Assert.Null(snapshot.InFlightRequest);

        var sealed1 = scheduler.SealBatch("room-1", 1);
        Assert.True(sealed1.Succeeded);
        Assert.NotNull(sealed1.Request);
        Assert.True(scheduler.CompleteRequest(sealed1.Request.Token).Succeeded);

        var emptyAfterComplete = scheduler.SealBatch("room-1", 1);
        Assert.False(emptyAfterComplete.Succeeded);
        Assert.Equal(AiBatchSchedulerErrorCodes.EmptyBatch, emptyAfterComplete.ErrorCode);
    }

    [Fact]
    public void DuplicatePlayerDeclaration_SameOrDifferentCharacter_RejectedWithoutMutation()
    {
        var scheduler = new AiNarrativeBatchScheduler();

        var initial = scheduler.SubmitDeclaration("room-1", 1, "player-1", "char-1", "Original public action.");
        Assert.True(initial.Succeeded);

        var dupSameChar = scheduler.SubmitDeclaration("room-1", 1, "player-1", "char-1", "Silent replacement attempt.");
        Assert.False(dupSameChar.Succeeded);
        Assert.Equal(AiBatchSchedulerErrorCodes.DuplicatePlayerDeclaration, dupSameChar.ErrorCode);
        Assert.Null(dupSameChar.AcceptedDeclaration);

        var dupOtherChar = scheduler.SubmitDeclaration("room-1", 1, "player-1", "char-2", "Second character attempt.");
        Assert.False(dupOtherChar.Succeeded);
        Assert.Equal(AiBatchSchedulerErrorCodes.DuplicatePlayerDeclaration, dupOtherChar.ErrorCode);
        Assert.Null(dupOtherChar.AcceptedDeclaration);

        var snapshot = scheduler.TryGetRoomSnapshot("room-1");
        Assert.NotNull(snapshot);
        Assert.NotNull(snapshot.CollectingBatch);
        Assert.Single(snapshot.CollectingBatch.Declarations);
        Assert.Equal("char-1", snapshot.CollectingBatch.Declarations[0].CharacterId);
        Assert.Equal("Original public action.", snapshot.CollectingBatch.Declarations[0].ActionText);
    }

    [Fact]
    public void DuplicateCharacterByDifferentPlayer_RejectedWithoutMutation()
    {
        var scheduler = new AiNarrativeBatchScheduler();

        var initial = scheduler.SubmitDeclaration("room-1", 1, "player-1", "char-shared", "First player action.");
        Assert.True(initial.Succeeded);

        var conflict = scheduler.SubmitDeclaration("room-1", 1, "player-2", "char-shared", "Conflicting character action.");
        Assert.False(conflict.Succeeded);
        Assert.Equal(AiBatchSchedulerErrorCodes.DuplicateCharacterDeclaration, conflict.ErrorCode);
        Assert.Null(conflict.AcceptedDeclaration);

        var snapshot = scheduler.TryGetRoomSnapshot("room-1");
        Assert.NotNull(snapshot);
        Assert.NotNull(snapshot.CollectingBatch);
        Assert.Single(snapshot.CollectingBatch.Declarations);
        Assert.Equal("player-1", snapshot.CollectingBatch.Declarations[0].PlayerId);
        Assert.Equal("First player action.", snapshot.CollectingBatch.Declarations[0].ActionText);
    }

    [Fact]
    public void WhileInFlight_RejectsNewDeclarationsAndSealsForSameRoom()
    {
        var scheduler = new AiNarrativeBatchScheduler();

        Assert.True(scheduler.SubmitDeclaration("room-1", 3, "p1", "c1", "Inspect the altar.").Succeeded);
        var sealedResult = scheduler.SealBatch("room-1", 3);
        Assert.True(sealedResult.Succeeded);
        Assert.NotNull(sealedResult.Request);

        var submitDuringInFlight = scheduler.SubmitDeclaration("room-1", 3, "p2", "c2", "Wait outside.");
        Assert.False(submitDuringInFlight.Succeeded);
        Assert.Equal(AiBatchSchedulerErrorCodes.RequestInFlight, submitDuringInFlight.ErrorCode);

        var secondSeal = scheduler.SealBatch("room-1", 3);
        Assert.False(secondSeal.Succeeded);
        Assert.Equal(AiBatchSchedulerErrorCodes.RequestInFlight, secondSeal.ErrorCode);

        var snapshot = scheduler.TryGetRoomSnapshot("room-1");
        Assert.NotNull(snapshot);
        Assert.Equal(AiRoomBatchState.InFlight, snapshot.State);
        Assert.Null(snapshot.CollectingBatch);
        Assert.NotNull(snapshot.InFlightRequest);
        Assert.Equal(sealedResult.Request.RequestId, snapshot.InFlightRequest.RequestId);
    }

    [Fact]
    public void IndependentRooms_AreFullyIsolatedAcrossBatchingSealingCompletionAndRemoval()
    {
        var scheduler = new AiNarrativeBatchScheduler();

        Assert.True(scheduler.SubmitDeclaration("room-a", 1, "p1", "c1", "Room A action.").Succeeded);
        var sealA = scheduler.SealBatch("room-a", 1);
        Assert.True(sealA.Succeeded);
        Assert.NotNull(sealA.Request);

        Assert.True(scheduler.SubmitDeclaration("room-b", 1, "p1", "c1", "Room B action.").Succeeded);
        var sealB = scheduler.SealBatch("room-b", 1);
        Assert.True(sealB.Succeeded);
        Assert.NotNull(sealB.Request);
        Assert.NotEqual(sealA.Request.RequestId, sealB.Request.RequestId);

        var wrongRoomComplete = scheduler.CompleteRequest("room-b", sealA.Request.RequestId, 1);
        Assert.False(wrongRoomComplete.Succeeded);
        Assert.Equal(AiBatchSchedulerErrorCodes.RequestTokenMismatch, wrongRoomComplete.ErrorCode);

        var invalidateA = scheduler.InvalidateRevision("room-a", 2);
        Assert.True(invalidateA.Succeeded);
        Assert.Equal(sealA.Request.RequestId, invalidateA.InvalidatedRequestId);

        var removeA = scheduler.RemoveRoom("room-a");
        Assert.True(removeA.Succeeded);
        Assert.True(removeA.WasTracked);

        var snapshotB = scheduler.TryGetRoomSnapshot("room-b");
        Assert.NotNull(snapshotB);
        Assert.Equal(AiRoomBatchState.InFlight, snapshotB.State);
        Assert.Equal(1, snapshotB.CanonicalRevision);
        Assert.True(scheduler.CompleteRequest(sealB.Request.Token).Succeeded);
    }

    [Fact]
    public void StaleAndFutureRevisionPolicy_ExplicitInvalidationRetainsHighWatermarkAndRejectsLateCompletion()
    {
        var scheduler = new AiNarrativeBatchScheduler();

        var untrackedInvalidation = scheduler.InvalidateRevision("untracked-room", 5);
        Assert.True(untrackedInvalidation.Succeeded);
        Assert.False(untrackedInvalidation.RoomTracked);
        Assert.Equal(0, scheduler.TrackedRoomCount);

        Assert.True(scheduler.SubmitDeclaration("room-1", 5, "p1", "c1", "Rev 5 collecting.").Succeeded);

        var staleSubmit = scheduler.SubmitDeclaration("room-1", 4, "p2", "c2", "Rev 4 stale.");
        Assert.False(staleSubmit.Succeeded);
        Assert.Equal(AiBatchSchedulerErrorCodes.StaleRevision, staleSubmit.ErrorCode);

        var staleSeal = scheduler.SealBatch("room-1", 4);
        Assert.False(staleSeal.Succeeded);
        Assert.Equal(AiBatchSchedulerErrorCodes.StaleRevision, staleSeal.ErrorCode);

        var staleInvalidate = scheduler.InvalidateRevision("room-1", 4);
        Assert.False(staleInvalidate.Succeeded);
        Assert.Equal(AiBatchSchedulerErrorCodes.StaleRevision, staleInvalidate.ErrorCode);

        var sameRevInvalidate = scheduler.InvalidateRevision("room-1", 5);
        Assert.True(sameRevInvalidate.Succeeded);
        Assert.True(sameRevInvalidate.RoomTracked);
        Assert.False(sameRevInvalidate.RevisionAdvanced);
        Assert.False(sameRevInvalidate.DiscardedCollectingBatch);
        Assert.NotNull(scheduler.TryGetRoomSnapshot("room-1")?.CollectingBatch);

        var advanceCollecting = scheduler.InvalidateRevision("room-1", 6);
        Assert.True(advanceCollecting.Succeeded);
        Assert.True(advanceCollecting.RevisionAdvanced);
        Assert.Equal(5L, advanceCollecting.PreviousRevision);
        Assert.Equal(6L, advanceCollecting.CanonicalRevision);
        Assert.True(advanceCollecting.DiscardedCollectingBatch);
        Assert.Null(advanceCollecting.InvalidatedRequestId);

        var idleAtRev6 = scheduler.TryGetRoomSnapshot("room-1");
        Assert.NotNull(idleAtRev6);
        Assert.Equal(AiRoomBatchState.Idle, idleAtRev6.State);
        Assert.Equal(6, idleAtRev6.CanonicalRevision);
        Assert.Null(idleAtRev6.CollectingBatch);

        var regressedSubmit = scheduler.SubmitDeclaration("room-1", 5, "p1", "c1", "Attempt regress.");
        Assert.False(regressedSubmit.Succeeded);
        Assert.Equal(AiBatchSchedulerErrorCodes.StaleRevision, regressedSubmit.ErrorCode);

        Assert.True(scheduler.SubmitDeclaration("room-1", 6, "p1", "c1", "Rev 6 action.").Succeeded);
        var seal6 = scheduler.SealBatch("room-1", 6);
        Assert.True(seal6.Succeeded);
        Assert.NotNull(seal6.Request);

        var advanceInFlight = scheduler.InvalidateRevision("room-1", 7);
        Assert.True(advanceInFlight.Succeeded);
        Assert.True(advanceInFlight.RevisionAdvanced);
        Assert.False(advanceInFlight.DiscardedCollectingBatch);
        Assert.Equal(seal6.Request.RequestId, advanceInFlight.InvalidatedRequestId);

        var lateComplete = scheduler.CompleteRequest(seal6.Request.Token);
        Assert.False(lateComplete.Succeeded);
        Assert.Equal(AiBatchSchedulerErrorCodes.RequestInvalidated, lateComplete.ErrorCode);

        var lateFail = scheduler.FailRequest(seal6.Request.Token, AiRequestFailureReason.Timeout);
        Assert.False(lateFail.Succeeded);
        Assert.Equal(AiBatchSchedulerErrorCodes.RequestInvalidated, lateFail.ErrorCode);

        var lateCancel = scheduler.CancelRequest(seal6.Request.Token);
        Assert.False(lateCancel.Succeeded);
        Assert.Equal(AiBatchSchedulerErrorCodes.RequestInvalidated, lateCancel.ErrorCode);

        Assert.Equal(7L, scheduler.TryGetRoomSnapshot("room-1")?.CanonicalRevision);
    }

    [Fact]
    public void TrustedNewerRevisionOnEntry_InvalidatesObsoleteCollectingOrInFlightWithoutRegressing()
    {
        var scheduler = new AiNarrativeBatchScheduler();

        Assert.True(scheduler.SubmitDeclaration("room-1", 1, "p1", "c1", "Old collecting action.").Succeeded);

        var submitAtRev2 = scheduler.SubmitDeclaration("room-1", 2, "p2", "c2", "New rev 2 action.");
        Assert.True(submitAtRev2.Succeeded);
        Assert.True(submitAtRev2.RevisionAdvanced);
        Assert.True(submitAtRev2.DiscardedObsoleteCollecting);
        Assert.Null(submitAtRev2.InvalidatedRequestId);
        Assert.NotNull(submitAtRev2.BatchSnapshot);
        Assert.Equal(2, submitAtRev2.BatchSnapshot.BaseRevision);
        Assert.Single(submitAtRev2.BatchSnapshot.Declarations);
        Assert.Equal("p2", submitAtRev2.BatchSnapshot.Declarations[0].PlayerId);

        var sealAtFutureRev3 = scheduler.SealBatch("room-1", 3);
        Assert.False(sealAtFutureRev3.Succeeded);
        Assert.Equal(AiBatchSchedulerErrorCodes.RevisionMismatch, sealAtFutureRev3.ErrorCode);
        Assert.True(sealAtFutureRev3.RevisionAdvanced);
        Assert.True(sealAtFutureRev3.DiscardedObsoleteCollecting);
        Assert.Equal(3L, scheduler.TryGetRoomSnapshot("room-1")?.CanonicalRevision);
        Assert.Equal(AiRoomBatchState.Idle, scheduler.TryGetRoomSnapshot("room-1")?.State);

        Assert.True(scheduler.SubmitDeclaration("room-1", 3, "p1", "c1", "Rev 3 action.").Succeeded);
        var seal3 = scheduler.SealBatch("room-1", 3);
        Assert.True(seal3.Succeeded);
        Assert.NotNull(seal3.Request);

        var submitAtRev4WhileInFlight = scheduler.SubmitDeclaration("room-1", 4, "p3", "c3", "Rev 4 entry invalidates rev 3.");
        Assert.True(submitAtRev4WhileInFlight.Succeeded);
        Assert.True(submitAtRev4WhileInFlight.RevisionAdvanced);
        Assert.Equal(seal3.Request.RequestId, submitAtRev4WhileInFlight.InvalidatedRequestId);

        var lateRev3 = scheduler.CompleteRequest(seal3.Request.Token);
        Assert.False(lateRev3.Succeeded);
        Assert.Equal(AiBatchSchedulerErrorCodes.RequestInvalidated, lateRev3.ErrorCode);

        var staleRev3Submit = scheduler.SubmitDeclaration("room-1", 3, "p2", "c2", "Stale rev 3.");
        Assert.False(staleRev3Submit.Succeeded);
        Assert.Equal(AiBatchSchedulerErrorCodes.StaleRevision, staleRev3Submit.ErrorCode);
    }

    [Theory]
    [InlineData((int)AiNarrativeRequestOutcome.Completed)]
    [InlineData((int)AiNarrativeRequestOutcome.Failed)]
    [InlineData((int)AiNarrativeRequestOutcome.Cancelled)]
    public void TerminalTransitions_ExactlyOnce_RejectDuplicateAndWrongTokens_AndAllowNewBatchAtSameRevision(
        int firstOutcomeValue)
    {
        var firstOutcome = (AiNarrativeRequestOutcome)firstOutcomeValue;
        var scheduler = new AiNarrativeBatchScheduler();

        Assert.True(scheduler.SubmitDeclaration("room-1", 2, "p1", "c1", "Check the bookshelf.").Succeeded);
        var seal1 = scheduler.SealBatch("room-1", 2);
        Assert.True(seal1.Succeeded);
        Assert.NotNull(seal1.Request);
        var token1 = seal1.Request.Token;

        Assert.Equal(
            AiBatchSchedulerErrorCodes.RequestTokenMismatch,
            scheduler.CompleteRequest("room-1", Guid.NewGuid(), 2).ErrorCode);
        Assert.Equal(
            AiBatchSchedulerErrorCodes.StaleRevision,
            scheduler.CompleteRequest("room-1", token1.RequestId, 1).ErrorCode);
        Assert.Equal(
            AiBatchSchedulerErrorCodes.RequestTokenMismatch,
            scheduler.CompleteRequest("room-1", token1.RequestId, 3).ErrorCode);
        Assert.Equal(
            AiBatchSchedulerErrorCodes.RoomNotFound,
            scheduler.CompleteRequest("room-other", token1.RequestId, 2).ErrorCode);

        AiRequestTransitionResult terminalResult = firstOutcome switch
        {
            AiNarrativeRequestOutcome.Completed => scheduler.CompleteRequest(token1),
            AiNarrativeRequestOutcome.Failed => scheduler.FailRequest(token1, AiRequestFailureReason.ValidationFailed),
            AiNarrativeRequestOutcome.Cancelled => scheduler.CancelRequest(token1),
            _ => throw new ArgumentOutOfRangeException(nameof(firstOutcome))
        };

        Assert.True(terminalResult.Succeeded);
        Assert.NotNull(terminalResult.TerminalSummary);
        Assert.Equal(firstOutcome, terminalResult.TerminalSummary.Outcome);
        Assert.Equal(token1.RequestId, terminalResult.TerminalSummary.RequestId);
        Assert.Equal(2, terminalResult.TerminalSummary.BaseRevision);
        if (firstOutcome == AiNarrativeRequestOutcome.Failed)
        {
            Assert.Equal(AiRequestFailureReason.ValidationFailed, terminalResult.TerminalSummary.FailureReason);
        }
        else
        {
            Assert.Null(terminalResult.TerminalSummary.FailureReason);
        }

        Assert.Equal(AiBatchSchedulerErrorCodes.RequestAlreadyTerminal, scheduler.CompleteRequest(token1).ErrorCode);
        Assert.Equal(AiBatchSchedulerErrorCodes.RequestAlreadyTerminal, scheduler.FailRequest(token1).ErrorCode);
        Assert.Equal(AiBatchSchedulerErrorCodes.RequestAlreadyTerminal, scheduler.CancelRequest(token1).ErrorCode);

        Assert.True(scheduler.SubmitDeclaration("room-1", 2, "p1", "c1", "Second batch at same revision.").Succeeded);
        var seal2 = scheduler.SealBatch("room-1", 2);
        Assert.True(seal2.Succeeded);
        Assert.NotNull(seal2.Request);
        Assert.NotEqual(token1.RequestId, seal2.Request.RequestId);

        var oldTokenAgainstNewInFlight = scheduler.CompleteRequest(token1);
        Assert.False(oldTokenAgainstNewInFlight.Succeeded);
        Assert.Equal(AiBatchSchedulerErrorCodes.RequestAlreadyTerminal, oldTokenAgainstNewInFlight.ErrorCode);

        var complete2 = scheduler.CompleteRequest(seal2.Request.Token);
        Assert.True(complete2.Succeeded);

        Assert.True(scheduler.SubmitDeclaration("room-1", 2, "p2", "c2", "Third batch at same revision.").Succeeded);
        var seal3 = scheduler.SealBatch("room-1", 2);
        Assert.True(seal3.Succeeded);
        Assert.NotNull(seal3.Request);

        var veryOldTokenAgainstThirdInFlight = scheduler.CompleteRequest(token1);
        Assert.False(veryOldTokenAgainstThirdInFlight.Succeeded);
        Assert.Equal(AiBatchSchedulerErrorCodes.RequestTokenMismatch, veryOldTokenAgainstThirdInFlight.ErrorCode);
        Assert.True(scheduler.CompleteRequest(seal3.Request.Token).Succeeded);
    }

    [Fact]
    public void LateCompletionAfterRoomCloseAndRecreate_IsAlwaysRejected()
    {
        var scheduler = new AiNarrativeBatchScheduler();

        Assert.True(scheduler.SubmitDeclaration("room-1", 1, "p1", "c1", "Action before close.").Succeeded);
        var seal1 = scheduler.SealBatch("room-1", 1);
        Assert.True(seal1.Succeeded);
        Assert.NotNull(seal1.Request);
        var oldToken = seal1.Request.Token;

        var removed = scheduler.RemoveRoom("room-1");
        Assert.True(removed.Succeeded);
        Assert.True(removed.WasTracked);
        Assert.False(removed.HadCollectingBatch);
        Assert.Equal(oldToken.RequestId, removed.CancelledInFlightRequestId);
        Assert.Equal(1L, removed.LastKnownRevision);
        Assert.Equal(0, scheduler.TrackedRoomCount);
        Assert.Null(scheduler.TryGetRoomSnapshot("room-1"));

        Assert.Equal(AiBatchSchedulerErrorCodes.RoomNotFound, scheduler.CompleteRequest(oldToken).ErrorCode);
        Assert.Equal(AiBatchSchedulerErrorCodes.RoomNotFound, scheduler.FailRequest(oldToken).ErrorCode);
        Assert.Equal(AiBatchSchedulerErrorCodes.RoomNotFound, scheduler.CancelRequest(oldToken).ErrorCode);

        Assert.True(scheduler.SubmitDeclaration("room-1", 1, "p2", "c2", "Recreated room collecting.").Succeeded);
        Assert.Equal(AiBatchSchedulerErrorCodes.NoActiveRequest, scheduler.CompleteRequest(oldToken).ErrorCode);

        var seal2 = scheduler.SealBatch("room-1", 1);
        Assert.True(seal2.Succeeded);
        Assert.NotNull(seal2.Request);
        Assert.NotEqual(oldToken.RequestId, seal2.Request.RequestId);

        Assert.Equal(AiBatchSchedulerErrorCodes.RequestTokenMismatch, scheduler.CompleteRequest(oldToken).ErrorCode);
        Assert.Equal(AiBatchSchedulerErrorCodes.RequestTokenMismatch, scheduler.FailRequest(oldToken).ErrorCode);
        Assert.Equal(AiBatchSchedulerErrorCodes.RequestTokenMismatch, scheduler.CancelRequest(oldToken).ErrorCode);

        Assert.True(scheduler.CompleteRequest(seal2.Request.Token).Succeeded);
    }

    [Fact]
    public void MalformedInputs_FailClosedWithoutTrackingRoomsOrMutatingState()
    {
        var scheduler = new AiNarrativeBatchScheduler();
        var oversizedId = new string('r', AiNarrativeBatchScheduler.MaxIdUtf8Bytes + 1);
        var loneHighSurrogate = "bad\uD800text";
        var loneLowSurrogate = "bad\uDC00text";

        Assert.Equal(AiBatchSchedulerErrorCodes.InvalidRoomId, scheduler.SubmitDeclaration("", 1, "p1", "c1", "ok").ErrorCode);
        Assert.Equal(AiBatchSchedulerErrorCodes.InvalidRoomId, scheduler.SubmitDeclaration("   ", 1, "p1", "c1", "ok").ErrorCode);
        Assert.Equal(AiBatchSchedulerErrorCodes.InvalidRoomId, scheduler.SubmitDeclaration(" room-1", 1, "p1", "c1", "ok").ErrorCode);
        Assert.Equal(AiBatchSchedulerErrorCodes.InvalidRoomId, scheduler.SubmitDeclaration("room-1\n", 1, "p1", "c1", "ok").ErrorCode);
        Assert.Equal(AiBatchSchedulerErrorCodes.InvalidRoomId, scheduler.SubmitDeclaration(loneHighSurrogate, 1, "p1", "c1", "ok").ErrorCode);
        Assert.Equal(AiBatchSchedulerErrorCodes.InvalidRoomId, scheduler.SubmitDeclaration(oversizedId, 1, "p1", "c1", "ok").ErrorCode);

        Assert.Equal(AiBatchSchedulerErrorCodes.InvalidBaseRevision, scheduler.SubmitDeclaration("room-1", 0, "p1", "c1", "ok").ErrorCode);
        Assert.Equal(AiBatchSchedulerErrorCodes.InvalidBaseRevision, scheduler.SubmitDeclaration("room-1", -5, "p1", "c1", "ok").ErrorCode);
        Assert.Equal(AiBatchSchedulerErrorCodes.InvalidBaseRevision, scheduler.SubmitDeclaration("room-1", long.MinValue, "p1", "c1", "ok").ErrorCode);

        Assert.Equal(AiBatchSchedulerErrorCodes.InvalidPlayerId, scheduler.SubmitDeclaration("room-1", 1, "", "c1", "ok").ErrorCode);
        Assert.Equal(AiBatchSchedulerErrorCodes.InvalidPlayerId, scheduler.SubmitDeclaration("room-1", 1, "p1 ", "c1", "ok").ErrorCode);
        Assert.Equal(AiBatchSchedulerErrorCodes.InvalidPlayerId, scheduler.SubmitDeclaration("room-1", 1, "p\t1", "c1", "ok").ErrorCode);
        Assert.Equal(AiBatchSchedulerErrorCodes.InvalidPlayerId, scheduler.SubmitDeclaration("room-1", 1, oversizedId, "c1", "ok").ErrorCode);

        Assert.Equal(AiBatchSchedulerErrorCodes.InvalidCharacterId, scheduler.SubmitDeclaration("room-1", 1, "p1", "", "ok").ErrorCode);
        Assert.Equal(AiBatchSchedulerErrorCodes.InvalidCharacterId, scheduler.SubmitDeclaration("room-1", 1, "p1", " c1", "ok").ErrorCode);
        Assert.Equal(AiBatchSchedulerErrorCodes.InvalidCharacterId, scheduler.SubmitDeclaration("room-1", 1, "p1", loneLowSurrogate, "ok").ErrorCode);

        Assert.Equal(AiBatchSchedulerErrorCodes.InvalidActionText, scheduler.SubmitDeclaration("room-1", 1, "p1", "c1", "").ErrorCode);
        Assert.Equal(AiBatchSchedulerErrorCodes.InvalidActionText, scheduler.SubmitDeclaration("room-1", 1, "p1", "c1", " \t\r\n ").ErrorCode);
        Assert.Equal(AiBatchSchedulerErrorCodes.InvalidActionText, scheduler.SubmitDeclaration("room-1", 1, "p1", "c1", "\u3000").ErrorCode);
        Assert.Equal(AiBatchSchedulerErrorCodes.InvalidActionText, scheduler.SubmitDeclaration("room-1", 1, "p1", "c1", "hello\0world").ErrorCode);
        Assert.Equal(AiBatchSchedulerErrorCodes.InvalidActionText, scheduler.SubmitDeclaration("room-1", 1, "p1", "c1", loneHighSurrogate).ErrorCode);
        Assert.Equal(AiBatchSchedulerErrorCodes.InvalidActionText, scheduler.SubmitDeclaration("room-1", 1, "p1", "c1", loneLowSurrogate).ErrorCode);

        var ascii1025 = new string('a', AiNarrativeBatchScheduler.MaxDeclarationTextUtf8Bytes + 1);
        Assert.Equal(AiBatchSchedulerErrorCodes.ActionTextTooLarge, scheduler.SubmitDeclaration("room-1", 1, "p1", "c1", ascii1025).ErrorCode);

        var cjk1026Bytes = new string('探', 342);
        Assert.Equal(1026, Encoding.UTF8.GetByteCount(cjk1026Bytes));
        Assert.Equal(AiBatchSchedulerErrorCodes.ActionTextTooLarge, scheduler.SubmitDeclaration("room-1", 1, "p1", "c1", cjk1026Bytes).ErrorCode);

        Assert.Equal(AiBatchSchedulerErrorCodes.InvalidRoomId, scheduler.SealBatch(" ", 1).ErrorCode);
        Assert.Equal(AiBatchSchedulerErrorCodes.InvalidBaseRevision, scheduler.SealBatch("room-1", 0).ErrorCode);
        Assert.Equal(AiBatchSchedulerErrorCodes.InvalidRequestId, scheduler.CompleteRequest("room-1", Guid.Empty, 1).ErrorCode);
        Assert.Equal(AiBatchSchedulerErrorCodes.InvalidBaseRevision, scheduler.CompleteRequest("room-1", Guid.NewGuid(), 0).ErrorCode);
        Assert.Equal(AiBatchSchedulerErrorCodes.InvalidRoomId, scheduler.CompleteRequest((AiNarrativeRequestToken)null!).ErrorCode);
        Assert.Equal(
            AiBatchSchedulerErrorCodes.InvalidFailureReason,
            scheduler.FailRequest("room-1", Guid.NewGuid(), 1, (AiRequestFailureReason)999).ErrorCode);
        Assert.Equal(AiBatchSchedulerErrorCodes.InvalidRoomId, scheduler.InvalidateRevision("", 1).ErrorCode);
        Assert.Equal(AiBatchSchedulerErrorCodes.InvalidBaseRevision, scheduler.InvalidateRevision("room-1", 0).ErrorCode);
        Assert.Equal(AiBatchSchedulerErrorCodes.InvalidRoomId, scheduler.RemoveRoom("\0").ErrorCode);
        Assert.Null(scheduler.TryGetRoomSnapshot(" "));

        Assert.Equal(0, scheduler.TrackedRoomCount);

        var cjk1023Bytes = new string('探', 341);
        Assert.Equal(1023, Encoding.UTF8.GetByteCount(cjk1023Bytes));
        Assert.True(scheduler.SubmitDeclaration("room-utf8", 1, "p1", "c1", cjk1023Bytes).Succeeded);

        var exact1024Ascii = new string('b', AiNarrativeBatchScheduler.MaxDeclarationTextUtf8Bytes);
        Assert.True(scheduler.SubmitDeclaration("room-utf8", 1, "p2", "c2", exact1024Ascii).Succeeded);

        var validSurrogatePair = "Search with lantern 🔦";
        Assert.True(scheduler.SubmitDeclaration("room-utf8", 1, "p3", "c3", validSurrogatePair).Succeeded);
    }

    [Theory]
    [InlineData("bad\u0007text")]
    [InlineData("bad\u001Btext")]
    [InlineData("bad\u007Ftext")]
    [InlineData("bad\u0085text")]
    public void Submit_ControlCharactersRejectedBeforeTrackingRoom(string action)
    {
        var scheduler = new AiNarrativeBatchScheduler();
        var result = scheduler.SubmitDeclaration("room-1", 1, "p1", "c1", action);
        Assert.Equal(AiBatchSchedulerErrorCodes.InvalidActionText, result.ErrorCode);
        Assert.Equal(0, scheduler.TrackedRoomCount);
    }

    [Fact]
    public void SnapshotsAndSealedRequests_AreImmutableDefensiveCopies()
    {
        var scheduler = new AiNarrativeBatchScheduler();

        var firstSubmit = scheduler.SubmitDeclaration("room-1", 1, "p1", "c1", "First action.");
        Assert.True(firstSubmit.Succeeded);
        Assert.NotNull(firstSubmit.BatchSnapshot);

        var firstSnapshotList = firstSubmit.BatchSnapshot.Declarations;
        Assert.IsNotType<List<AiPlayerActionDeclaration>>(firstSnapshotList);
        Assert.IsNotType<AiPlayerActionDeclaration[]>(firstSnapshotList);
        Assert.Throws<NotSupportedException>(() =>
            ((IList<AiPlayerActionDeclaration>)firstSnapshotList).Add(
                new AiPlayerActionDeclaration(99, "attacker", "char-x", "Injected", 8)));

        var secondSubmit = scheduler.SubmitDeclaration("room-1", 1, "p2", "c2", "Second action.");
        Assert.True(secondSubmit.Succeeded);
        Assert.NotNull(secondSubmit.BatchSnapshot);

        Assert.Single(firstSnapshotList);
        Assert.Equal(2, secondSubmit.BatchSnapshot.Declarations.Count);

        var sealedResult = scheduler.SealBatch("room-1", 1);
        Assert.True(sealedResult.Succeeded);
        Assert.NotNull(sealedResult.Request);

        var sealedDeclarations = sealedResult.Request.Declarations;
        Assert.IsNotType<List<AiPlayerActionDeclaration>>(sealedDeclarations);
        Assert.IsNotType<AiPlayerActionDeclaration[]>(sealedDeclarations);
        Assert.Throws<NotSupportedException>(() =>
            ((IList<AiPlayerActionDeclaration>)sealedDeclarations).Clear());

        Assert.True(scheduler.CompleteRequest(sealedResult.Request.Token).Succeeded);
        Assert.True(scheduler.RemoveRoom("room-1").Succeeded);

        Assert.Equal(2, sealedDeclarations.Count);
        Assert.Equal("First action.", sealedDeclarations[0].ActionText);
        Assert.Equal("Second action.", sealedDeclarations[1].ActionText);
    }

    [Fact]
    public void ErrorsAndRedactedToString_NeverLeakRawActionTextOrIdentifiers()
    {
        var scheduler = new AiNarrativeBatchScheduler();
        const string secretRoom = "room-secret-canary-42";
        const string secretPlayer = "player-secret-canary-99";
        const string secretChar = "char-secret-canary-77";
        const string secretAction = "CANARY_RAW_ACTION_TEXT_DO_NOT_LEAK";
        var tooLargeSecretAction = secretAction + new string('x', AiNarrativeBatchScheduler.MaxDeclarationTextUtf8Bytes);

        var tooLargeResult = scheduler.SubmitDeclaration(secretRoom, 1, secretPlayer, secretChar, tooLargeSecretAction);
        Assert.False(tooLargeResult.Succeeded);
        AssertNoSensitiveLeaks(tooLargeResult.ErrorCode, tooLargeResult.ErrorMessage, tooLargeResult.ToString());

        var accepted = scheduler.SubmitDeclaration(secretRoom, 1, secretPlayer, secretChar, secretAction);
        Assert.True(accepted.Succeeded);
        Assert.NotNull(accepted.AcceptedDeclaration);
        Assert.NotNull(accepted.BatchSnapshot);

        var duplicate = scheduler.SubmitDeclaration(secretRoom, 1, secretPlayer, secretChar, secretAction);
        Assert.False(duplicate.Succeeded);
        AssertNoSensitiveLeaks(duplicate.ErrorCode, duplicate.ErrorMessage, duplicate.ToString());

        var roomSnapshot = scheduler.TryGetRoomSnapshot(secretRoom);
        Assert.NotNull(roomSnapshot);

        var sealedResult = scheduler.SealBatch(secretRoom, 1);
        Assert.True(sealedResult.Succeeded);
        Assert.NotNull(sealedResult.Request);
        var requestIdText = sealedResult.Request.RequestId.ToString();

        var inFlightSnapshot = scheduler.TryGetRoomSnapshot(secretRoom);
        Assert.NotNull(inFlightSnapshot);
        Assert.NotNull(inFlightSnapshot.InFlightRequest);

        var completed = scheduler.CompleteRequest(sealedResult.Request.Token);
        Assert.True(completed.Succeeded);
        Assert.NotNull(completed.TerminalSummary);

        var invalidation = scheduler.InvalidateRevision(secretRoom, 2);
        var removal = scheduler.RemoveRoom(secretRoom);

        string[] redactedOutputs =
        [
            accepted.ToString(),
            accepted.AcceptedDeclaration.ToString(),
            accepted.BatchSnapshot.ToString(),
            roomSnapshot.ToString(),
            sealedResult.ToString(),
            sealedResult.Request.ToString(),
            sealedResult.Request.Token.ToString(),
            inFlightSnapshot.ToString(),
            inFlightSnapshot.InFlightRequest.ToString(),
            completed.ToString(),
            completed.TerminalSummary.ToString(),
            invalidation.ToString(),
            removal.ToString()
        ];

        foreach (var text in redactedOutputs)
        {
            Assert.DoesNotContain(secretAction, text, StringComparison.Ordinal);
            Assert.DoesNotContain(secretRoom, text, StringComparison.Ordinal);
            Assert.DoesNotContain(secretPlayer, text, StringComparison.Ordinal);
            Assert.DoesNotContain(secretChar, text, StringComparison.Ordinal);
            Assert.DoesNotContain(requestIdText, text, StringComparison.Ordinal);
        }

        static void AssertNoSensitiveLeaks(string? errorCode, string? errorMessage, string toStringValue)
        {
            Assert.NotNull(errorCode);
            Assert.NotNull(errorMessage);
            foreach (var surface in new[] { errorCode, errorMessage, toStringValue })
            {
                Assert.DoesNotContain(secretAction, surface, StringComparison.Ordinal);
                Assert.DoesNotContain(secretRoom, surface, StringComparison.Ordinal);
                Assert.DoesNotContain(secretPlayer, surface, StringComparison.Ordinal);
                Assert.DoesNotContain(secretChar, surface, StringComparison.Ordinal);
            }
        }
    }
}
