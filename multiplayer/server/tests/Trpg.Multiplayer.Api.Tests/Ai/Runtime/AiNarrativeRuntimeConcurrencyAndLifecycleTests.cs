using Trpg.Multiplayer.Api.Ai.Gateway;
using Trpg.Multiplayer.Api.Ai.Narrative;
using Trpg.Multiplayer.Api.Ai.Runtime;
using Xunit;
using static Trpg.Multiplayer.Api.Tests.Ai.Runtime.AiNarrativeRuntimeOrchestratorTests;

namespace Trpg.Multiplayer.Api.Tests.Ai.Runtime;

public sealed class AiNarrativeRuntimeConcurrencyAndLifecycleTests
{
    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(5);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Generate_ValidResponseAfterCallerCancellationOrTimeout_IsDiscarded(bool timeout)
    {
        var fixture = NarrativeRuntimeTestFixture.CreateDefault(revision: 3);
        var executor = new PausingNarrativeCompletionExecutor(autoCancelOnToken: false);
        var orchestrator = fixture.CreateOrchestrator(
            executor,
            new AiNarrativeRuntimeOptions(completionTimeout: timeout ? TimeSpan.FromMilliseconds(150) : TimeSpan.FromSeconds(5)));
        using var cts = new CancellationTokenSource();
        Assert.True((await orchestrator.DeclareActionAsync(new DeclareNarrativeActionCommand(
            fixture.RoomId, fixture.HostPlayerId, 3, fixture.CharHostId, "I look at the desk."))).IsSuccess);

        var pending = orchestrator.GenerateAsync(
            new GenerateNarrativeCommand(fixture.RoomId, fixture.HostPlayerId, 3), cts.Token);
        var call = await executor.WaitForNextCallAsync(WaitTimeout);
        if (!timeout)
        {
            cts.Cancel();
        }

        await call.WaitForCancellationAsync(WaitTimeout);
        call.CompleteWithProposal("Late narration must not be retained.");
        var result = await pending.WaitAsync(WaitTimeout);
        Assert.False(result.IsSuccess);
        Assert.Equal(timeout ? AiNarrativeRuntimeErrorCode.ProviderTimeout : AiNarrativeRuntimeErrorCode.RequestCancelled, result.Error!.Code);
        var projection = await orchestrator.GetProjectionAsync(fixture.RoomId, fixture.HostPlayerId);
        Assert.True(projection.IsSuccess);
        Assert.Empty(projection.Value!.History.Entries);
        Assert.Equal(0, orchestrator.ActiveGlobalCompletionCount);
    }

    [Fact]
    public async Task Generate_DuplicateAndConcurrentRequestsOnSameRoom_AllowsExactlyOneExecutionAndEnforcesPerRoomPhysicalLimit()
    {
        var fixture = NarrativeRuntimeTestFixture.CreateDefault(revision: 3);
        var pauseExecutor = new PausingNarrativeCompletionExecutor(autoCancelOnToken: false);
        var orchestrator = fixture.CreateOrchestrator(pauseExecutor);

        Assert.True((await orchestrator.DeclareActionAsync(new DeclareNarrativeActionCommand(
            fixture.RoomId,
            fixture.HostPlayerId,
            3,
            fixture.CharHostId,
            "I inspect the desk blotter."))).IsSuccess);

        var firstGenerateTask = orchestrator.GenerateAsync(new GenerateNarrativeCommand(
            fixture.RoomId,
            fixture.HostPlayerId,
            3));
        var firstCall = await pauseExecutor.WaitForNextCallAsync(WaitTimeout);

        // Concurrent duplicate generate while first is still paused fails immediately without invoking executor.
        var duplicateWhileInFlight = await orchestrator.GenerateAsync(new GenerateNarrativeCommand(
            fixture.RoomId,
            fixture.HostPlayerId,
            3));
        Assert.False(duplicateWhileInFlight.IsSuccess);
        Assert.Equal(AiNarrativeRuntimeErrorCode.GenerationInProgress, duplicateWhileInFlight.Error!.Code);
        Assert.Equal(1, pauseExecutor.CallCount);
        Assert.Equal(1, pauseExecutor.MaxObservedActiveCount);

        // Even if revision advances and a new rev-4 declaration is collected while rev-3 physical call
        // has not exited yet, a second physical completion for the same room MUST be blocked.
        fixture.AdvanceGameRevision(4);
        var invalidation = await orchestrator.HandleGameRevisionChangedAsync(fixture.RoomId, 4);
        Assert.True(invalidation.CancelledInFlight);
        await firstCall.WaitForCancellationAsync(WaitTimeout);

        Assert.True((await orchestrator.DeclareActionAsync(new DeclareNarrativeActionCommand(
            fixture.RoomId,
            fixture.HostPlayerId,
            4,
            fixture.CharHostId,
            "I step toward the loading bay door."))).IsSuccess);

        var blockedByPhysicalSlot = await orchestrator.GenerateAsync(new GenerateNarrativeCommand(
            fixture.RoomId,
            fixture.HostPlayerId,
            4));
        Assert.False(blockedByPhysicalSlot.IsSuccess);
        Assert.Equal(AiNarrativeRuntimeErrorCode.GenerationInProgress, blockedByPhysicalSlot.Error!.Code);
        Assert.Equal(1, pauseExecutor.CallCount);

        // Rev-4 collecting batch remains intact until rev-3 exits.
        var midProjection = await orchestrator.GetProjectionAsync(fixture.RoomId, fixture.HostPlayerId);
        Assert.True(midProjection.IsSuccess);
        Assert.Equal(AiNarrativeBatchProjectionStates.Collecting, midProjection.Value!.Batch.State);
        Assert.Equal(1, midProjection.Value.Batch.DeclarationCount);
        Assert.False(midProjection.Value.Batch.CanGenerate);

        // Release rev-3 physical execution (even returning a valid rev-3 proposal must be rejected).
        firstCall.CompleteWithProposal("Stale revision 3 narration that must never commit.");
        var firstResult = await firstGenerateTask;
        Assert.False(firstResult.IsSuccess);
        Assert.Equal(AiNarrativeRuntimeErrorCode.StaleGameRevision, firstResult.Error!.Code);
        Assert.Equal(4L, firstResult.CurrentGameRevision);

        // Now rev-4 physical slot is free; generation succeeds and appends strictly once.
        var secondGenerateTask = orchestrator.GenerateAsync(new GenerateNarrativeCommand(
            fixture.RoomId,
            fixture.HostPlayerId,
            4));
        var secondCall = await pauseExecutor.WaitForNextCallAsync(WaitTimeout);
        secondCall.CompleteWithProposal("The loading bay door groans slightly on its hinges.");

        var secondResult = await secondGenerateTask;
        Assert.True(secondResult.IsSuccess);
        Assert.Equal(1L, secondResult.Value!.AppendedEntry.Sequence);
        Assert.Equal(4L, secondResult.Value.AppendedEntry.BaseRevision);
        Assert.Equal(2, pauseExecutor.CallCount);
        Assert.Equal(1, pauseExecutor.MaxObservedActiveCount);
        Assert.Equal(0, orchestrator.ActiveGlobalCompletionCount);

        // Duplicate generate after completion without new declarations fails with EmptyBatch.
        var duplicateAfterComplete = await orchestrator.GenerateAsync(new GenerateNarrativeCommand(
            fixture.RoomId,
            fixture.HostPlayerId,
            4));
        Assert.False(duplicateAfterComplete.IsSuccess);
        Assert.Equal(AiNarrativeRuntimeErrorCode.EmptyBatch, duplicateAfterComplete.Error!.Code);
        Assert.Equal(2, pauseExecutor.CallCount);
    }

    [Fact]
    public async Task Generate_SimultaneousConcurrentCallsOnSameRoom_AllowsExactlyOneWinnerAndAppendsHistoryOnce()
    {
        var fixture = NarrativeRuntimeTestFixture.CreateDefault(revision: 6);
        var pauseExecutor = new PausingNarrativeCompletionExecutor();
        var orchestrator = fixture.CreateOrchestrator(pauseExecutor);

        Assert.True((await orchestrator.DeclareActionAsync(new DeclareNarrativeActionCommand(
            fixture.RoomId,
            fixture.HostPlayerId,
            6,
            fixture.CharHostId,
            "I inspect the shipping manifest."))).IsSuccess);

        var command = new GenerateNarrativeCommand(fixture.RoomId, fixture.HostPlayerId, 6);
        var task1 = orchestrator.GenerateAsync(command);
        var task2 = orchestrator.GenerateAsync(command);
        var task3 = orchestrator.GenerateAsync(command);

        var winningCall = await pauseExecutor.WaitForNextCallAsync(WaitTimeout);
        winningCall.CompleteWithProposal("Ink smudges blur the final column of figures.");

        var results = await Task.WhenAll(task1, task2, task3);
        Assert.Equal(1, results.Count(result => result.IsSuccess));
        Assert.Equal(2, results.Count(result =>
            !result.IsSuccess
            && result.Error!.Code is AiNarrativeRuntimeErrorCode.GenerationInProgress or AiNarrativeRuntimeErrorCode.EmptyBatch));
        Assert.Equal(1, pauseExecutor.CallCount);
        Assert.Equal(1, pauseExecutor.MaxObservedActiveCount);

        var projection = await orchestrator.GetProjectionAsync(fixture.RoomId, fixture.HostPlayerId);
        Assert.True(projection.IsSuccess);
        Assert.Equal(1L, projection.Value!.History.Sequence);
        Assert.Single(projection.Value.History.Entries);
        Assert.Equal(0, orchestrator.ActiveGlobalCompletionCount);
    }

    [Fact]
    public async Task Generate_GlobalPhysicalLimitOfEight_RejectsNinthRoomWithoutSealingAndRecoversAfterCompletion()
    {
        var fixture = new NarrativeRuntimeTestFixture();
        var rooms = Enumerable.Range(0, 9).Select(_ => fixture.AddRoom(revision: 1)).ToArray();
        var pauseExecutor = new PausingNarrativeCompletionExecutor();
        var orchestrator = fixture.CreateOrchestrator(pauseExecutor);

        foreach (var room in rooms)
        {
            Assert.True((await orchestrator.DeclareActionAsync(new DeclareNarrativeActionCommand(
                room.RoomId,
                room.HostPlayerId,
                1,
                room.CharHostId,
                "I survey the dim warehouse office."))).IsSuccess);
        }

        var inFlightTasks = new Task<AiNarrativeRuntimeResult<AiNarrativeGenerateOutcome>>[8];
        var inFlightCalls = new PausedCompletionInvocation[8];
        for (var i = 0; i < 8; i++)
        {
            inFlightTasks[i] = orchestrator.GenerateAsync(new GenerateNarrativeCommand(
                rooms[i].RoomId,
                rooms[i].HostPlayerId,
                1));
            inFlightCalls[i] = await pauseExecutor.WaitForNextCallAsync(WaitTimeout);
        }

        Assert.Equal(8, pauseExecutor.ActiveCount);
        Assert.Equal(8, orchestrator.ActiveGlobalCompletionCount);

        // 9th room must be rejected cleanly without sealing its batch or calling the executor.
        var ninthBlocked = await orchestrator.GenerateAsync(new GenerateNarrativeCommand(
            rooms[8].RoomId,
            rooms[8].HostPlayerId,
            1));
        Assert.False(ninthBlocked.IsSuccess);
        Assert.Equal(AiNarrativeRuntimeErrorCode.GlobalCapacityReached, ninthBlocked.Error!.Code);
        Assert.Equal(AiNarrativeRuntimeErrorCodes.GlobalCapacityReached, ninthBlocked.Error.WireCode);
        Assert.Equal(8, pauseExecutor.CallCount);

        var ninthProjection = await orchestrator.GetProjectionAsync(rooms[8].RoomId, rooms[8].HostPlayerId);
        Assert.True(ninthProjection.IsSuccess);
        Assert.Equal(AiNarrativeBatchProjectionStates.Collecting, ninthProjection.Value!.Batch.State);
        Assert.Equal(1, ninthProjection.Value.Batch.DeclarationCount);

        // Complete one room to free a global slot.
        inFlightCalls[0].CompleteWithProposal("Dust drifts through the single shaft of moonlight.");
        Assert.True((await inFlightTasks[0]).IsSuccess);

        // 9th room can now proceed.
        var ninthTask = orchestrator.GenerateAsync(new GenerateNarrativeCommand(
            rooms[8].RoomId,
            rooms[8].HostPlayerId,
            1));
        var ninthCall = await pauseExecutor.WaitForNextCallAsync(WaitTimeout);
        ninthCall.CompleteWithProposal("A distant freight horn echoes beyond the dock.");
        Assert.True((await ninthTask).IsSuccess);

        // Drain remaining 7 rooms.
        for (var i = 1; i < 8; i++)
        {
            inFlightCalls[i].CompleteWithProposal($"Atmospheric beat for room {i}.");
            Assert.True((await inFlightTasks[i]).IsSuccess);
        }

        Assert.Equal(8, pauseExecutor.MaxObservedActiveCount);
        Assert.Equal(0, orchestrator.ActiveGlobalCompletionCount);
    }

    [Fact]
    public async Task Generate_ChangedRevisionWhilePaused_RejectsStaleCommitAndLeavesHistoryUnchanged()
    {
        var fixture = NarrativeRuntimeTestFixture.CreateDefault(revision: 2);
        var pauseExecutor = new PausingNarrativeCompletionExecutor();
        var orchestrator = fixture.CreateOrchestrator(pauseExecutor);

        Assert.True((await orchestrator.DeclareActionAsync(new DeclareNarrativeActionCommand(
            fixture.RoomId,
            fixture.HostPlayerId,
            2,
            fixture.CharHostId,
            "I test the brass doorknob."))).IsSuccess);

        var generateTask = orchestrator.GenerateAsync(new GenerateNarrativeCommand(
            fixture.RoomId,
            fixture.HostPlayerId,
            2));
        var pausedCall = await pauseExecutor.WaitForNextCallAsync(WaitTimeout);

        // Canonical game revision advances while completion is paused (even without explicit lifecycle hook).
        fixture.AdvanceGameRevision(3);
        var stateAtRevision3 = fixture.GetGameState();

        // Provider returns a valid proposal matching the old requestId/baseRevision=2.
        pausedCall.CompleteWithProposal("The brass knob turns slightly in your hand.");

        var result = await generateTask;
        Assert.False(result.IsSuccess);
        Assert.Equal(AiNarrativeRuntimeErrorCode.StaleGameRevision, result.Error!.Code);
        Assert.Equal(AiNarrativeRuntimeErrorCodes.StaleGameRevision, result.Error.WireCode);
        Assert.Equal(3L, result.CurrentGameRevision);
        Assert.Equal(1, pauseExecutor.CallCount);
        Assert.Equal(0, orchestrator.ActiveGlobalCompletionCount);

        var projection = await orchestrator.GetProjectionAsync(fixture.RoomId, fixture.HostPlayerId);
        Assert.True(projection.IsSuccess);
        Assert.Equal(3L, projection.Value!.GameRevision);
        Assert.Equal(0L, projection.Value.History.Sequence);
        Assert.Empty(projection.Value.History.Entries);
        Assert.Equal(AiNarrativeBatchProjectionStates.Idle, projection.Value.Batch.State);
        Assert.Same(stateAtRevision3, fixture.GetGameState());
    }

    [Fact]
    public async Task Generate_RoomClosedWhilePaused_CancelsProviderImmediatelyRejectsCommitAndCleansUpState()
    {
        var fixture = NarrativeRuntimeTestFixture.CreateDefault(revision: 2);
        var pauseExecutor = new PausingNarrativeCompletionExecutor(autoCancelOnToken: false);
        var orchestrator = fixture.CreateOrchestrator(pauseExecutor);

        // First commit one entry so we also verify room close clears history.
        Assert.True((await orchestrator.DeclareActionAsync(new DeclareNarrativeActionCommand(
            fixture.RoomId,
            fixture.HostPlayerId,
            2,
            fixture.CharHostId,
            "I glance at the wall clock."))).IsSuccess);
        var firstTask = orchestrator.GenerateAsync(new GenerateNarrativeCommand(fixture.RoomId, fixture.HostPlayerId, 2));
        var firstCall = await pauseExecutor.WaitForNextCallAsync(WaitTimeout);
        firstCall.CompleteWithProposal("The pendulum hangs motionless at midnight.");
        Assert.True((await firstTask).IsSuccess);

        // Start a second generation and pause it.
        Assert.True((await orchestrator.DeclareActionAsync(new DeclareNarrativeActionCommand(
            fixture.RoomId,
            fixture.HostPlayerId,
            2,
            fixture.CharHostId,
            "I check beneath the rug."))).IsSuccess);
        var secondTask = orchestrator.GenerateAsync(new GenerateNarrativeCommand(fixture.RoomId, fixture.HostPlayerId, 2));
        var secondCall = await pauseExecutor.WaitForNextCallAsync(WaitTimeout);

        // Close room while provider is paused; HandleRoomClosedAsync must NOT block on provider and MUST cancel token.
        fixture.CloseRoom();
        var closeResult = await orchestrator.HandleRoomClosedAsync(fixture.RoomId);
        Assert.True(closeResult.CancelledInFlight);
        Assert.True(closeResult.ClearedHistory);
        await secondCall.WaitForCancellationAsync(WaitTimeout);
        Assert.True(secondCall.CancellationToken.IsCancellationRequested);

        // Even if provider ignores cancellation and returns a valid proposal, commit is rejected and room state cleans up.
        secondCall.CompleteWithProposal("Should never be appended after close.");
        var secondResult = await secondTask;
        Assert.False(secondResult.IsSuccess);
        Assert.Equal(AiNarrativeRuntimeErrorCode.RoomClosed, secondResult.Error!.Code);
        Assert.Equal(0, orchestrator.ActiveGlobalCompletionCount);
        Assert.Equal(0, orchestrator.TrackedRoomStateCount);

        var postCloseProjection = await orchestrator.GetProjectionAsync(fixture.RoomId, fixture.HostPlayerId);
        Assert.False(postCloseProjection.IsSuccess);
        Assert.Equal(AiNarrativeRuntimeErrorCode.RoomClosed, postCloseProjection.Error!.Code);
    }

    [Fact]
    public async Task Generate_MembershipChangedWhilePaused_CancelsProviderImmediatelyRejectsCommitAndPreservesPriorHistory()
    {
        var fixture = NarrativeRuntimeTestFixture.CreateDefault(revision: 2);
        var pauseExecutor = new PausingNarrativeCompletionExecutor(autoCancelOnToken: false);
        var orchestrator = fixture.CreateOrchestrator(pauseExecutor);

        // Commit initial entry.
        Assert.True((await orchestrator.DeclareActionAsync(new DeclareNarrativeActionCommand(
            fixture.RoomId,
            fixture.HostPlayerId,
            2,
            fixture.CharHostId,
            "I raise my lantern."))).IsSuccess);
        var firstTask = orchestrator.GenerateAsync(new GenerateNarrativeCommand(fixture.RoomId, fixture.HostPlayerId, 2));
        var firstCall = await pauseExecutor.WaitForNextCallAsync(WaitTimeout);
        firstCall.CompleteWithProposal("Warm amber light pushes back the gloom.");
        Assert.True((await firstTask).IsSuccess);

        // Collect two declarations and start generating.
        Assert.True((await orchestrator.DeclareActionAsync(new DeclareNarrativeActionCommand(
            fixture.RoomId,
            fixture.PlayerBId,
            2,
            fixture.CharBId,
            "I watch the corridor."))).IsSuccess);
        Assert.True((await orchestrator.DeclareActionAsync(new DeclareNarrativeActionCommand(
            fixture.RoomId,
            fixture.HostPlayerId,
            2,
            fixture.CharHostId,
            "I inspect the ledger."))).IsSuccess);

        var secondTask = orchestrator.GenerateAsync(new GenerateNarrativeCommand(fixture.RoomId, fixture.HostPlayerId, 2));
        var secondCall = await pauseExecutor.WaitForNextCallAsync(WaitTimeout);

        // Player B leaves the room; membership change immediately cancels in-flight provider token.
        fixture.RemoveMember(fixture.PlayerBId);
        var lifecycle = await orchestrator.HandleMembershipChangedAsync(fixture.RoomId);
        Assert.True(lifecycle.CancelledInFlight);
        Assert.False(lifecycle.ClearedHistory);
        await secondCall.WaitForCancellationAsync(WaitTimeout);
        Assert.True(secondCall.CancellationToken.IsCancellationRequested);

        secondCall.CompleteWithProposal("Must not append after membership change.");
        var secondResult = await secondTask;
        Assert.False(secondResult.IsSuccess);
        Assert.Equal(AiNarrativeRuntimeErrorCode.MembershipChanged, secondResult.Error!.Code);
        Assert.Equal(0, orchestrator.ActiveGlobalCompletionCount);

        // Prior history entry is preserved; departed player is rejected as NotMember.
        var hostProjection = await orchestrator.GetProjectionAsync(fixture.RoomId, fixture.HostPlayerId);
        Assert.True(hostProjection.IsSuccess);
        Assert.Equal(1L, hostProjection.Value!.History.Sequence);
        Assert.Single(hostProjection.Value.History.Entries);
        Assert.Equal(AiNarrativeBatchProjectionStates.Idle, hostProjection.Value.Batch.State);

        var departedProjection = await orchestrator.GetProjectionAsync(fixture.RoomId, fixture.PlayerBId);
        Assert.False(departedProjection.IsSuccess);
        Assert.Equal(AiNarrativeRuntimeErrorCode.NotMember, departedProjection.Error!.Code);
    }

    [Fact]
    public async Task Generate_CharacterOwnershipChangedWhilePaused_RejectsCommitWithoutAppendingHistory()
    {
        var fixture = NarrativeRuntimeTestFixture.CreateDefault(revision: 2);
        var pauseExecutor = new PausingNarrativeCompletionExecutor();
        var orchestrator = fixture.CreateOrchestrator(pauseExecutor);

        Assert.True((await orchestrator.DeclareActionAsync(new DeclareNarrativeActionCommand(
            fixture.RoomId,
            fixture.PlayerBId,
            2,
            fixture.CharBId,
            "I examine the window latch."))).IsSuccess);

        var generateTask = orchestrator.GenerateAsync(new GenerateNarrativeCommand(
            fixture.RoomId,
            fixture.HostPlayerId,
            2));
        var pausedCall = await pauseExecutor.WaitForNextCallAsync(WaitTimeout);

        // Reassign CharB ownership to Host while paused at the same revision and membership.
        fixture.ReassignCharacterOwner(fixture.CharBId, fixture.HostPlayerId);
        pausedCall.CompleteWithProposal("Must not commit after character ownership changed.");

        var result = await generateTask;
        Assert.False(result.IsSuccess);
        Assert.Equal(AiNarrativeRuntimeErrorCode.CharacterNotOwned, result.Error!.Code);

        var projection = await orchestrator.GetProjectionAsync(fixture.RoomId, fixture.HostPlayerId);
        Assert.True(projection.IsSuccess);
        Assert.Equal(0L, projection.Value!.History.Sequence);
        Assert.Empty(projection.Value.History.Entries);
    }

    [Fact]
    public async Task RoomIsolation_PausedOrClosedRoomDoesNotBlockOrLeakIntoAnotherRoom()
    {
        var fixture = new NarrativeRuntimeTestFixture();
        var roomA = fixture.AddRoom(revision: 2);
        var roomB = fixture.AddRoom(revision: 7);
        var pauseExecutor = new PausingNarrativeCompletionExecutor(autoCancelOnToken: false);
        var orchestrator = fixture.CreateOrchestrator(pauseExecutor);

        Assert.True((await orchestrator.DeclareActionAsync(new DeclareNarrativeActionCommand(
            roomA.RoomId,
            roomA.HostPlayerId,
            2,
            roomA.CharHostId,
            "Room A action"))).IsSuccess);
        var roomAGenerateTask = orchestrator.GenerateAsync(new GenerateNarrativeCommand(
            roomA.RoomId,
            roomA.HostPlayerId,
            2));
        var roomACall = await pauseExecutor.WaitForNextCallAsync(WaitTimeout);

        // Room B declares, generates, and commits completely independently while Room A is paused.
        Assert.True((await orchestrator.DeclareActionAsync(new DeclareNarrativeActionCommand(
            roomB.RoomId,
            roomB.HostPlayerId,
            7,
            roomB.CharHostId,
            "Room B action"))).IsSuccess);
        var roomBGenerateTask = orchestrator.GenerateAsync(new GenerateNarrativeCommand(
            roomB.RoomId,
            roomB.HostPlayerId,
            7));
        var roomBCall = await pauseExecutor.WaitForNextCallAsync(WaitTimeout);
        roomBCall.CompleteWithProposal("Room B isolated narration.");

        var roomBResult = await roomBGenerateTask;
        Assert.True(roomBResult.IsSuccess);
        Assert.Equal(roomB.RoomId, roomBResult.Value!.Projection.RoomId);
        Assert.Equal(1L, roomBResult.Value.AppendedEntry.Sequence);
        Assert.Equal("Room B isolated narration.", roomBResult.Value.AppendedEntry.Narrative);

        // Closing Room A does not affect Room B history or future work.
        fixture.CloseRoom(roomA.RoomId);
        await orchestrator.HandleRoomClosedAsync(roomA.RoomId);
        await roomACall.WaitForCancellationAsync(WaitTimeout);
        roomACall.CompleteWithProposal("Room A cancelled narration.");
        Assert.False((await roomAGenerateTask).IsSuccess);

        var roomBProjection = await orchestrator.GetProjectionAsync(roomB.RoomId, roomB.HostPlayerId);
        Assert.True(roomBProjection.IsSuccess);
        Assert.Equal(1L, roomBProjection.Value!.History.Sequence);
        var onlyRoomBEntry = Assert.Single(roomBProjection.Value.History.Entries);
        Assert.Equal("Room B isolated narration.", onlyRoomBEntry.Narrative);
        Assert.Equal(0, orchestrator.ActiveGlobalCompletionCount);
    }

    [Fact]
    public async Task Generate_ExceedingBoundedHistoryWindow_RetainsLatest32EntriesMonotonicallyWithoutMutatingGameState()
    {
        var fixture = NarrativeRuntimeTestFixture.CreateDefault(revision: 1);
        var originalState = fixture.GetGameState();
        var counter = 0;

        var executor = new ScriptedNarrativeCompletionExecutor((_, context, _) =>
        {
            var beat = Interlocked.Increment(ref counter);
            var payload = CreateProposalJson(context.RequestId, context.BaseRevision, $"Narration beat {beat}.");
            return Task.FromResult(AiCompletionResult.Succeeded(payload, latencyMs: 1));
        });
        var orchestrator = fixture.CreateOrchestrator(executor);

        const int totalGenerations = AiNarrativeHistoryProtocol.MaxRetainedEntries + 2;
        for (var i = 1; i <= totalGenerations; i++)
        {
            Assert.True((await orchestrator.DeclareActionAsync(new DeclareNarrativeActionCommand(
                fixture.RoomId,
                fixture.HostPlayerId,
                1,
                fixture.CharHostId,
                $"Action round {i}"))).IsSuccess);

            var genResult = await orchestrator.GenerateAsync(new GenerateNarrativeCommand(
                fixture.RoomId,
                fixture.HostPlayerId,
                1));
            Assert.True(genResult.IsSuccess);
            Assert.Equal(i, genResult.Value!.AppendedEntry.Sequence);
        }

        var projection = await orchestrator.GetProjectionAsync(fixture.RoomId, fixture.HostPlayerId);
        Assert.True(projection.IsSuccess);
        Assert.Equal(totalGenerations, projection.Value!.History.Sequence);
        Assert.Equal(AiNarrativeHistoryProtocol.MaxRetainedEntries, projection.Value.History.Entries.Count);
        Assert.Equal(3L, projection.Value.History.Entries[0].Sequence);
        Assert.Equal("Narration beat 3.", projection.Value.History.Entries[0].Narrative);
        Assert.Equal(totalGenerations, projection.Value.History.Entries[^1].Sequence);
        Assert.Equal($"Narration beat {totalGenerations}.", projection.Value.History.Entries[^1].Narrative);
        Assert.Same(originalState, fixture.GetGameState());
        Assert.Equal(0, orchestrator.ActiveGlobalCompletionCount);
    }
}
