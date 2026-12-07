using System.Collections.Concurrent;
using System.Text.Json;
using Trpg.Multiplayer.Api.Ai.Context;
using Trpg.Multiplayer.Api.Ai.Gateway;
using Trpg.Multiplayer.Api.Ai.Narrative;
using Trpg.Multiplayer.Api.Ai.Proposals;
using Trpg.Multiplayer.Api.Ai.Runtime;
using Trpg.Multiplayer.Api.Gameplay;
using Trpg.Multiplayer.Api.Rooms;
using Trpg.Multiplayer.Api.Scenario;
using Xunit;

namespace Trpg.Multiplayer.Api.Tests.Ai.Runtime;

public sealed class AiNarrativeRuntimeOrchestratorTests
{
    private static readonly DateTimeOffset FixedTimestamp = new(2026, 12, 2, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task DeclareAndGenerate_OrderedBatching_BuildsOrderedPublicContextAppendsHistoryOnceAndLeavesGameStateUnchanged()
    {
        var fixture = NarrativeRuntimeTestFixture.CreateDefault(revision: 3);
        var originalState = fixture.GetGameState();

        var executor = new ScriptedNarrativeCompletionExecutor((roomId, context, _) =>
        {
            var payload = CreateProposalJson(
                context.RequestId,
                context.BaseRevision,
                "Cold rain taps against the office window as both investigators scan the room.");
            return Task.FromResult(AiCompletionResult.Succeeded(payload, latencyMs: 12));
        });

        var orchestrator = fixture.CreateOrchestrator(executor);

        // Player B submits first, Host submits second (reverse of roster order).
        var firstDeclare = await orchestrator.DeclareActionAsync(new DeclareNarrativeActionCommand(
            fixture.RoomId,
            fixture.PlayerBId,
            ExpectedGameRevision: 3,
            fixture.CharBId,
            "I listen closely at the hallway door."));
        Assert.True(firstDeclare.IsSuccess);
        Assert.Equal(AiNarrativeBatchProjectionStates.Collecting, firstDeclare.Value!.Batch.State);
        Assert.Equal(3L, firstDeclare.Value.Batch.BaseRevision);
        Assert.Equal(1, firstDeclare.Value.Batch.DeclarationCount);
        Assert.True(firstDeclare.Value.Batch.HasSubmitted);
        Assert.False(firstDeclare.Value.Batch.CanSubmit);
        Assert.False(firstDeclare.Value.Batch.CanGenerate);

        var secondDeclare = await orchestrator.DeclareActionAsync(new DeclareNarrativeActionCommand(
            fixture.RoomId,
            fixture.HostPlayerId,
            ExpectedGameRevision: 3,
            fixture.CharHostId,
            "I check the shadows near the filing cabinets."));
        Assert.True(secondDeclare.IsSuccess);
        Assert.Equal(AiNarrativeBatchProjectionStates.Collecting, secondDeclare.Value!.Batch.State);
        Assert.Equal(2, secondDeclare.Value.Batch.DeclarationCount);
        Assert.True(secondDeclare.Value.Batch.HasSubmitted);
        Assert.False(secondDeclare.Value.Batch.CanSubmit);
        Assert.True(secondDeclare.Value.Batch.CanGenerate);

        var generateResult = await orchestrator.GenerateAsync(new GenerateNarrativeCommand(
            fixture.RoomId,
            fixture.HostPlayerId,
            ExpectedGameRevision: 3));

        Assert.True(generateResult.IsSuccess);
        Assert.Null(generateResult.Error);
        Assert.Equal(3L, generateResult.CurrentGameRevision);
        Assert.Equal(1, executor.CallCount);
        Assert.Equal(0, orchestrator.ActiveGlobalCompletionCount);

        var captured = Assert.Single(executor.CapturedCalls);
        Assert.Equal(fixture.RoomId, captured.RoomId);
        Assert.Equal(3L, captured.Context.BaseRevision);
        Assert.Equal(2, captured.Context.DeclarationCount);

        using (var doc = JsonDocument.Parse(captured.Context.CompletionRequest.Messages[1].Content))
        {
            var declarations = doc.RootElement.GetProperty("publicDeclarations");
            Assert.Equal(2, declarations.GetArrayLength());
            Assert.Equal("Investigator 1", declarations[0].GetProperty("actor").GetString());
            Assert.Equal("I listen closely at the hallway door.", declarations[0].GetProperty("text").GetString());
            Assert.Equal("Investigator 2", declarations[1].GetProperty("actor").GetString());
            Assert.Equal("I check the shadows near the filing cabinets.", declarations[1].GetProperty("text").GetString());
        }

        var outcome = generateResult.Value!;
        Assert.Equal(1L, outcome.AppendedEntry.Sequence);
        Assert.Equal(captured.Context.RequestId, outcome.AppendedEntry.RequestId);
        Assert.Equal(3L, outcome.AppendedEntry.BaseRevision);
        Assert.Equal(
            "Cold rain taps against the office window as both investigators scan the room.",
            outcome.AppendedEntry.Narrative);

        Assert.Equal(1L, outcome.Projection.History.Sequence);
        var historyEntry = Assert.Single(outcome.Projection.History.Entries);
        Assert.Equal(outcome.AppendedEntry, historyEntry);
        Assert.Equal(AiNarrativeBatchProjectionStates.Idle, outcome.Projection.Batch.State);
        Assert.Null(outcome.Projection.Batch.BaseRevision);
        Assert.Equal(0, outcome.Projection.Batch.DeclarationCount);
        Assert.False(outcome.Projection.Batch.HasSubmitted);
        Assert.True(outcome.Projection.Batch.CanSubmit);
        Assert.False(outcome.Projection.Batch.CanGenerate);

        // Verify canonical game state is completely unchanged.
        var afterState = fixture.GetGameState();
        Assert.Same(originalState, afterState);
        Assert.Equal(3L, afterState.Revision);

        // Re-fetching projection confirms history was appended strictly once.
        var hostProjection = await orchestrator.GetProjectionAsync(fixture.RoomId, fixture.HostPlayerId);
        Assert.True(hostProjection.IsSuccess);
        Assert.Equal(1L, hostProjection.Value!.History.Sequence);
        Assert.Single(hostProjection.Value.History.Entries);
    }

    [Fact]
    public async Task ViewerProjection_ReflectsIdleCollectingGeneratingCapabilitiesAndNeverLeaksActionTextsOrOtherIdentities()
    {
        var fixture = NarrativeRuntimeTestFixture.CreateDefault(revision: 5);
        var pauseGate = new PausingNarrativeCompletionExecutor();
        var orchestrator = fixture.CreateOrchestrator(pauseGate);

        // 1. Idle state
        var idleHost = await orchestrator.GetProjectionAsync(fixture.RoomId, fixture.HostPlayerId);
        var idlePlayerC = await orchestrator.GetProjectionAsync(fixture.RoomId, fixture.PlayerCId);
        Assert.True(idleHost.IsSuccess);
        Assert.True(idlePlayerC.IsSuccess);
        Assert.Equal(AiNarrativeBatchProjectionStates.Idle, idleHost.Value!.Batch.State);
        Assert.Null(idleHost.Value.Batch.BaseRevision);
        Assert.Equal(0, idleHost.Value.Batch.DeclarationCount);
        Assert.False(idleHost.Value.Batch.HasSubmitted);
        Assert.True(idleHost.Value.Batch.CanSubmit);
        Assert.False(idleHost.Value.Batch.CanGenerate);
        Assert.True(idlePlayerC.Value!.Batch.CanSubmit);
        Assert.False(idlePlayerC.Value.Batch.CanGenerate);

        // 2. Collecting state
        const string hostSecretAction = "ACTION_SENTINEL_HOST_WHISPER_9182";
        const string playerBSecretAction = "ACTION_SENTINEL_PLAYERB_CORRIDOR_7364";

        var declareHost = await orchestrator.DeclareActionAsync(new DeclareNarrativeActionCommand(
            fixture.RoomId,
            fixture.HostPlayerId,
            5,
            fixture.CharHostId,
            hostSecretAction));
        Assert.True(declareHost.IsSuccess);

        var declareB = await orchestrator.DeclareActionAsync(new DeclareNarrativeActionCommand(
            fixture.RoomId,
            fixture.PlayerBId,
            5,
            fixture.CharBId,
            playerBSecretAction));
        Assert.True(declareB.IsSuccess);

        var collectingHost = await orchestrator.GetProjectionAsync(fixture.RoomId, fixture.HostPlayerId);
        var collectingB = await orchestrator.GetProjectionAsync(fixture.RoomId, fixture.PlayerBId);
        var collectingC = await orchestrator.GetProjectionAsync(fixture.RoomId, fixture.PlayerCId);

        Assert.True(collectingHost.IsSuccess);
        Assert.Equal(AiNarrativeBatchProjectionStates.Collecting, collectingHost.Value!.Batch.State);
        Assert.Equal(5L, collectingHost.Value.Batch.BaseRevision);
        Assert.Equal(2, collectingHost.Value.Batch.DeclarationCount);
        Assert.True(collectingHost.Value.Batch.HasSubmitted);
        Assert.False(collectingHost.Value.Batch.CanSubmit);
        Assert.True(collectingHost.Value.Batch.CanGenerate);

        Assert.True(collectingB.IsSuccess);
        Assert.True(collectingB.Value!.Batch.HasSubmitted);
        Assert.False(collectingB.Value.Batch.CanSubmit);
        Assert.False(collectingB.Value.Batch.CanGenerate);

        Assert.True(collectingC.IsSuccess);
        Assert.False(collectingC.Value!.Batch.HasSubmitted);
        Assert.True(collectingC.Value.Batch.CanSubmit);
        Assert.False(collectingC.Value.Batch.CanGenerate);

        AssertProjectionPrivacyAndWireShape(collectingHost.Value, fixture, hostSecretAction, playerBSecretAction);
        AssertProjectionPrivacyAndWireShape(collectingC.Value, fixture, hostSecretAction, playerBSecretAction);

        // 3. Generating state (queried while provider is paused OUTSIDE RoomMutationDeliveryGate)
        var generateTask = orchestrator.GenerateAsync(new GenerateNarrativeCommand(fixture.RoomId, fixture.HostPlayerId, 5));
        var activeCall = await pauseGate.WaitForNextCallAsync(TimeSpan.FromSeconds(5));

        var generatingHost = await orchestrator.GetProjectionAsync(fixture.RoomId, fixture.HostPlayerId);
        var generatingC = await orchestrator.GetProjectionAsync(fixture.RoomId, fixture.PlayerCId);

        Assert.True(generatingHost.IsSuccess);
        Assert.Equal(AiNarrativeBatchProjectionStates.Generating, generatingHost.Value!.Batch.State);
        Assert.Equal(5L, generatingHost.Value.Batch.BaseRevision);
        Assert.Equal(2, generatingHost.Value.Batch.DeclarationCount);
        Assert.True(generatingHost.Value.Batch.HasSubmitted);
        Assert.False(generatingHost.Value.Batch.CanSubmit);
        Assert.False(generatingHost.Value.Batch.CanGenerate);

        Assert.True(generatingC.IsSuccess);
        Assert.Equal(AiNarrativeBatchProjectionStates.Generating, generatingC.Value!.Batch.State);
        Assert.False(generatingC.Value.Batch.HasSubmitted);
        Assert.False(generatingC.Value.Batch.CanSubmit);
        Assert.False(generatingC.Value.Batch.CanGenerate);

        AssertProjectionPrivacyAndWireShape(generatingHost.Value, fixture, hostSecretAction, playerBSecretAction);
        AssertProjectionPrivacyAndWireShape(generatingC.Value, fixture, hostSecretAction, playerBSecretAction);

        activeCall.CompleteWithProposal("The floorboards creak in the quiet hallway.");
        var generateResult = await generateTask;
        Assert.True(generateResult.IsSuccess);
    }

    [Theory]
    [InlineData("not json at all")]
    [InlineData("```json\n{\"requestId\":\"00000000-0000-0000-0000-000000000000\",\"baseRevision\":3,\"narrative\":\"fenced\"}\n```")]
    [InlineData("{\"requestId\":\"aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa\",\"baseRevision\":3,\"narrative\":\"wrong request id\"}")]
    [InlineData("{\"requestId\":\"__REQUEST_ID__\",\"baseRevision\":999,\"narrative\":\"wrong revision\"}")]
    [InlineData("{\"requestId\":\"__REQUEST_ID__\",\"baseRevision\":3,\"narrative\":\"valid\",\"stateChanges\":{\"hp\":-2}}")]
    [InlineData("{\"requestId\":\"__REQUEST_ID__\",\"baseRevision\":3,\"narrative\":\"   \"}")]
    public async Task Generate_RejectedProposal_DiscardsOutputWithoutRetryOrRawDiagnosticsAndLeavesHistoryUnchanged(
        string payloadTemplate)
    {
        var fixture = NarrativeRuntimeTestFixture.CreateDefault(revision: 3);
        var originalState = fixture.GetGameState();
        const string diagnosticSentinel = "RAW_MODEL_SENTINEL_DO_NOT_LEAK_4411";

        var executor = new ScriptedNarrativeCompletionExecutor((_, context, _) =>
        {
            var rawPayload = payloadTemplate
                .Replace("__REQUEST_ID__", context.RequestId.ToString("D"), StringComparison.Ordinal)
                + (payloadTemplate == "not json at all" ? " " + diagnosticSentinel : string.Empty);
            return Task.FromResult(AiCompletionResult.Succeeded(rawPayload, latencyMs: 7));
        });

        var orchestrator = fixture.CreateOrchestrator(executor);
        Assert.True((await orchestrator.DeclareActionAsync(new DeclareNarrativeActionCommand(
            fixture.RoomId,
            fixture.HostPlayerId,
            3,
            fixture.CharHostId,
            "I inspect the locked cabinet."))).IsSuccess);

        var result = await orchestrator.GenerateAsync(new GenerateNarrativeCommand(
            fixture.RoomId,
            fixture.HostPlayerId,
            3));

        Assert.False(result.IsSuccess);
        Assert.Null(result.Value);
        Assert.NotNull(result.Error);
        Assert.Equal(AiNarrativeRuntimeErrorCode.InvalidProposal, result.Error!.Code);
        Assert.Equal(AiNarrativeRuntimeErrorCodes.InvalidProposal, result.Error.WireCode);
        Assert.Equal(1, executor.CallCount);
        Assert.Equal(0, orchestrator.ActiveGlobalCompletionCount);
        Assert.DoesNotContain(diagnosticSentinel, result.Error.SafeMessage, StringComparison.Ordinal);
        Assert.DoesNotContain(diagnosticSentinel, result.ToString(), StringComparison.Ordinal);

        var projection = await orchestrator.GetProjectionAsync(fixture.RoomId, fixture.HostPlayerId);
        Assert.True(projection.IsSuccess);
        Assert.Equal(0L, projection.Value!.History.Sequence);
        Assert.Empty(projection.Value.History.Entries);
        Assert.Equal(AiNarrativeBatchProjectionStates.Idle, projection.Value.Batch.State);
        Assert.Same(originalState, fixture.GetGameState());
    }

    [Fact]
    public async Task Generate_ProviderFailureExceptionAndTimeout_ReturnsSafeFixedErrorWithoutRetryOrRawDiagnostics()
    {
        var fixture = NarrativeRuntimeTestFixture.CreateDefault(revision: 2);
        const string secretDiagnostic = "INTERNAL_PROVIDER_TRACE_KEY_sk-99999";

        // 1. Provider throws unexpected exception containing sensitive message.
        var throwingExecutor = new ScriptedNarrativeCompletionExecutor((_, _, _) =>
            throw new InvalidOperationException(secretDiagnostic));
        var orchestrator1 = fixture.CreateOrchestrator(throwingExecutor);

        Assert.True((await orchestrator1.DeclareActionAsync(new DeclareNarrativeActionCommand(
            fixture.RoomId,
            fixture.HostPlayerId,
            2,
            fixture.CharHostId,
            "I open the ledger."))).IsSuccess);

        var threwResult = await orchestrator1.GenerateAsync(new GenerateNarrativeCommand(
            fixture.RoomId,
            fixture.HostPlayerId,
            2));

        Assert.False(threwResult.IsSuccess);
        Assert.Equal(AiNarrativeRuntimeErrorCode.ProviderUnavailable, threwResult.Error!.Code);
        Assert.Equal(AiNarrativeRuntimeErrorCodes.ProviderUnavailable, threwResult.Error.WireCode);
        Assert.Equal(1, throwingExecutor.CallCount);
        Assert.DoesNotContain(secretDiagnostic, threwResult.Error.SafeMessage, StringComparison.Ordinal);
        Assert.DoesNotContain(secretDiagnostic, threwResult.ToString(), StringComparison.Ordinal);
        Assert.Equal(0, orchestrator1.ActiveGlobalCompletionCount);

        // 2. Provider returns failed completion code.
        var failingExecutor = new ScriptedNarrativeCompletionExecutor((_, _, _) =>
            Task.FromResult(AiCompletionResult.Failed(AiCompletionFailureCodes.ProviderHttpError, latencyMs: 10)));
        var orchestrator2 = fixture.CreateOrchestrator(failingExecutor);

        Assert.True((await orchestrator2.DeclareActionAsync(new DeclareNarrativeActionCommand(
            fixture.RoomId,
            fixture.HostPlayerId,
            2,
            fixture.CharHostId,
            "I examine the doorway."))).IsSuccess);

        var failedResult = await orchestrator2.GenerateAsync(new GenerateNarrativeCommand(
            fixture.RoomId,
            fixture.HostPlayerId,
            2));

        Assert.False(failedResult.IsSuccess);
        Assert.Equal(AiNarrativeRuntimeErrorCode.ProviderUnavailable, failedResult.Error!.Code);
        Assert.Equal(1, failingExecutor.CallCount);

        // 3. Provider times out under bounded runtime timeout without retry.
        var timeoutExecutor = new ScriptedNarrativeCompletionExecutor(async (_, _, ct) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return AiCompletionResult.Failed(AiCompletionFailureCodes.Timeout);
        });
        var orchestrator3 = fixture.CreateOrchestrator(
            timeoutExecutor,
            new AiNarrativeRuntimeOptions(completionTimeout: TimeSpan.FromMilliseconds(40)));

        Assert.True((await orchestrator3.DeclareActionAsync(new DeclareNarrativeActionCommand(
            fixture.RoomId,
            fixture.HostPlayerId,
            2,
            fixture.CharHostId,
            "I peer down the stairwell."))).IsSuccess);

        var timeoutResult = await orchestrator3.GenerateAsync(new GenerateNarrativeCommand(
            fixture.RoomId,
            fixture.HostPlayerId,
            2));

        Assert.False(timeoutResult.IsSuccess);
        Assert.Equal(AiNarrativeRuntimeErrorCode.ProviderTimeout, timeoutResult.Error!.Code);
        Assert.Equal(AiNarrativeRuntimeErrorCodes.ProviderTimeout, timeoutResult.Error.WireCode);
        Assert.Equal(1, timeoutExecutor.CallCount);
        Assert.Equal(0, orchestrator3.ActiveGlobalCompletionCount);
    }

    [Fact]
    public async Task DeclareAndGenerate_RejectsCombatActiveInvalidCharacterDuplicateStaleAndUnauthorizedRequests()
    {
        var fixture = NarrativeRuntimeTestFixture.CreateDefault(revision: 4);
        var executor = new ScriptedNarrativeCompletionExecutor((_, context, _) =>
            Task.FromResult(AiCompletionResult.Succeeded(
                CreateProposalJson(context.RequestId, context.BaseRevision, "A draft rustles the papers."))));
        var orchestrator = fixture.CreateOrchestrator(executor);

        // Non-member rejected on projection, declare, generate.
        var outsiderId = Guid.NewGuid();
        Assert.Equal(
            AiNarrativeRuntimeErrorCode.NotMember,
            (await orchestrator.GetProjectionAsync(fixture.RoomId, outsiderId)).Error!.Code);
        Assert.Equal(
            AiNarrativeRuntimeErrorCode.NotMember,
            (await orchestrator.DeclareActionAsync(new DeclareNarrativeActionCommand(
                fixture.RoomId,
                outsiderId,
                4,
                fixture.CharHostId,
                "Outsider attempt"))).Error!.Code);
        Assert.Equal(
            AiNarrativeRuntimeErrorCode.NotMember,
            (await orchestrator.GenerateAsync(new GenerateNarrativeCommand(fixture.RoomId, outsiderId, 4))).Error!.Code);

        // Invalid character: empty, unknown, unowned, incapacitated.
        Assert.Equal(
            AiNarrativeRuntimeErrorCode.InvalidCharacter,
            (await orchestrator.DeclareActionAsync(new DeclareNarrativeActionCommand(
                fixture.RoomId,
                fixture.HostPlayerId,
                4,
                Guid.Empty,
                "Empty character"))).Error!.Code);
        Assert.Equal(
            AiNarrativeRuntimeErrorCode.InvalidCharacter,
            (await orchestrator.DeclareActionAsync(new DeclareNarrativeActionCommand(
                fixture.RoomId,
                fixture.HostPlayerId,
                4,
                Guid.NewGuid(),
                "Unknown character"))).Error!.Code);
        Assert.Equal(
            AiNarrativeRuntimeErrorCode.CharacterNotOwned,
            (await orchestrator.DeclareActionAsync(new DeclareNarrativeActionCommand(
                fixture.RoomId,
                fixture.PlayerBId,
                4,
                fixture.CharHostId,
                "Wrong owner"))).Error!.Code);

        // Blank & oversized action text rejected.
        Assert.Equal(
            AiNarrativeRuntimeErrorCode.InvalidActionText,
            (await orchestrator.DeclareActionAsync(new DeclareNarrativeActionCommand(
                fixture.RoomId,
                fixture.HostPlayerId,
                4,
                fixture.CharHostId,
                "   "))).Error!.Code);
        Assert.Equal(
            AiNarrativeRuntimeErrorCode.ActionTextTooLarge,
            (await orchestrator.DeclareActionAsync(new DeclareNarrativeActionCommand(
                fixture.RoomId,
                fixture.HostPlayerId,
                4,
                fixture.CharHostId,
                new string('a', 1025)))).Error!.Code);

        // Stale revision rejected with authoritative CurrentGameRevision.
        var staleDeclare = await orchestrator.DeclareActionAsync(new DeclareNarrativeActionCommand(
            fixture.RoomId,
            fixture.HostPlayerId,
            ExpectedGameRevision: 3,
            fixture.CharHostId,
            "Stale revision"));
        Assert.False(staleDeclare.IsSuccess);
        Assert.Equal(AiNarrativeRuntimeErrorCode.StaleGameRevision, staleDeclare.Error!.Code);
        Assert.Equal(4L, staleDeclare.CurrentGameRevision);

        // Valid declare then duplicate declaration by same player rejected.
        Assert.True((await orchestrator.DeclareActionAsync(new DeclareNarrativeActionCommand(
            fixture.RoomId,
            fixture.HostPlayerId,
            4,
            fixture.CharHostId,
            "I check the doorway."))).IsSuccess);
        Assert.Equal(
            AiNarrativeRuntimeErrorCode.DuplicateDeclaration,
            (await orchestrator.DeclareActionAsync(new DeclareNarrativeActionCommand(
                fixture.RoomId,
                fixture.HostPlayerId,
                4,
                fixture.CharHostId,
                "Duplicate attempt"))).Error!.Code);

        // Non-host member rejected on generate; stale revision rejected on generate.
        Assert.Equal(
            AiNarrativeRuntimeErrorCode.NotHost,
            (await orchestrator.GenerateAsync(new GenerateNarrativeCommand(fixture.RoomId, fixture.PlayerBId, 4))).Error!.Code);
        var staleGenerate = await orchestrator.GenerateAsync(new GenerateNarrativeCommand(fixture.RoomId, fixture.HostPlayerId, 3));
        Assert.Equal(AiNarrativeRuntimeErrorCode.StaleGameRevision, staleGenerate.Error!.Code);
        Assert.Equal(4L, staleGenerate.CurrentGameRevision);

        // Combat active blocks declare, generate, and flips projection capabilities false.
        fixture.SetCombatActive(revision: 4, active: true);
        var combatProjection = await orchestrator.GetProjectionAsync(fixture.RoomId, fixture.HostPlayerId);
        Assert.True(combatProjection.IsSuccess);
        Assert.False(combatProjection.Value!.Batch.CanSubmit);
        Assert.False(combatProjection.Value.Batch.CanGenerate);

        Assert.Equal(
            AiNarrativeRuntimeErrorCode.CombatActive,
            (await orchestrator.DeclareActionAsync(new DeclareNarrativeActionCommand(
                fixture.RoomId,
                fixture.PlayerBId,
                4,
                fixture.CharBId,
                "During combat"))).Error!.Code);
        Assert.Equal(
            AiNarrativeRuntimeErrorCode.CombatActive,
            (await orchestrator.GenerateAsync(new GenerateNarrativeCommand(fixture.RoomId, fixture.HostPlayerId, 4))).Error!.Code);

        // Incapacitated character rejected after combat ends.
        fixture.SetCombatActive(revision: 5, active: false);
        fixture.MarkCharacterIncapacitated(fixture.CharBId, revision: 5);
        Assert.Equal(
            AiNarrativeRuntimeErrorCode.CharacterNotEligible,
            (await orchestrator.DeclareActionAsync(new DeclareNarrativeActionCommand(
                fixture.RoomId,
                fixture.PlayerBId,
                5,
                fixture.CharBId,
                "Unconscious attempt"))).Error!.Code);
        Assert.Equal(0, executor.CallCount);
    }

    [Fact]
    public void RuntimeContracts_AllErrorCodesMapToUniqueSafeAsciiAndAllTypesRemainInternal()
    {
        var values = Enum.GetValues<AiNarrativeRuntimeErrorCode>();
        var seenCodes = new HashSet<string>(StringComparer.Ordinal);

        foreach (var value in values)
        {
            var wireCode = AiNarrativeRuntimeErrorCodes.ToWireCode(value);
            var safeMessage = AiNarrativeRuntimeErrorCodes.GetSafeMessage(value);
            Assert.False(string.IsNullOrWhiteSpace(wireCode));
            Assert.False(string.IsNullOrWhiteSpace(safeMessage));
            Assert.True(AiNarrativeRuntimeErrorCodes.All.Contains(wireCode));
            Assert.True(seenCodes.Add(wireCode), $"Duplicate wire code '{wireCode}' for {value}.");
        }

        Assert.Equal(values.Length, AiNarrativeRuntimeErrorCodes.All.Count);

        var runtimeTypes = typeof(AiNarrativeRuntimeOrchestrator).Assembly
            .GetTypes()
            .Where(type => string.Equals(type.Namespace, typeof(AiNarrativeRuntimeOrchestrator).Namespace, StringComparison.Ordinal))
            .ToArray();
        Assert.NotEmpty(runtimeTypes);
        foreach (var type in runtimeTypes)
        {
            Assert.False(type.IsPublic, $"Runtime type '{type.FullName}' must remain internal.");
        }
    }

    [Fact]
    public async Task Generate_MultiTurnAndRestoredCheckpoint_FeedsBoundedChronologicalHistoryAndIsolatesRooms()
    {
        var fixture = NarrativeRuntimeTestFixture.CreateDefault(revision: 3);
        var roomB = fixture.AddRoom(revision: 3);
        var roomC = fixture.AddRoom(revision: 5);

        var turnCounter = 0;
        var executor = new ScriptedNarrativeCompletionExecutor((roomId, context, _) =>
        {
            string narrative;
            if (roomId == fixture.RoomId)
            {
                var turn = Interlocked.Increment(ref turnCounter);
                narrative = $"ROOM_A_BEAT_{turn}";
            }
            else if (roomId == roomB.RoomId)
            {
                narrative = "ROOM_B_ISOLATED_SENTINEL";
            }
            else
            {
                narrative = "ROOM_C_POST_RESUME_BEAT";
            }

            return Task.FromResult(AiCompletionResult.Succeeded(
                CreateProposalJson(context.RequestId, context.BaseRevision, narrative),
                latencyMs: 5));
        });

        var orchestrator = fixture.CreateOrchestrator(executor);

        // Run 8 consecutive turns in Room A to exceed the 6-entry bounded prompt window.
        for (var turn = 1; turn <= 8; turn++)
        {
            var declare = await orchestrator.DeclareActionAsync(new DeclareNarrativeActionCommand(
                fixture.RoomId,
                fixture.HostPlayerId,
                ExpectedGameRevision: 3,
                fixture.CharHostId,
                $"Room A turn {turn} action."));
            Assert.True(declare.IsSuccess);

            var generate = await orchestrator.GenerateAsync(new GenerateNarrativeCommand(
                fixture.RoomId,
                fixture.HostPlayerId,
                ExpectedGameRevision: 3));
            Assert.True(generate.IsSuccess);
        }

        // Run a turn in Room B to verify strict cross-room history isolation.
        Assert.True((await orchestrator.DeclareActionAsync(new DeclareNarrativeActionCommand(
            roomB.RoomId,
            roomB.HostPlayerId,
            ExpectedGameRevision: 3,
            roomB.CharHostId,
            "Room B listens quietly."))).IsSuccess);
        Assert.True((await orchestrator.GenerateAsync(new GenerateNarrativeCommand(
            roomB.RoomId,
            roomB.HostPlayerId,
            ExpectedGameRevision: 3))).IsSuccess);

        var roomACalls = executor.CapturedCalls.Where(call => call.RoomId == fixture.RoomId).ToArray();
        Assert.Equal(8, roomACalls.Length);

        // Turn 1: no prior history.
        Assert.Equal(0, roomACalls[0].Context.IncludedHistoryCount);
        using (var doc1 = JsonDocument.Parse(roomACalls[0].Context.CompletionRequest.Messages[1].Content))
        {
            Assert.False(doc1.RootElement.TryGetProperty("recentPublicNarrative", out _));
        }

        // Turn 2: sees Turn 1 narration.
        Assert.Equal(1, roomACalls[1].Context.IncludedHistoryCount);
        using (var doc2 = JsonDocument.Parse(roomACalls[1].Context.CompletionRequest.Messages[1].Content))
        {
            var history = doc2.RootElement.GetProperty("recentPublicNarrative");
            Assert.Equal(1, history.GetArrayLength());
            Assert.Equal(1L, history[0].GetProperty("sequence").GetInt64());
            Assert.Equal("ROOM_A_BEAT_1", history[0].GetProperty("narrative").GetString());
        }

        // Turn 8 (with 7 prior turns): bounded to newest 6 entries [2..7] in chronological order.
        Assert.Equal(AiNarrativeContextLimits.MaxSelectedHistoryEntries, roomACalls[7].Context.IncludedHistoryCount);
        var turn8Payload = roomACalls[7].Context.CompletionRequest.Messages[1].Content;
        Assert.DoesNotContain("ROOM_A_BEAT_1", turn8Payload, StringComparison.Ordinal);
        Assert.DoesNotContain("ROOM_B_ISOLATED_SENTINEL", turn8Payload, StringComparison.Ordinal);
        using (var doc8 = JsonDocument.Parse(turn8Payload))
        {
            var history = doc8.RootElement.GetProperty("recentPublicNarrative");
            Assert.Equal(6, history.GetArrayLength());
            Assert.Equal(
                new long[] { 2, 3, 4, 5, 6, 7 },
                Enumerable.Range(0, 6).Select(i => history[i].GetProperty("sequence").GetInt64()).ToArray());
            Assert.Equal("ROOM_A_BEAT_2", history[0].GetProperty("narrative").GetString());
            Assert.Equal("ROOM_A_BEAT_7", history[5].GetProperty("narrative").GetString());
        }

        // Room B never receives any Room A history.
        var roomBCall = Assert.Single(executor.CapturedCalls, call => call.RoomId == roomB.RoomId);
        Assert.Equal(0, roomBCall.Context.IncludedHistoryCount);
        Assert.DoesNotContain("ROOM_A_BEAT_", roomBCall.Context.CompletionRequest.Messages[1].Content, StringComparison.Ordinal);

        // Restored checkpoint history in Room C flows into the next generation context.
        var restoredHistory = AiNarrativeHistory.Create(roomC.RoomId.ToString("D"));
        for (var seq = 1; seq <= 3; seq++)
        {
            var append = restoredHistory.TryAppend(
                new AiNarrativeProposal(Guid.NewGuid(), baseRevision: 4, $"CHECKPOINT_RESTORED_BEAT_{seq}"),
                expectedHistorySequence: seq - 1,
                currentGameRevision: 4);
            Assert.True(append.IsSuccess);
            restoredHistory = append.History;
        }

        Assert.True(fixture.RoomStore.TryGet(roomC.RoomId, out var roomCSession));
        Assert.True(orchestrator.TryRestoreCheckpointUnderGate(roomCSession!, gameRevision: 5, restoredHistory));

        Assert.True((await orchestrator.DeclareActionAsync(new DeclareNarrativeActionCommand(
            roomC.RoomId,
            roomC.HostPlayerId,
            ExpectedGameRevision: 5,
            roomC.CharHostId,
            "We resume investigating."))).IsSuccess);
        Assert.True((await orchestrator.GenerateAsync(new GenerateNarrativeCommand(
            roomC.RoomId,
            roomC.HostPlayerId,
            ExpectedGameRevision: 5))).IsSuccess);

        var roomCCall = Assert.Single(executor.CapturedCalls, call => call.RoomId == roomC.RoomId);
        Assert.Equal(3, roomCCall.Context.IncludedHistoryCount);
        using (var docC = JsonDocument.Parse(roomCCall.Context.CompletionRequest.Messages[1].Content))
        {
            var history = docC.RootElement.GetProperty("recentPublicNarrative");
            Assert.Equal(3, history.GetArrayLength());
            Assert.Equal("CHECKPOINT_RESTORED_BEAT_1", history[0].GetProperty("narrative").GetString());
            Assert.Equal("CHECKPOINT_RESTORED_BEAT_3", history[2].GetProperty("narrative").GetString());
        }
    }

    [Fact]
    public async Task DeclareAndGenerate_PinnedScenarioRoom_UsesPinnedScenarioContextIsolatesPrivateStateAndRejectsUnrecognizedScenarioScene()
    {
        var fixture = NarrativeRuntimeTestFixture.CreateDefault(revision: 6);
        var scenarioState = CreateRuntimePinnedScenario(
            fixture.HostPlayerId,
            fixture.CharHostId,
            currentSceneId: "study",
            triggeredPublicEventIds: ["event_key_found"]);
        fixture.SetScenario(scenarioState, revision: 6);
        var originalState = fixture.GetGameState();

        var executor = new ScriptedNarrativeCompletionExecutor((_, context, _) =>
            Task.FromResult(AiCompletionResult.Succeeded(
                CreateProposalJson(context.RequestId, context.BaseRevision, "壁炉余烬在书房的微风中轻轻跳动。"),
                latencyMs: 9)));

        var orchestrator = fixture.CreateOrchestrator(executor);

        var declare = await orchestrator.DeclareActionAsync(new DeclareNarrativeActionCommand(
            fixture.RoomId,
            fixture.HostPlayerId,
            ExpectedGameRevision: 6,
            fixture.CharHostId,
            "我靠近书桌查看纸张。"));
        Assert.True(declare.IsSuccess);
        AssertProjectionPrivacyAndWireShape(declare.Value!, fixture, "我靠近书桌查看纸张。");

        var generate = await orchestrator.GenerateAsync(new GenerateNarrativeCommand(
            fixture.RoomId,
            fixture.HostPlayerId,
            ExpectedGameRevision: 6));
        Assert.True(generate.IsSuccess);
        AssertSameCanonicalStateUnchanged(originalState, fixture.GetGameState());
        AssertProjectionPrivacyAndWireShape(generate.Value!.Projection, fixture, "我靠近书桌查看纸张。");

        var captured = Assert.Single(executor.CapturedCalls);
        Assert.Equal("study", captured.Context.SceneId);
        Assert.Equal("blackwood-manor", captured.Context.ScenarioId);
        Assert.Equal(3L, captured.Context.ScenarioProgressionRevision);

        var userJson = captured.Context.CompletionRequest.Messages[1].Content;
        using (var doc = JsonDocument.Parse(userJson))
        {
            var root = doc.RootElement;
            Assert.Equal("study", root.GetProperty("publicScene").GetProperty("sceneId").GetString());
            Assert.Equal("blackwood-manor", root.GetProperty("publicScenario").GetProperty("scenarioId").GetString());
            Assert.Equal(1, root.GetProperty("publicScenario").GetProperty("triggeredPublicEvents").GetArrayLength());
            Assert.Equal(1, root.GetProperty("publicScene").GetProperty("publicExits").GetArrayLength());
            Assert.Equal("cellar", root.GetProperty("publicScene").GetProperty("publicExits")[0].GetProperty("destinationSceneId").GetString());
        }

        string[] forbiddenSentinels =
        [
            InvestigationDefinition.SceneId,
            InvestigationDefinition.SearchDeskActionLabel,
            "RUNTIME_KEEPER_GUIDE_SECRET",
            "RUNTIME_SCENE_KEEPER_NOTES",
            "RUNTIME_NPC_KEEPER_NOTES",
            "RUNTIME_PRIVATE_CLUE_SECRET",
            "RUNTIME_LOCKED_EXIT_SECRET",
            "RUNTIME_UNTRIGGERED_EVENT_SECRET",
            "hidden-sanctum"
        ];
        foreach (var sentinel in forbiddenSentinels)
        {
            Assert.DoesNotContain(sentinel, userJson, StringComparison.OrdinalIgnoreCase);
        }

        // Regression check for runtime defect: when a pinned scenario points to an unrecognized scene,
        // the orchestrator MUST fail closed even though legacy InvestigationState defaults to warehouse-office.
        var corruptedScenario = CreateRuntimePinnedScenario(
            fixture.HostPlayerId,
            fixture.CharHostId,
            currentSceneId: "corrupted_unrecognized_scene_99",
            triggeredPublicEventIds: []);
        fixture.SetScenario(corruptedScenario, revision: 7);

        var corruptedProjection = await orchestrator.GetProjectionAsync(fixture.RoomId, fixture.HostPlayerId);
        Assert.True(corruptedProjection.IsSuccess);
        Assert.False(corruptedProjection.Value!.Batch.CanSubmit);
        Assert.False(corruptedProjection.Value.Batch.CanGenerate);

        var corruptedDeclare = await orchestrator.DeclareActionAsync(new DeclareNarrativeActionCommand(
            fixture.RoomId,
            fixture.HostPlayerId,
            ExpectedGameRevision: 7,
            fixture.CharHostId,
            "我尝试行动。"));
        Assert.False(corruptedDeclare.IsSuccess);
        Assert.Equal(AiNarrativeRuntimeErrorCode.InvalidGameState, corruptedDeclare.Error!.Code);
        Assert.Equal(1, executor.CallCount);
    }

    private static void AssertSameCanonicalStateUnchanged(MultiplayerGameState before, MultiplayerGameState after)
    {
        Assert.Same(before, after);
        Assert.Equal(before.Revision, after.Revision);
    }

    private static ScenarioGameState CreateRuntimePinnedScenario(
        Guid ownerPlayerId,
        Guid characterId,
        string currentSceneId,
        IReadOnlyList<string> triggeredPublicEventIds)
    {
        var scenarioRef = new ScenarioRef("blackwood-manor", 1, new string('c', 64));
        var briefing = new ScenarioBriefing(
            subtitle: "雨夜调查",
            era: "1920s",
            playerRole: "调查员",
            premise: "调查黑木庄园异常。",
            knownFacts: ["暴雨切断了道路。"],
            objectives: ["查明书房异响。"],
            opening: "暴雨拍打着黑木庄园的窗格。",
            contentNote: null);
        var publicEvents = new[]
        {
            new ScenarioPublicEventDefinition("event_key_found", "发现钥匙", "桌旁发现了黄铜钥匙。"),
            new ScenarioPublicEventDefinition("event_secret_door", "RUNTIME_UNTRIGGERED_EVENT_SECRET", "Untriggered summary.")
        };
        var study = new ScenarioSceneDefinition(
            sceneId: "study",
            title: "书房",
            publicDescription: "昏暗的书房里弥漫着潮湿纸张的气味。",
            isEnding: false,
            endingOutcome: null,
            endingSummary: null,
            actions:
            [
                new ScenarioActionDefinition(
                    "search-fireplace",
                    "检查壁炉",
                    "spotHidden",
                    "hard",
                    new ScenarioClueRewardDefinition("clue-fireplace", "RUNTIME_PRIVATE_CLUE_SECRET", "Secret clue body."),
                    "event_secret_door")
            ],
            exits:
            [
                new ScenarioExitDefinition("exit-cellar", "进入地窖", "cellar", ["event_key_found"]),
                new ScenarioExitDefinition("exit-sanctum", "RUNTIME_LOCKED_EXIT_SECRET", "hidden-sanctum", ["event_secret_door"])
            ],
            npcs:
            [
                new ScenarioNpcDefinition("npc-butler", "老管家", "神色不安的管家。", "guarded", "RUNTIME_NPC_KEEPER_NOTES")
            ],
            keeperNotes: "RUNTIME_SCENE_KEEPER_NOTES");
        var cellar = new ScenarioSceneDefinition(
            sceneId: "cellar",
            title: "地窖",
            publicDescription: "潮湿的石阶通向漆黑的地窖。",
            isEnding: false,
            endingOutcome: null,
            endingSummary: null,
            actions: [],
            exits: [],
            npcs: [],
            keeperNotes: null);
        var definition = new ScenarioDefinition(
            ScenarioLimits.SchemaVersion,
            "blackwood-manor",
            1,
            "黑木庄园",
            ScenarioLimits.SupportedSystem,
            ScenarioMetadata.Empty,
            briefing,
            keeperGuide: "RUNTIME_KEEPER_GUIDE_SECRET",
            initialSceneId: "study",
            publicEvents: publicEvents,
            scenes: [study, cellar]);
        var package = new ScenarioPackage(scenarioRef, definition, FixedTimestamp, ownerPlayerId);
        var clues = new[]
        {
            new ScenarioDiscoveredClueRecord(
                ownerPlayerId,
                characterId,
                "study",
                "search-fireplace",
                "clue-private-1",
                "RUNTIME_PRIVATE_CLUE_SECRET",
                "Private discovered clue body.",
                Guid.NewGuid(),
                ProgressionRevision: 3,
                FixedTimestamp)
        };
        var progression = new ScenarioProgressionState(
            scenarioRef,
            currentSceneId,
            transitionCount: 0,
            progressionRevision: 3,
            attempts: [],
            discoveredClues: clues,
            triggeredPublicEventIds: triggeredPublicEventIds);
        return new ScenarioGameState(package, progression);
    }

    internal static string CreateProposalJson(Guid requestId, long baseRevision, string narrative) =>
        JsonSerializer.Serialize(new
        {
            requestId = requestId.ToString("D"),
            baseRevision,
            narrative
        });

    private static void AssertProjectionPrivacyAndWireShape(
        AiNarrativeViewerProjection projection,
        NarrativeRuntimeTestFixture fixture,
        params string[] forbiddenActionTexts)
    {
        var json = JsonSerializer.Serialize(projection);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        AssertExactPropertyNames(root, "roomId", "gameRevision", "history", "batch");
        var batch = root.GetProperty("batch");
        AssertExactPropertyNames(
            batch,
            "state",
            "baseRevision",
            "declarationCount",
            "hasSubmitted",
            "canSubmit",
            "canGenerate");

        string[] forbiddenSentinels =
        [
            fixture.HostPlayerId.ToString("D"),
            fixture.PlayerBId.ToString("D"),
            fixture.PlayerCId.ToString("D"),
            fixture.CharHostId.ToString("D"),
            fixture.CharBId.ToString("D"),
            fixture.CharCId.ToString("D"),
            "HostNicknameSentinel",
            "PlayerBNicknameSentinel",
            "PlayerCNicknameSentinel",
            "CharHostSecretName",
            "CharBSecretName",
            "CharCSecretName",
            .. forbiddenActionTexts
        ];

        var textRepresentation = projection.ToString();
        foreach (var sentinel in forbiddenSentinels)
        {
            Assert.DoesNotContain(sentinel, json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(sentinel, textRepresentation, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static void AssertExactPropertyNames(JsonElement element, params string[] expectedNames)
    {
        var actual = element.EnumerateObject()
            .Select(property => property.Name)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
        var expected = expectedNames
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal<string>(expected, actual.AsEnumerable());
    }

    internal sealed record CapturedCompletionCall(Guid RoomId, AiNarrativeContext Context);

    internal sealed class ScriptedNarrativeCompletionExecutor : IAiNarrativeCompletionExecutor
    {
        private readonly Func<Guid, AiNarrativeContext, CancellationToken, Task<AiCompletionResult>> _handler;
        private readonly ConcurrentQueue<CapturedCompletionCall> _calls = new();
        private int _callCount;

        public ScriptedNarrativeCompletionExecutor(
            Func<Guid, AiNarrativeContext, CancellationToken, Task<AiCompletionResult>> handler)
        {
            _handler = handler;
        }

        public int CallCount => Volatile.Read(ref _callCount);

        public IReadOnlyList<CapturedCompletionCall> CapturedCalls => _calls.ToArray();

        public Task<AiCompletionResult> ExecuteAsync(
            Guid roomId,
            AiNarrativeContext context,
            CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _callCount);
            _calls.Enqueue(new CapturedCompletionCall(roomId, context));
            return _handler(roomId, context, cancellationToken);
        }
    }

    internal sealed class PausedCompletionInvocation
    {
        private readonly TaskCompletionSource<AiCompletionResult> _resultSource =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<bool> _cancelledSource =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public PausedCompletionInvocation(
            Guid roomId,
            AiNarrativeContext context,
            CancellationToken cancellationToken,
            bool autoCancelOnToken)
        {
            RoomId = roomId;
            Context = context;
            CancellationToken = cancellationToken;
            cancellationToken.Register(() =>
            {
                _cancelledSource.TrySetResult(true);
                if (autoCancelOnToken)
                {
                    _resultSource.TrySetCanceled(cancellationToken);
                }
            });
        }

        public Guid RoomId { get; }

        public AiNarrativeContext Context { get; }

        public CancellationToken CancellationToken { get; }

        public Task<AiCompletionResult> Task => _resultSource.Task;

        public Task WaitForCancellationAsync(TimeSpan timeout) =>
            _cancelledSource.Task.WaitAsync(timeout);

        public void CompleteWithProposal(string narrative) =>
            _resultSource.TrySetResult(AiCompletionResult.Succeeded(
                CreateProposalJson(Context.RequestId, Context.BaseRevision, narrative),
                latencyMs: 5));

        public void CompleteWithResult(AiCompletionResult result) =>
            _resultSource.TrySetResult(result);

        public void Cancel() =>
            _resultSource.TrySetCanceled(CancellationToken);
    }

    internal sealed class PausingNarrativeCompletionExecutor : IAiNarrativeCompletionExecutor
    {
        private readonly bool _autoCancelOnToken;
        private readonly ConcurrentQueue<PausedCompletionInvocation> _invocations = new();
        private readonly SemaphoreSlim _arrivalSignal = new(0);
        private int _callCount;
        private int _activeCount;
        private int _maxObservedActiveCount;

        public PausingNarrativeCompletionExecutor(bool autoCancelOnToken = false)
        {
            _autoCancelOnToken = autoCancelOnToken;
        }

        public int CallCount => Volatile.Read(ref _callCount);

        public int ActiveCount => Volatile.Read(ref _activeCount);

        public int MaxObservedActiveCount => Volatile.Read(ref _maxObservedActiveCount);

        public async Task<AiCompletionResult> ExecuteAsync(
            Guid roomId,
            AiNarrativeContext context,
            CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _callCount);
            var activeNow = Interlocked.Increment(ref _activeCount);
            UpdateMaxObserved(activeNow);

            var invocation = new PausedCompletionInvocation(roomId, context, cancellationToken, _autoCancelOnToken);
            _invocations.Enqueue(invocation);
            _arrivalSignal.Release();

            try
            {
                return await invocation.Task;
            }
            finally
            {
                Interlocked.Decrement(ref _activeCount);
            }
        }

        public async Task<PausedCompletionInvocation> WaitForNextCallAsync(TimeSpan timeout)
        {
            var acquired = await _arrivalSignal.WaitAsync(timeout);
            Assert.True(acquired, "Timed out waiting for completion executor invocation.");
            Assert.True(_invocations.TryDequeue(out var invocation));
            return invocation!;
        }

        private void UpdateMaxObserved(int candidate)
        {
            while (true)
            {
                var current = Volatile.Read(ref _maxObservedActiveCount);
                if (candidate <= current)
                {
                    return;
                }

                if (Interlocked.CompareExchange(ref _maxObservedActiveCount, candidate, current) == current)
                {
                    return;
                }
            }
        }
    }

    internal sealed class NarrativeRuntimeTestFixture
    {
        public InMemoryRoomStore RoomStore { get; } = new();
        public InMemoryGameStateStore GameStateStore { get; } = new();
        public RoomMutationDeliveryGate MutationGate { get; } = new();

        public Guid RoomId { get; private set; }
        public Guid HostPlayerId { get; private set; }
        public Guid PlayerBId { get; private set; }
        public Guid PlayerCId { get; private set; }
        public Guid CharHostId { get; private set; }
        public Guid CharBId { get; private set; }
        public Guid CharCId { get; private set; }

        public static NarrativeRuntimeTestFixture CreateDefault(long revision = 1)
        {
            var fixture = new NarrativeRuntimeTestFixture();
            var room = fixture.AddRoom(revision);
            fixture.RoomId = room.RoomId;
            fixture.HostPlayerId = room.HostPlayerId;
            fixture.PlayerBId = room.PlayerBId;
            fixture.PlayerCId = room.PlayerCId;
            fixture.CharHostId = room.CharHostId;
            fixture.CharBId = room.CharBId;
            fixture.CharCId = room.CharCId;
            return fixture;
        }

        public RoomSetup AddRoom(long revision = 1)
        {
            var roomId = Guid.NewGuid();
            var hostId = Guid.NewGuid();
            var playerBId = Guid.NewGuid();
            var playerCId = Guid.NewGuid();
            var charHostId = Guid.NewGuid();
            var charBId = Guid.NewGuid();
            var charCId = Guid.NewGuid();

            var room = new RoomSession(
                roomId,
                hostId,
                maxPlayers: 4,
                RoomStatus.Lobby,
                revision: 1,
                FixedTimestamp,
                [
                    new RoomPlayer(hostId, "HostNicknameSentinel", IsHost: true, IsReady: true, IsConnected: true),
                    new RoomPlayer(playerBId, "PlayerBNicknameSentinel", IsHost: false, IsReady: true, IsConnected: true),
                    new RoomPlayer(playerCId, "PlayerCNicknameSentinel", IsHost: false, IsReady: true, IsConnected: true)
                ]);
            Assert.True(RoomStore.TryAdd(room));

            var state = new MultiplayerGameState(
                roomId,
                revision,
                MultiplayerGameStatus.Active,
                FixedTimestamp,
                [
                    CreateCharacter(charHostId, hostId, "CharHostSecretName"),
                    CreateCharacter(charBId, playerBId, "CharBSecretName"),
                    CreateCharacter(charCId, playerCId, "CharCSecretName")
                ],
                investigation: InvestigationState.Empty);
            Assert.True(GameStateStore.TryAdd(state));

            return new RoomSetup(roomId, hostId, playerBId, playerCId, charHostId, charBId, charCId);
        }

        public AiNarrativeRuntimeOrchestrator CreateOrchestrator(
            IAiNarrativeCompletionExecutor executor,
            AiNarrativeRuntimeOptions? options = null) =>
            new(
                RoomStore,
                GameStateStore,
                MutationGate,
                executor,
                options: options);

        public MultiplayerGameState GetGameState(Guid? roomId = null)
        {
            var targetId = roomId ?? RoomId;
            Assert.True(GameStateStore.TryGet(targetId, out var state));
            return state!;
        }

        public void AdvanceGameRevision(long newRevision, Guid? roomId = null)
        {
            var targetId = roomId ?? RoomId;
            var current = GetGameState(targetId);
            var replacement = new MultiplayerGameState(
                current.RoomId,
                newRevision,
                current.Status,
                current.CreatedAt,
                current.Characters,
                current.LastCheck,
                current.Combat,
                current.Investigation,
                current.Scenario);
            Assert.True(GameStateStore.TryReplace(current, replacement));
        }

        public void SetScenario(ScenarioGameState? scenario, long revision, Guid? roomId = null)
        {
            var targetId = roomId ?? RoomId;
            var current = GetGameState(targetId);
            var replacement = new MultiplayerGameState(
                current.RoomId,
                revision,
                current.Status,
                current.CreatedAt,
                current.Characters,
                current.LastCheck,
                current.Combat,
                current.Investigation,
                scenario);
            Assert.True(GameStateStore.TryReplace(current, replacement));
        }

        public void SetCombatActive(long revision, bool active, Guid? roomId = null)
        {
            var targetId = roomId ?? RoomId;
            var current = GetGameState(targetId);
            var combat = active ? CreateActiveCombatSession(Guid.NewGuid()) : null;
            var replacement = new MultiplayerGameState(
                current.RoomId,
                revision,
                current.Status,
                current.CreatedAt,
                current.Characters,
                current.LastCheck,
                combat,
                current.Investigation);
            Assert.True(GameStateStore.TryReplace(current, replacement));
        }

        public void MarkCharacterIncapacitated(Guid characterId, long revision, Guid? roomId = null)
        {
            var targetId = roomId ?? RoomId;
            var current = GetGameState(targetId);
            var updatedCharacters = current.Characters.Select(character =>
                character.CharacterId == characterId
                    ? CreateCharacter(character.CharacterId, character.OwnerPlayerId, character.Name, unconscious: true)
                    : character);
            var replacement = new MultiplayerGameState(
                current.RoomId,
                revision,
                current.Status,
                current.CreatedAt,
                updatedCharacters,
                current.LastCheck,
                current.Combat,
                current.Investigation);
            Assert.True(GameStateStore.TryReplace(current, replacement));
        }

        public void ReassignCharacterOwner(Guid characterId, Guid newOwnerPlayerId, Guid? roomId = null)
        {
            var targetId = roomId ?? RoomId;
            var current = GetGameState(targetId);
            var updatedCharacters = current.Characters.Select(character =>
                character.CharacterId == characterId
                    ? CreateCharacter(character.CharacterId, newOwnerPlayerId, character.Name)
                    : character);
            var replacement = new MultiplayerGameState(
                current.RoomId,
                current.Revision,
                current.Status,
                current.CreatedAt,
                updatedCharacters,
                current.LastCheck,
                current.Combat,
                current.Investigation);
            Assert.True(GameStateStore.TryReplace(current, replacement));
        }

        public void RemoveMember(Guid playerId, Guid? roomId = null)
        {
            var targetId = roomId ?? RoomId;
            Assert.True(RoomStore.TryGet(targetId, out var current));
            var replacement = new RoomSession(
                current!.RoomId,
                current.HostPlayerId,
                current.MaxPlayers,
                current.Status,
                current.Revision + 1,
                current.CreatedAt,
                current.Players.Where(player => player.PlayerId != playerId),
                current.AiConfiguration);
            Assert.True(RoomStore.TryReplace(current, replacement));
        }

        public void CloseRoom(Guid? roomId = null)
        {
            var targetId = roomId ?? RoomId;
            Assert.True(RoomStore.TryGet(targetId, out var current));
            var closed = new RoomSession(
                current!.RoomId,
                current.HostPlayerId,
                current.MaxPlayers,
                RoomStatus.Closed,
                current.Revision + 1,
                current.CreatedAt,
                [],
                current.AiConfiguration);
            Assert.True(RoomStore.TryReplace(current, closed));
        }

        private static CharacterState CreateCharacter(
            Guid characterId,
            Guid ownerPlayerId,
            string name,
            bool unconscious = false) =>
            new(
                characterId,
                ownerPlayerId,
                name,
                new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
                {
                    ["spotHidden"] = 60
                },
                new CharacterHealthState(
                    12,
                    12,
                    60,
                    MajorWound: false,
                    Unconscious: unconscious,
                    Dying: false,
                    Dead: false,
                    History: [],
                    LastDamageEvent: null));

        private static CombatSession CreateActiveCombatSession(Guid combatId)
        {
            var npcWeapon = CocCombatDamageRules.NormalizeWeapon("club", "Club", "1d6", true, "melee_non_impaling");
            var npcProfile = new CombatDamageProfile(50, 50, CocCombatDamageRules.DeriveDamageBonus(50, 50), npcWeapon, 2);
            var npcParticipant = CombatSessionState.CreateParticipant(
                new CombatParticipantId("opponent:0"),
                null,
                null,
                "Cultist",
                "opponent",
                "opponent",
                40,
                45,
                30,
                [CombatResponse.Dodge],
                1,
                true,
                npcProfile,
                new OpponentVitalityState(10, 10),
                CombatResponse.Dodge);

            return new CombatSession(
                combatId,
                true,
                1,
                0,
                [npcParticipant.ParticipantId],
                [npcParticipant],
                new Dictionary<string, int>(),
                new Dictionary<string, int>(),
                null,
                null,
                [],
                new Dictionary<string, DamageDispositionState>(),
                new Dictionary<Guid, DyingScheduleState>(),
                FixedTimestamp,
                null,
                null,
                "warehouse-ambush");
        }
    }

    internal sealed record RoomSetup(
        Guid RoomId,
        Guid HostPlayerId,
        Guid PlayerBId,
        Guid PlayerCId,
        Guid CharHostId,
        Guid CharBId,
        Guid CharCId);
}
