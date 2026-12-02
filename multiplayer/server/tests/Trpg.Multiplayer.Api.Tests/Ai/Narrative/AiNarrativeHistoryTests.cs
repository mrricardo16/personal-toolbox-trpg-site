using System.Reflection;
using System.Text.Json;
using Trpg.Multiplayer.Api.Ai.Narrative;
using Trpg.Multiplayer.Api.Ai.Proposals;
using Xunit;

namespace Trpg.Multiplayer.Api.Tests.Ai.Narrative;

public sealed class AiNarrativeHistoryTests
{
    private const string RoomAlpha = "room-alpha";
    private const string RoomBeta = "room-beta";

    [Fact]
    public void Create_InitialHistory_StartsAtSequenceZeroWithEmptyEntriesAndEmptySnapshot()
    {
        var history = AiNarrativeHistory.Create(RoomAlpha);
        var snapshot = history.ToSnapshot();

        Assert.Equal(RoomAlpha, history.RoomId);
        Assert.Equal(0L, history.Sequence);
        Assert.Empty(history.Entries);

        Assert.Equal(RoomAlpha, snapshot.RoomId);
        Assert.Equal(0L, snapshot.Sequence);
        Assert.Empty(snapshot.Entries);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(" room-alpha")]
    [InlineData("room-alpha ")]
    public void Create_InvalidRoomId_ThrowsArgumentException(string? invalidRoomId)
    {
        Assert.Throws<ArgumentException>(() => AiNarrativeHistory.Create(invalidRoomId!));
    }

    [Fact]
    public void TryAppend_ReturnsNewImmutableHistoryAndPreservesPriorHistoryAndSnapshots()
    {
        var initial = AiNarrativeHistory.Create(RoomAlpha);
        var initialSnapshot = initial.ToSnapshot();

        var firstRequestId = CreateDeterministicGuid(1);
        var firstProposal = CreateValidatedProposal(firstRequestId, baseRevision: 4, "Rain drums on the skylight.");
        var firstResult = initial.TryAppend(firstProposal, expectedHistorySequence: 0, currentGameRevision: 4);

        Assert.True(firstResult.IsSuccess);
        Assert.Null(firstResult.Failure);
        Assert.Null(firstResult.FailureCode);
        Assert.NotNull(firstResult.AppendedEntry);
        Assert.NotSame(initial, firstResult.History);

        // Prior history and snapshot remain completely unchanged.
        Assert.Equal(0L, initial.Sequence);
        Assert.Empty(initial.Entries);
        Assert.Equal(0L, initialSnapshot.Sequence);
        Assert.Empty(initialSnapshot.Entries);

        var firstSnapshot = firstResult.History.ToSnapshot();
        var secondRequestId = CreateDeterministicGuid(2);
        var secondProposal = CreateValidatedProposal(secondRequestId, baseRevision: 5, "A lantern flickers down the corridor.");
        var secondResult = firstResult.History.TryAppend(secondProposal, expectedHistorySequence: 1, currentGameRevision: 5);

        Assert.True(secondResult.IsSuccess);
        Assert.NotSame(firstResult.History, secondResult.History);

        // First history and first snapshot remain unchanged after second append.
        Assert.Equal(1L, firstResult.History.Sequence);
        Assert.Single(firstResult.History.Entries);
        Assert.Equal(1L, firstSnapshot.Sequence);
        Assert.Single(firstSnapshot.Entries);

        Assert.Equal(2L, secondResult.History.Sequence);
        Assert.Equal(2, secondResult.History.Entries.Count);

        // Collections cannot be mutated via IList<T>.
        var historyList = Assert.IsAssignableFrom<IList<AiNarrativeEntry>>(secondResult.History.Entries);
        Assert.Throws<NotSupportedException>(() => historyList.Clear());
        Assert.Throws<NotSupportedException>(() => historyList[0] = firstResult.AppendedEntry!);

        var snapshotList = Assert.IsAssignableFrom<IList<AiNarrativeSnapshotEntry>>(secondResult.History.ToSnapshot().Entries);
        Assert.Throws<NotSupportedException>(() => snapshotList.Clear());
    }

    [Fact]
    public void TryAppend_MaintainsExactChronologicalOrderingAndAllowsDistinctNarrationsAtSameBaseRevision()
    {
        var history = AiNarrativeHistory.Create(RoomAlpha);
        var id1 = CreateDeterministicGuid(10);
        var id2 = CreateDeterministicGuid(11);
        var id3 = CreateDeterministicGuid(12);

        var r1 = history.TryAppend(
            CreateValidatedProposal(id1, baseRevision: 7, "First beat at revision 7."),
            expectedHistorySequence: 0,
            currentGameRevision: 7);
        Assert.True(r1.IsSuccess);

        var r2 = r1.History.TryAppend(
            CreateValidatedProposal(id2, baseRevision: 7, "Second distinct beat still at revision 7."),
            expectedHistorySequence: 1,
            currentGameRevision: 7);
        Assert.True(r2.IsSuccess);

        var r3 = r2.History.TryAppend(
            CreateValidatedProposal(id3, baseRevision: 8, "Third beat after revision advanced to 8."),
            expectedHistorySequence: 2,
            currentGameRevision: 8);
        Assert.True(r3.IsSuccess);

        var snapshot = r3.History.ToSnapshot();
        Assert.Equal(3L, snapshot.Sequence);
        Assert.Equal<long>(new long[] { 1, 2, 3 }, snapshot.Entries.Select(entry => entry.Sequence));
        Assert.Equal<Guid>(new[] { id1, id2, id3 }, snapshot.Entries.Select(entry => entry.RequestId));
        Assert.Equal<long>(new long[] { 7, 7, 8 }, snapshot.Entries.Select(entry => entry.BaseRevision));
        Assert.Equal<string>(
            new[]
            {
                "First beat at revision 7.",
                "Second distinct beat still at revision 7.",
                "Third beat after revision advanced to 8."
            },
            snapshot.Entries.Select(entry => entry.Narrative));
    }

    [Fact]
    public void TryAppend_BoundedTo32EntriesWithDeterministicOldestFirstEvictionAndNoSequenceReset()
    {
        var history = AiNarrativeHistory.Create(RoomAlpha);

        for (var i = 1; i <= 32; i++)
        {
            var proposal = CreateValidatedProposal(CreateDeterministicGuid(i), baseRevision: 10, $"Narration #{i}");
            var result = history.TryAppend(proposal, expectedHistorySequence: i - 1, currentGameRevision: 10);
            Assert.True(result.IsSuccess);
            history = result.History;
        }

        Assert.Equal(32L, history.Sequence);
        Assert.Equal(32, history.Entries.Count);
        Assert.Equal(1L, history.Entries[0].Sequence);
        Assert.Equal(32L, history.Entries[31].Sequence);

        // 33rd append evicts only sequence 1 and retains sequences 2..33.
        var append33 = history.TryAppend(
            CreateValidatedProposal(CreateDeterministicGuid(33), baseRevision: 11, "Narration #33"),
            expectedHistorySequence: 32,
            currentGameRevision: 11);

        Assert.True(append33.IsSuccess);
        history = append33.History;
        Assert.Equal(33L, history.Sequence);
        Assert.Equal(32, history.Entries.Count);
        Assert.Equal(2L, history.Entries[0].Sequence);
        Assert.Equal(33L, history.Entries[31].Sequence);
        Assert.Equal(CreateDeterministicGuid(2), history.Entries[0].RequestId);
        Assert.Equal(CreateDeterministicGuid(33), history.Entries[31].RequestId);

        // Append through 40: retains exact window 9..40 without sequence reset.
        for (var i = 34; i <= 40; i++)
        {
            var proposal = CreateValidatedProposal(CreateDeterministicGuid(i), baseRevision: 11, $"Narration #{i}");
            var result = history.TryAppend(proposal, expectedHistorySequence: i - 1, currentGameRevision: 11);
            Assert.True(result.IsSuccess);
            history = result.History;
        }

        var snapshot = history.ToSnapshot();
        Assert.Equal(40L, snapshot.Sequence);
        Assert.Equal(32, snapshot.Entries.Count);
        Assert.Equal<long>(Enumerable.Range(9, 32).Select(value => (long)value), snapshot.Entries.Select(entry => entry.Sequence));
        Assert.Equal("Narration #9", snapshot.Entries[0].Narrative);
        Assert.Equal("Narration #40", snapshot.Entries[31].Narrative);
    }

    [Fact]
    public void TryAppend_FailedChecks_FailWithFixedSafeCodeAndCauseNoMutationOrEviction()
    {
        // Fill history to full 32-entry capacity so we also verify failures never evict oldest entries.
        var history = AiNarrativeHistory.Create(RoomAlpha);
        for (var i = 1; i <= 32; i++)
        {
            var proposal = CreateValidatedProposal(CreateDeterministicGuid(100 + i), baseRevision: 20, $"Entry {i}");
            var append = history.TryAppend(proposal, expectedHistorySequence: i - 1, currentGameRevision: 20);
            Assert.True(append.IsSuccess);
            history = append.History;
        }

        var beforeSnapshot = history.ToSnapshot();
        var freshProposal = CreateValidatedProposal(CreateDeterministicGuid(999), baseRevision: 20, "Fresh narration.");
        var duplicateOldestProposal = CreateValidatedProposal(CreateDeterministicGuid(101), baseRevision: 20, "Duplicate oldest.");
        var duplicateNewestProposal = CreateValidatedProposal(CreateDeterministicGuid(132), baseRevision: 20, "Duplicate newest.");
        var staleRevisionProposal = CreateValidatedProposal(CreateDeterministicGuid(998), baseRevision: 19, "Stale base revision.");
        var futureRevisionProposal = CreateValidatedProposal(CreateDeterministicGuid(997), baseRevision: 21, "Future base revision.");

        AssertFailureUnchanged(
            history,
            beforeSnapshot,
            history.TryAppend(null, expectedHistorySequence: 32, currentGameRevision: 20),
            AiNarrativeAppendFailureCode.InvalidProposal,
            AiNarrativeAppendFailureCodes.InvalidProposal);

        AssertFailureUnchanged(
            history,
            beforeSnapshot,
            history.TryAppend(freshProposal, expectedHistorySequence: 32, currentGameRevision: 0),
            AiNarrativeAppendFailureCode.InvalidGameRevision,
            AiNarrativeAppendFailureCodes.InvalidGameRevision);

        AssertFailureUnchanged(
            history,
            beforeSnapshot,
            history.TryAppend(freshProposal, expectedHistorySequence: 32, currentGameRevision: -5),
            AiNarrativeAppendFailureCode.InvalidGameRevision,
            AiNarrativeAppendFailureCodes.InvalidGameRevision);

        AssertFailureUnchanged(
            history,
            beforeSnapshot,
            history.TryAppend(freshProposal, expectedHistorySequence: 31, currentGameRevision: 20),
            AiNarrativeAppendFailureCode.StaleHistorySequence,
            AiNarrativeAppendFailureCodes.StaleHistorySequence);

        AssertFailureUnchanged(
            history,
            beforeSnapshot,
            history.TryAppend(freshProposal, expectedHistorySequence: 33, currentGameRevision: 20),
            AiNarrativeAppendFailureCode.StaleHistorySequence,
            AiNarrativeAppendFailureCodes.StaleHistorySequence);

        AssertFailureUnchanged(
            history,
            beforeSnapshot,
            history.TryAppend(freshProposal, expectedHistorySequence: -1, currentGameRevision: 20),
            AiNarrativeAppendFailureCode.StaleHistorySequence,
            AiNarrativeAppendFailureCodes.StaleHistorySequence);

        AssertFailureUnchanged(
            history,
            beforeSnapshot,
            history.TryAppend(staleRevisionProposal, expectedHistorySequence: 32, currentGameRevision: 20),
            AiNarrativeAppendFailureCode.StaleGameRevision,
            AiNarrativeAppendFailureCodes.StaleGameRevision);

        AssertFailureUnchanged(
            history,
            beforeSnapshot,
            history.TryAppend(futureRevisionProposal, expectedHistorySequence: 32, currentGameRevision: 20),
            AiNarrativeAppendFailureCode.StaleGameRevision,
            AiNarrativeAppendFailureCodes.StaleGameRevision);

        AssertFailureUnchanged(
            history,
            beforeSnapshot,
            history.TryAppend(duplicateOldestProposal, expectedHistorySequence: 32, currentGameRevision: 20),
            AiNarrativeAppendFailureCode.DuplicateRequestId,
            AiNarrativeAppendFailureCodes.DuplicateRequestId);

        AssertFailureUnchanged(
            history,
            beforeSnapshot,
            history.TryAppend(duplicateNewestProposal, expectedHistorySequence: 32, currentGameRevision: 20),
            AiNarrativeAppendFailureCode.DuplicateRequestId,
            AiNarrativeAppendFailureCodes.DuplicateRequestId);
    }

    [Fact]
    public void TryAppend_OverflowBoundary_SucceedsUpToInt64MaxThenFailsWithoutWrapResetOrEviction()
    {
        var history = AiNarrativeHistory.CreateAtSequenceBoundary(RoomAlpha, long.MaxValue - 32);

        for (var i = 0; i < 32; i++)
        {
            var expectedSequence = (long.MaxValue - 32) + i;
            var proposal = CreateValidatedProposal(CreateDeterministicGuid(500 + i), baseRevision: 3, $"Boundary #{i + 1}");
            var result = history.TryAppend(proposal, expectedHistorySequence: expectedSequence, currentGameRevision: 3);
            Assert.True(result.IsSuccess);
            history = result.History;
        }

        Assert.Equal(long.MaxValue, history.Sequence);
        Assert.Equal(32, history.Entries.Count);
        Assert.Equal(long.MaxValue - 31, history.Entries[0].Sequence);
        Assert.Equal(long.MaxValue, history.Entries[31].Sequence);

        var snapshotAtMax = history.ToSnapshot();
        var overflowProposal = CreateValidatedProposal(CreateDeterministicGuid(600), baseRevision: 3, "Must fail overflow.");
        var overflowResult = history.TryAppend(
            overflowProposal,
            expectedHistorySequence: long.MaxValue,
            currentGameRevision: 3);

        AssertFailureUnchanged(
            history,
            snapshotAtMax,
            overflowResult,
            AiNarrativeAppendFailureCode.SequenceOverflow,
            AiNarrativeAppendFailureCodes.SequenceOverflow);
        Assert.Equal(long.MaxValue, overflowResult.History.Sequence);
        Assert.Equal(long.MaxValue - 31, overflowResult.History.Entries[0].Sequence);
        Assert.Equal(long.MaxValue, overflowResult.History.Entries[31].Sequence);
    }

    [Fact]
    public void TryAppend_RoomIsolation_SeparateRoomsDoNotShareSequenceEntriesOrSnapshots()
    {
        var roomA = AiNarrativeHistory.Create(RoomAlpha);
        var roomB = AiNarrativeHistory.Create(RoomBeta);
        var sharedRequestId = CreateDeterministicGuid(777);

        var appendA = roomA.TryAppend(
            CreateValidatedProposal(sharedRequestId, baseRevision: 2, "Room A narrative."),
            expectedHistorySequence: 0,
            currentGameRevision: 2);
        Assert.True(appendA.IsSuccess);

        // Room B remains completely untouched.
        Assert.Equal(0L, roomB.Sequence);
        Assert.Empty(roomB.Entries);

        var appendB = roomB.TryAppend(
            CreateValidatedProposal(sharedRequestId, baseRevision: 9, "Room B independent narrative."),
            expectedHistorySequence: 0,
            currentGameRevision: 9);
        Assert.True(appendB.IsSuccess);

        var snapshotA = appendA.History.ToSnapshot();
        var snapshotB = appendB.History.ToSnapshot();

        Assert.Equal(RoomAlpha, snapshotA.RoomId);
        Assert.Equal(1L, snapshotA.Sequence);
        Assert.Single(snapshotA.Entries);
        Assert.Equal("Room A narrative.", snapshotA.Entries[0].Narrative);
        Assert.Equal(2L, snapshotA.Entries[0].BaseRevision);

        Assert.Equal(RoomBeta, snapshotB.RoomId);
        Assert.Equal(1L, snapshotB.Sequence);
        Assert.Single(snapshotB.Entries);
        Assert.Equal("Room B independent narrative.", snapshotB.Entries[0].Narrative);
        Assert.Equal(9L, snapshotB.Entries[0].BaseRevision);
    }

    [Fact]
    public void ToSnapshot_WireShapeAndPlainTextPreservedVerbatimWithoutPrivateMetadata()
    {
        const string plainTextWithHtmlAndLineBreaks =
            "<script>alert('xss')</script>\nLine 2 & <b>bold</b>\r\n\t昏暗的仓库里脚步声回荡。";
        var requestId = CreateDeterministicGuid(888);
        var proposal = CreateValidatedProposal(requestId, baseRevision: 15, plainTextWithHtmlAndLineBreaks);

        var result = AiNarrativeHistory.Create(RoomAlpha)
            .TryAppend(proposal, expectedHistorySequence: 0, currentGameRevision: 15);
        Assert.True(result.IsSuccess);

        var snapshot = result.History.ToSnapshot();
        var json = JsonSerializer.Serialize(snapshot);

        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        Assert.Equal(JsonValueKind.Object, root.ValueKind);

        var rootPropertyNames = root.EnumerateObject()
            .Select(property => property.Name)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal<string>(
            new[]
            {
                AiNarrativeHistoryProtocol.EntriesField,
                AiNarrativeHistoryProtocol.RoomIdField,
                AiNarrativeHistoryProtocol.SequenceField
            },
            rootPropertyNames.AsEnumerable());

        Assert.Equal(RoomAlpha, root.GetProperty("roomId").GetString());
        Assert.Equal(1L, root.GetProperty("sequence").GetInt64());

        var entriesElement = root.GetProperty("entries");
        Assert.Equal(JsonValueKind.Array, entriesElement.ValueKind);
        var entryElement = Assert.Single(entriesElement.EnumerateArray());

        var entryPropertyNames = entryElement.EnumerateObject()
            .Select(property => property.Name)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal<string>(
            new[]
            {
                AiNarrativeHistoryProtocol.BaseRevisionField,
                AiNarrativeHistoryProtocol.NarrativeField,
                AiNarrativeHistoryProtocol.RequestIdField,
                AiNarrativeHistoryProtocol.SequenceField
            },
            entryPropertyNames.AsEnumerable());

        Assert.Equal(1L, entryElement.GetProperty("sequence").GetInt64());
        Assert.Equal(requestId.ToString("D"), entryElement.GetProperty("requestId").GetString());
        Assert.Equal(15L, entryElement.GetProperty("baseRevision").GetInt64());
        Assert.Equal(plainTextWithHtmlAndLineBreaks, entryElement.GetProperty("narrative").GetString());

        // Diagnostic ToString outputs never dump raw narrative text.
        Assert.DoesNotContain(plainTextWithHtmlAndLineBreaks, result.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(plainTextWithHtmlAndLineBreaks, result.History.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(plainTextWithHtmlAndLineBreaks, result.AppendedEntry!.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(plainTextWithHtmlAndLineBreaks, snapshot.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(plainTextWithHtmlAndLineBreaks, snapshot.Entries[0].ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void NarrativeTypes_AreInternalImmutableWithExactWirePropertiesAndNoRawTextAppendEntryPoint()
    {
        Type[] narrativeTypes =
        [
            typeof(AiNarrativeHistoryProtocol),
            typeof(AiNarrativeAppendFailureCode),
            typeof(AiNarrativeAppendFailureCodes),
            typeof(AiNarrativeEntry),
            typeof(AiNarrativeSnapshotEntry),
            typeof(AiNarrativeSnapshot),
            typeof(AiNarrativeAppendResult),
            typeof(AiNarrativeHistory)
        ];

        foreach (var type in narrativeTypes)
        {
            Assert.False(type.IsPublic, $"Type {type.Name} must remain internal.");
        }

        var snapshotProperties = typeof(AiNarrativeSnapshot)
            .GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.Equal<string>(
            new[]
            {
                nameof(AiNarrativeSnapshot.Entries),
                nameof(AiNarrativeSnapshot.RoomId),
                nameof(AiNarrativeSnapshot.Sequence)
            },
            snapshotProperties.Select(property => property.Name).OrderBy(name => name, StringComparer.Ordinal).AsEnumerable());
        Assert.All(snapshotProperties, property => Assert.False(property.CanWrite));

        var snapshotEntryProperties = typeof(AiNarrativeSnapshotEntry)
            .GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.Equal<string>(
            new[]
            {
                nameof(AiNarrativeSnapshotEntry.BaseRevision),
                nameof(AiNarrativeSnapshotEntry.Narrative),
                nameof(AiNarrativeSnapshotEntry.RequestId),
                nameof(AiNarrativeSnapshotEntry.Sequence)
            },
            snapshotEntryProperties.Select(property => property.Name).OrderBy(name => name, StringComparer.Ordinal).AsEnumerable());
        Assert.All(snapshotEntryProperties, property => Assert.False(property.CanWrite));

        // Verify TryAppend is the sole accessible append entry point and only accepts validated AiNarrativeProposal.
        var accessibleAppendMethods = typeof(AiNarrativeHistory)
            .GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Where(method => !method.IsPrivate && method.Name.Contains("Append", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        var singleAppend = Assert.Single(accessibleAppendMethods);
        Assert.Equal(nameof(AiNarrativeHistory.TryAppend), singleAppend.Name);
        var appendParamTypes = singleAppend.GetParameters().Select(parameter => parameter.ParameterType).ToArray();
        Assert.Equal<Type>(
            new[] { typeof(AiNarrativeProposal), typeof(long), typeof(long) },
            appendParamTypes.AsEnumerable());
        Assert.DoesNotContain(typeof(string), appendParamTypes);
    }

    private static AiNarrativeProposal CreateValidatedProposal(Guid requestId, long baseRevision, string narrative)
    {
        var payload = JsonSerializer.Serialize(new
        {
            requestId = requestId.ToString("D"),
            baseRevision,
            narrative
        });

        var validation = AiNarrativeProposalValidator.Instance.Validate(
            payload,
            new AiNarrativeProposalExpectation(requestId, baseRevision));

        Assert.True(validation.IsSuccess, $"Expected proposal validation to succeed, got {validation.FailureCode}.");
        Assert.NotNull(validation.Proposal);
        return validation.Proposal!;
    }

    private static Guid CreateDeterministicGuid(int seed) =>
        Guid.Parse($"550e8400-e29b-41d4-a716-{seed:000000000000}");

    private static void AssertFailureUnchanged(
        AiNarrativeHistory expectedHistory,
        AiNarrativeSnapshot expectedSnapshot,
        AiNarrativeAppendResult result,
        AiNarrativeAppendFailureCode expectedFailure,
        string expectedCode)
    {
        Assert.False(result.IsSuccess);
        Assert.Null(result.AppendedEntry);
        Assert.Equal(expectedFailure, result.Failure);
        Assert.Equal(expectedCode, result.FailureCode);
        Assert.True(AiNarrativeAppendFailureCodes.All.Contains(result.FailureCode!));
        Assert.Same(expectedHistory, result.History);
        Assert.Equal(expectedSnapshot, result.History.ToSnapshot());
        Assert.DoesNotContain("Exception", result.FailureCode!, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Exception", result.ToString(), StringComparison.OrdinalIgnoreCase);
    }
}
