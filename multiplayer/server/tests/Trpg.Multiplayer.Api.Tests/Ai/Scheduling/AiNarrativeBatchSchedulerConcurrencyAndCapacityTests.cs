using System.Text;
using Trpg.Multiplayer.Api.Ai.Scheduling;
using Xunit;

namespace Trpg.Multiplayer.Api.Tests.Ai.Scheduling;

public sealed class AiNarrativeBatchSchedulerConcurrencyAndCapacityTests
{
    [Fact]
    public void ConcurrentSealOnSameRoom_ExactlyOneSucceedsAndRestReceiveRequestInFlight()
    {
        var scheduler = new AiNarrativeBatchScheduler();
        Assert.True(scheduler.SubmitDeclaration("room-race", 1, "p1", "c1", "Open the cellar hatch.").Succeeded);
        Assert.True(scheduler.SubmitDeclaration("room-race", 1, "p2", "c2", "Hold the lantern steady.").Succeeded);

        const int threadCount = 16;
        var results = new AiBatchSealResult[threadCount];

        RunSimultaneously(threadCount, index =>
        {
            results[index] = scheduler.SealBatch("room-race", 1);
        });

        var winners = results.Where(r => r.Succeeded).ToList();
        var losers = results.Where(r => !r.Succeeded).ToList();

        Assert.Single(winners);
        Assert.Equal(threadCount - 1, losers.Count);
        var winnerRequest = winners[0].Request;
        Assert.NotNull(winnerRequest);
        Assert.NotEqual(Guid.Empty, winnerRequest.RequestId);
        Assert.Equal(2, winnerRequest.Declarations.Count);
        Assert.All(losers, r => Assert.Equal(AiBatchSchedulerErrorCodes.RequestInFlight, r.ErrorCode));

        var snapshot = scheduler.TryGetRoomSnapshot("room-race");
        Assert.NotNull(snapshot);
        Assert.Equal(AiRoomBatchState.InFlight, snapshot.State);
        Assert.NotNull(snapshot.InFlightRequest);
        Assert.Equal(winnerRequest.RequestId, snapshot.InFlightRequest.RequestId);
    }

    [Fact]
    public void ConcurrentSubmitSamePlayerAndConcurrentTerminalTransition_ExactlyOneWinsEach()
    {
        var scheduler = new AiNarrativeBatchScheduler();
        const int threadCount = 16;

        var submitResults = new AiBatchSubmitResult[threadCount];
        RunSimultaneously(threadCount, index =>
        {
            submitResults[index] = scheduler.SubmitDeclaration(
                "room-dup-race",
                1,
                "player-1",
                $"char-{index}",
                $"Attempt {index}");
        });

        Assert.Single(submitResults, r => r.Succeeded);
        Assert.Equal(
            threadCount - 1,
            submitResults.Count(r => !r.Succeeded && r.ErrorCode == AiBatchSchedulerErrorCodes.DuplicatePlayerDeclaration));

        var sealedResult = scheduler.SealBatch("room-dup-race", 1);
        Assert.True(sealedResult.Succeeded);
        Assert.NotNull(sealedResult.Request);
        var token = sealedResult.Request.Token;

        var transitionResults = new AiRequestTransitionResult[threadCount];
        RunSimultaneously(threadCount, index =>
        {
            transitionResults[index] = (index % 3) switch
            {
                0 => scheduler.CompleteRequest(token),
                1 => scheduler.FailRequest(token, AiRequestFailureReason.ProviderError),
                _ => scheduler.CancelRequest(token)
            };
        });

        Assert.Single(transitionResults, r => r.Succeeded);
        Assert.Equal(
            threadCount - 1,
            transitionResults.Count(r => !r.Succeeded && r.ErrorCode == AiBatchSchedulerErrorCodes.RequestAlreadyTerminal));
    }

    [Fact]
    public void ConcurrentIndependentRooms_OperateInParallelWithoutInterference()
    {
        var scheduler = new AiNarrativeBatchScheduler();
        const int roomCount = 16;
        var completedRoomIds = new string?[roomCount];

        RunSimultaneously(roomCount, index =>
        {
            var roomId = $"parallel-room-{index}";
            Assert.True(scheduler.SubmitDeclaration(roomId, 1, $"p-{index}-a", $"c-{index}-a", "Action A").Succeeded);
            Assert.True(scheduler.SubmitDeclaration(roomId, 1, $"p-{index}-b", $"c-{index}-b", "Action B").Succeeded);

            var sealedResult = scheduler.SealBatch(roomId, 1);
            Assert.True(sealedResult.Succeeded);
            Assert.NotNull(sealedResult.Request);
            Assert.Equal(2, sealedResult.Request.Declarations.Count);

            var complete = scheduler.CompleteRequest(sealedResult.Request.Token);
            Assert.True(complete.Succeeded);
            completedRoomIds[index] = roomId;
        });

        Assert.Equal(roomCount, scheduler.TrackedRoomCount);
        for (var i = 0; i < roomCount; i++)
        {
            Assert.Equal($"parallel-room-{i}", completedRoomIds[i]);
            var snapshot = scheduler.TryGetRoomSnapshot($"parallel-room-{i}");
            Assert.NotNull(snapshot);
            Assert.Equal(AiRoomBatchState.Idle, snapshot.State);
            Assert.Equal(AiNarrativeRequestOutcome.Completed, snapshot.LastTerminal?.Outcome);
        }
    }

    [Fact]
    public void BatchPlayerAndCharacterCapacity_Allows16AndRejects17thFailClosed()
    {
        var scheduler = new AiNarrativeBatchScheduler();

        for (var i = 1; i <= AiNarrativeBatchScheduler.MaxDeclarationsPerBatch; i++)
        {
            var res = scheduler.SubmitDeclaration("room-cap-16", 1, $"player-{i}", $"char-{i}", $"Action {i}");
            Assert.True(res.Succeeded);
            Assert.Equal(i, res.AcceptedDeclaration?.Order);
        }

        var duplicateAtCap = scheduler.SubmitDeclaration("room-cap-16", 1, "player-1", "char-99", "Dup at cap");
        Assert.False(duplicateAtCap.Succeeded);
        Assert.Equal(AiBatchSchedulerErrorCodes.DuplicatePlayerDeclaration, duplicateAtCap.ErrorCode);

        var seventeenth = scheduler.SubmitDeclaration("room-cap-16", 1, "player-17", "char-17", "Too many players");
        Assert.False(seventeenth.Succeeded);
        Assert.Equal(AiBatchSchedulerErrorCodes.BatchPlayerCapacityExceeded, seventeenth.ErrorCode);

        var sealedResult = scheduler.SealBatch("room-cap-16", 1);
        Assert.True(sealedResult.Succeeded);
        Assert.NotNull(sealedResult.Request);
        Assert.Equal(AiNarrativeBatchScheduler.MaxDeclarationsPerBatch, sealedResult.Request.Declarations.Count);
        Assert.Equal("player-1", sealedResult.Request.Declarations[0].PlayerId);
        Assert.Equal("player-16", sealedResult.Request.Declarations[15].PlayerId);
    }

    [Fact]
    public void BatchTotalTextUtf8ByteCapacity_Allows8192BytesAndRejectsOverflowFailClosed()
    {
        var scheduler = new AiNarrativeBatchScheduler();
        var chunk1024 = new string('k', AiNarrativeBatchScheduler.MaxDeclarationTextUtf8Bytes);

        for (var i = 1; i <= 8; i++)
        {
            var res = scheduler.SubmitDeclaration("room-bytes", 1, $"p-{i}", $"c-{i}", chunk1024);
            Assert.True(res.Succeeded);
        }

        var snapshotBeforeOverflow = scheduler.TryGetRoomSnapshot("room-bytes");
        Assert.NotNull(snapshotBeforeOverflow);
        Assert.NotNull(snapshotBeforeOverflow.CollectingBatch);
        Assert.Equal(AiNarrativeBatchScheduler.MaxBatchTotalTextUtf8Bytes, snapshotBeforeOverflow.CollectingBatch.TotalTextUtf8Bytes);

        var overflow = scheduler.SubmitDeclaration("room-bytes", 1, "p-9", "c-9", "x");
        Assert.False(overflow.Succeeded);
        Assert.Equal(AiBatchSchedulerErrorCodes.BatchTextCapacityExceeded, overflow.ErrorCode);

        var sealedResult = scheduler.SealBatch("room-bytes", 1);
        Assert.True(sealedResult.Succeeded);
        Assert.NotNull(sealedResult.Request);
        Assert.Equal(8, sealedResult.Request.Declarations.Count);
        Assert.Equal(AiNarrativeBatchScheduler.MaxBatchTotalTextUtf8Bytes, sealedResult.Request.TotalTextUtf8Bytes);

        var cjkChunk1023 = new string('查', 341);
        Assert.Equal(1023, Encoding.UTF8.GetByteCount(cjkChunk1023));
        for (var i = 1; i <= 8; i++)
        {
            Assert.True(scheduler.SubmitDeclaration("room-bytes-utf8", 1, $"p-{i}", $"c-{i}", cjkChunk1023).Succeeded);
        }

        Assert.True(scheduler.SubmitDeclaration("room-bytes-utf8", 1, "p-9", "c-9", "12345678").Succeeded);
        var utf8Overflow = scheduler.SubmitDeclaration("room-bytes-utf8", 1, "p-10", "c-10", "!");
        Assert.False(utf8Overflow.Succeeded);
        Assert.Equal(AiBatchSchedulerErrorCodes.BatchTextCapacityExceeded, utf8Overflow.ErrorCode);
    }

    [Fact]
    public void RoomTrackingCapacity_Allows256FailClosedWithoutEviction_AndRemovalFreesSlot()
    {
        var scheduler = new AiNarrativeBatchScheduler();
        var inFlightTokens = new List<AiNarrativeRequestToken>();

        for (var i = 1; i <= AiNarrativeBatchScheduler.MaxTrackedRooms; i++)
        {
            var roomId = $"room-{i:D3}";
            Assert.True(scheduler.SubmitDeclaration(roomId, 1, "p1", "c1", "Action text.").Succeeded);

            if (i % 3 == 0)
            {
                var sealedResult = scheduler.SealBatch(roomId, 1);
                Assert.True(sealedResult.Succeeded);
                Assert.NotNull(sealedResult.Request);
                inFlightTokens.Add(sealedResult.Request.Token);
            }
            else if (i % 3 == 1)
            {
                var sealedResult = scheduler.SealBatch(roomId, 1);
                Assert.True(sealedResult.Succeeded);
                Assert.NotNull(sealedResult.Request);
                Assert.True(scheduler.CompleteRequest(sealedResult.Request.Token).Succeeded);
            }
        }

        Assert.Equal(AiNarrativeBatchScheduler.MaxTrackedRooms, scheduler.TrackedRoomCount);

        var rejected257 = scheduler.SubmitDeclaration("room-257", 1, "p1", "c1", "Should fail closed.");
        Assert.False(rejected257.Succeeded);
        Assert.Equal(AiBatchSchedulerErrorCodes.RoomCapacityExceeded, rejected257.ErrorCode);
        Assert.Equal(AiNarrativeBatchScheduler.MaxTrackedRooms, scheduler.TrackedRoomCount);
        Assert.Null(scheduler.TryGetRoomSnapshot("room-257"));

        Assert.NotNull(scheduler.TryGetRoomSnapshot("room-001"));
        Assert.Equal(AiRoomBatchState.Idle, scheduler.TryGetRoomSnapshot("room-001")?.State);
        Assert.Equal(AiRoomBatchState.Collecting, scheduler.TryGetRoomSnapshot("room-002")?.State);
        Assert.Equal(AiRoomBatchState.InFlight, scheduler.TryGetRoomSnapshot("room-003")?.State);

        Assert.True(scheduler.SubmitDeclaration("room-002", 1, "p2", "c2", "Existing tracked room still works.").Succeeded);

        var removed = scheduler.RemoveRoom("room-001");
        Assert.True(removed.Succeeded);
        Assert.True(removed.WasTracked);
        Assert.Equal(AiNarrativeBatchScheduler.MaxTrackedRooms - 1, scheduler.TrackedRoomCount);

        var accepted257 = scheduler.SubmitDeclaration("room-257", 1, "p1", "c1", "Now room slot is available.");
        Assert.True(accepted257.Succeeded);
        Assert.Equal(AiNarrativeBatchScheduler.MaxTrackedRooms, scheduler.TrackedRoomCount);

        foreach (var token in inFlightTokens)
        {
            Assert.True(scheduler.CompleteRequest(token).Succeeded);
        }
    }

    [Fact]
    public void RepeatedRoomCreateAndRemoveCycles_DoNotAccumulateTombstonesAndRejectOldTokens()
    {
        var scheduler = new AiNarrativeBatchScheduler();
        var oldTokens = new List<AiNarrativeRequestToken>();

        for (var i = 1; i <= 400; i++)
        {
            var roomId = $"ephemeral-room-{i}";
            Assert.True(scheduler.SubmitDeclaration(roomId, 1, "p1", "c1", "Transient action.").Succeeded);
            var sealedResult = scheduler.SealBatch(roomId, 1);
            Assert.True(sealedResult.Succeeded);
            Assert.NotNull(sealedResult.Request);
            oldTokens.Add(sealedResult.Request.Token);

            var removed = scheduler.RemoveRoom(roomId);
            Assert.True(removed.Succeeded);
            Assert.True(removed.WasTracked);
            Assert.Equal(0, scheduler.TrackedRoomCount);
        }

        Assert.Equal(0, scheduler.TrackedRoomCount);
        foreach (var token in oldTokens)
        {
            var late = scheduler.CompleteRequest(token);
            Assert.False(late.Succeeded);
            Assert.Equal(AiBatchSchedulerErrorCodes.RoomNotFound, late.ErrorCode);
        }
    }

    private static void RunSimultaneously(int threadCount, Action<int> action)
    {
        using var ready = new CountdownEvent(threadCount);
        using var start = new ManualResetEventSlim(false);
        var exceptions = new Exception?[threadCount];
        var threads = new Thread[threadCount];

        for (var i = 0; i < threadCount; i++)
        {
            var index = i;
            threads[i] = new Thread(() =>
            {
                ready.Signal();
                start.Wait();
                try
                {
                    action(index);
                }
                catch (Exception ex)
                {
                    exceptions[index] = ex;
                }
            })
            {
                IsBackground = true
            };
            threads[i].Start();
        }

        Assert.True(ready.Wait(TimeSpan.FromSeconds(10)));
        start.Set();

        foreach (var thread in threads)
        {
            Assert.True(thread.Join(TimeSpan.FromSeconds(10)));
        }

        var firstFailure = exceptions.FirstOrDefault(e => e is not null);
        if (firstFailure is not null)
        {
            throw new AggregateException("Concurrent test thread failed.", firstFailure);
        }
    }
}
