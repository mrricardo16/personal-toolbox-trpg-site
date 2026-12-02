using System.Collections.ObjectModel;
using System.Text;

namespace Trpg.Multiplayer.Api.Ai.Scheduling;

/// <summary>
/// Synchronized in-memory bounded room action batch scheduler and AI request lifecycle state machine.
/// Purely synchronous with short critical sections; never holds locks across network or async I/O.
/// </summary>
internal sealed class AiNarrativeBatchScheduler : IAiNarrativeBatchScheduler
{
    public const int MaxDeclarationsPerBatch = 16;
    public const int MaxDeclarationTextUtf8Bytes = 1024;
    public const int MaxBatchTotalTextUtf8Bytes = 8192;
    public const int MaxTrackedRooms = 256;
    public const int MaxIdUtf8Bytes = 128;

    private static readonly UTF8Encoding StrictUtf8 = new(
        encoderShouldEmitUTF8Identifier: false,
        throwOnInvalidBytes: true);

    private readonly object _gate = new();
    private readonly Dictionary<string, RoomState> _rooms = new(StringComparer.Ordinal);

    public int TrackedRoomCount
    {
        get
        {
            lock (_gate)
            {
                return _rooms.Count;
            }
        }
    }

    public AiBatchSubmitResult SubmitDeclaration(
        string roomId,
        long baseRevision,
        string playerId,
        string characterId,
        string actionText)
    {
        if (!IsValidId(roomId))
        {
            return AiBatchSubmitResult.Rejected(AiBatchSchedulerErrorCodes.InvalidRoomId);
        }

        if (baseRevision <= 0)
        {
            return AiBatchSubmitResult.Rejected(AiBatchSchedulerErrorCodes.InvalidBaseRevision);
        }

        if (!IsValidId(playerId))
        {
            return AiBatchSubmitResult.Rejected(AiBatchSchedulerErrorCodes.InvalidPlayerId);
        }

        if (!IsValidId(characterId))
        {
            return AiBatchSubmitResult.Rejected(AiBatchSchedulerErrorCodes.InvalidCharacterId);
        }

        if (!TryValidateActionText(actionText, out var textUtf8Bytes, out var textErrorCode))
        {
            return AiBatchSubmitResult.Rejected(textErrorCode!);
        }

        lock (_gate)
        {
            if (!_rooms.TryGetValue(roomId, out var room))
            {
                if (_rooms.Count >= MaxTrackedRooms)
                {
                    return AiBatchSubmitResult.Rejected(AiBatchSchedulerErrorCodes.RoomCapacityExceeded);
                }

                room = new RoomState(baseRevision);
                var newBatch = new CollectingBatchState(baseRevision);
                var firstDeclaration = newBatch.Add(playerId, characterId, actionText, textUtf8Bytes);
                room.Collecting = newBatch;
                _rooms.Add(roomId, room);

                return AiBatchSubmitResult.Accepted(
                    firstDeclaration,
                    newBatch.CreateSnapshot(roomId));
            }

            if (baseRevision < room.CanonicalRevision)
            {
                return AiBatchSubmitResult.Rejected(AiBatchSchedulerErrorCodes.StaleRevision);
            }

            if (baseRevision > room.CanonicalRevision)
            {
                var discardedCollecting = room.Collecting is not null;
                var invalidatedRequestId = InvalidateActiveWorkForRevisionAdvance(room, baseRevision);

                var advancedBatch = new CollectingBatchState(baseRevision);
                var declaration = advancedBatch.Add(playerId, characterId, actionText, textUtf8Bytes);
                room.Collecting = advancedBatch;

                return AiBatchSubmitResult.Accepted(
                    declaration,
                    advancedBatch.CreateSnapshot(roomId),
                    revisionAdvanced: true,
                    discardedObsoleteCollecting: discardedCollecting,
                    invalidatedRequestId: invalidatedRequestId);
            }

            if (room.InFlight is not null)
            {
                return AiBatchSubmitResult.Rejected(AiBatchSchedulerErrorCodes.RequestInFlight);
            }

            if (room.Collecting is null)
            {
                var freshBatch = new CollectingBatchState(baseRevision);
                var firstDeclaration = freshBatch.Add(playerId, characterId, actionText, textUtf8Bytes);
                room.Collecting = freshBatch;

                return AiBatchSubmitResult.Accepted(
                    firstDeclaration,
                    freshBatch.CreateSnapshot(roomId));
            }

            if (room.Collecting.ContainsPlayer(playerId))
            {
                return AiBatchSubmitResult.Rejected(AiBatchSchedulerErrorCodes.DuplicatePlayerDeclaration);
            }

            if (room.Collecting.ContainsCharacter(characterId))
            {
                return AiBatchSubmitResult.Rejected(AiBatchSchedulerErrorCodes.DuplicateCharacterDeclaration);
            }

            if (room.Collecting.Count >= MaxDeclarationsPerBatch)
            {
                return AiBatchSubmitResult.Rejected(AiBatchSchedulerErrorCodes.BatchPlayerCapacityExceeded);
            }

            if (room.Collecting.TotalTextUtf8Bytes + textUtf8Bytes > MaxBatchTotalTextUtf8Bytes)
            {
                return AiBatchSubmitResult.Rejected(AiBatchSchedulerErrorCodes.BatchTextCapacityExceeded);
            }

            var accepted = room.Collecting.Add(playerId, characterId, actionText, textUtf8Bytes);
            return AiBatchSubmitResult.Accepted(
                accepted,
                room.Collecting.CreateSnapshot(roomId));
        }
    }

    public AiBatchSealResult SealBatch(string roomId, long expectedBaseRevision)
    {
        if (!IsValidId(roomId))
        {
            return AiBatchSealResult.Rejected(AiBatchSchedulerErrorCodes.InvalidRoomId);
        }

        if (expectedBaseRevision <= 0)
        {
            return AiBatchSealResult.Rejected(AiBatchSchedulerErrorCodes.InvalidBaseRevision);
        }

        lock (_gate)
        {
            if (!_rooms.TryGetValue(roomId, out var room))
            {
                return AiBatchSealResult.Rejected(AiBatchSchedulerErrorCodes.EmptyBatch);
            }

            if (expectedBaseRevision < room.CanonicalRevision)
            {
                return AiBatchSealResult.Rejected(AiBatchSchedulerErrorCodes.StaleRevision);
            }

            if (expectedBaseRevision > room.CanonicalRevision)
            {
                var hadCollecting = room.Collecting is not null;
                var invalidatedRequestId = InvalidateActiveWorkForRevisionAdvance(room, expectedBaseRevision);
                var hadObsoleteWork = hadCollecting || invalidatedRequestId.HasValue;

                return AiBatchSealResult.Rejected(
                    hadObsoleteWork
                        ? AiBatchSchedulerErrorCodes.RevisionMismatch
                        : AiBatchSchedulerErrorCodes.EmptyBatch,
                    revisionAdvanced: true,
                    discardedObsoleteCollecting: hadCollecting,
                    invalidatedRequestId: invalidatedRequestId);
            }

            if (room.InFlight is not null)
            {
                return AiBatchSealResult.Rejected(AiBatchSchedulerErrorCodes.RequestInFlight);
            }

            if (room.Collecting is null || room.Collecting.Count == 0)
            {
                return AiBatchSealResult.Rejected(AiBatchSchedulerErrorCodes.EmptyBatch);
            }

            var requestId = Guid.NewGuid();
            var immutableDeclarations = room.Collecting.CreateImmutableDeclarationsCopy();
            var totalBytes = room.Collecting.TotalTextUtf8Bytes;

            room.InFlight = new InFlightRequestState(
                requestId,
                expectedBaseRevision,
                immutableDeclarations.Count,
                totalBytes);
            room.Collecting = null;

            var request = new AiNarrativeBatchRequest(
                roomId,
                requestId,
                expectedBaseRevision,
                immutableDeclarations,
                totalBytes);

            return AiBatchSealResult.Sealed(request);
        }
    }

    public AiRequestTransitionResult CompleteRequest(string roomId, Guid requestId, long baseRevision) =>
        TryTransitionTerminal(roomId, requestId, baseRevision, AiNarrativeRequestOutcome.Completed, failureReason: null);

    public AiRequestTransitionResult CompleteRequest(AiNarrativeRequestToken token) =>
        token is null
            ? AiRequestTransitionResult.Rejected(AiBatchSchedulerErrorCodes.InvalidRoomId)
            : CompleteRequest(token.RoomId, token.RequestId, token.BaseRevision);

    public AiRequestTransitionResult FailRequest(
        string roomId,
        Guid requestId,
        long baseRevision,
        AiRequestFailureReason failureReason = AiRequestFailureReason.ProviderError) =>
        TryTransitionTerminal(roomId, requestId, baseRevision, AiNarrativeRequestOutcome.Failed, failureReason);

    public AiRequestTransitionResult FailRequest(
        AiNarrativeRequestToken token,
        AiRequestFailureReason failureReason = AiRequestFailureReason.ProviderError) =>
        token is null
            ? AiRequestTransitionResult.Rejected(AiBatchSchedulerErrorCodes.InvalidRoomId)
            : FailRequest(token.RoomId, token.RequestId, token.BaseRevision, failureReason);

    public AiRequestTransitionResult CancelRequest(string roomId, Guid requestId, long baseRevision) =>
        TryTransitionTerminal(roomId, requestId, baseRevision, AiNarrativeRequestOutcome.Cancelled, failureReason: null);

    public AiRequestTransitionResult CancelRequest(AiNarrativeRequestToken token) =>
        token is null
            ? AiRequestTransitionResult.Rejected(AiBatchSchedulerErrorCodes.InvalidRoomId)
            : CancelRequest(token.RoomId, token.RequestId, token.BaseRevision);

    public AiRevisionInvalidationResult InvalidateRevision(string roomId, long canonicalRevision)
    {
        if (!IsValidId(roomId))
        {
            return AiRevisionInvalidationResult.Rejected(AiBatchSchedulerErrorCodes.InvalidRoomId);
        }

        if (canonicalRevision <= 0)
        {
            return AiRevisionInvalidationResult.Rejected(AiBatchSchedulerErrorCodes.InvalidBaseRevision);
        }

        lock (_gate)
        {
            if (!_rooms.TryGetValue(roomId, out var room))
            {
                return AiRevisionInvalidationResult.NotTracked(canonicalRevision);
            }

            if (canonicalRevision < room.CanonicalRevision)
            {
                return AiRevisionInvalidationResult.Rejected(AiBatchSchedulerErrorCodes.StaleRevision);
            }

            if (canonicalRevision == room.CanonicalRevision)
            {
                return AiRevisionInvalidationResult.NoChange(room.CanonicalRevision);
            }

            var previousRevision = room.CanonicalRevision;
            var discardedCollecting = room.Collecting is not null;
            var invalidatedRequestId = InvalidateActiveWorkForRevisionAdvance(room, canonicalRevision);

            return AiRevisionInvalidationResult.Invalidated(
                previousRevision,
                canonicalRevision,
                discardedCollecting,
                invalidatedRequestId);
        }
    }

    public AiRoomRemovalResult RemoveRoom(string roomId)
    {
        if (!IsValidId(roomId))
        {
            return AiRoomRemovalResult.Rejected(AiBatchSchedulerErrorCodes.InvalidRoomId);
        }

        lock (_gate)
        {
            if (!_rooms.Remove(roomId, out var removed))
            {
                return AiRoomRemovalResult.NotTracked();
            }

            var hadCollecting = removed.Collecting is not null;
            var cancelledInFlightRequestId = removed.InFlight?.RequestId;
            var lastKnownRevision = removed.CanonicalRevision;

            removed.Collecting = null;
            removed.InFlight = null;
            removed.LastTerminal = null;

            return AiRoomRemovalResult.Removed(
                hadCollecting,
                cancelledInFlightRequestId,
                lastKnownRevision);
        }
    }

    public AiRoomSchedulerSnapshot? TryGetRoomSnapshot(string roomId)
    {
        if (!IsValidId(roomId))
        {
            return null;
        }

        lock (_gate)
        {
            if (!_rooms.TryGetValue(roomId, out var room))
            {
                return null;
            }

            var state = room.InFlight is not null
                ? AiRoomBatchState.InFlight
                : room.Collecting is not null
                    ? AiRoomBatchState.Collecting
                    : AiRoomBatchState.Idle;

            var collectingSnapshot = room.Collecting?.CreateSnapshot(roomId);
            var inFlightSummary = room.InFlight is null
                ? null
                : new AiInFlightRequestSummary(
                    roomId,
                    room.InFlight.RequestId,
                    room.InFlight.BaseRevision,
                    room.InFlight.DeclarationCount,
                    room.InFlight.TotalTextUtf8Bytes);

            return new AiRoomSchedulerSnapshot(
                roomId,
                room.CanonicalRevision,
                state,
                collectingSnapshot,
                inFlightSummary,
                room.LastTerminal);
        }
    }

    private AiRequestTransitionResult TryTransitionTerminal(
        string roomId,
        Guid requestId,
        long baseRevision,
        AiNarrativeRequestOutcome targetOutcome,
        AiRequestFailureReason? failureReason)
    {
        if (!IsValidId(roomId))
        {
            return AiRequestTransitionResult.Rejected(AiBatchSchedulerErrorCodes.InvalidRoomId);
        }

        if (requestId == Guid.Empty)
        {
            return AiRequestTransitionResult.Rejected(AiBatchSchedulerErrorCodes.InvalidRequestId);
        }

        if (baseRevision <= 0)
        {
            return AiRequestTransitionResult.Rejected(AiBatchSchedulerErrorCodes.InvalidBaseRevision);
        }

        if (failureReason.HasValue && !Enum.IsDefined(failureReason.Value))
        {
            return AiRequestTransitionResult.Rejected(AiBatchSchedulerErrorCodes.InvalidFailureReason);
        }

        lock (_gate)
        {
            if (!_rooms.TryGetValue(roomId, out var room))
            {
                return AiRequestTransitionResult.Rejected(AiBatchSchedulerErrorCodes.RoomNotFound);
            }

            if (room.InFlight is not null
                && room.InFlight.RequestId == requestId
                && room.InFlight.BaseRevision == baseRevision)
            {
                var summary = new AiRequestTerminalSummary(
                    requestId,
                    baseRevision,
                    targetOutcome,
                    failureReason);

                room.InFlight = null;
                room.LastTerminal = summary;
                return AiRequestTransitionResult.Transitioned(summary);
            }

            if (room.LastTerminal is not null
                && room.LastTerminal.RequestId == requestId
                && room.LastTerminal.BaseRevision == baseRevision)
            {
                var duplicateError = room.LastTerminal.Outcome == AiNarrativeRequestOutcome.Invalidated
                    ? AiBatchSchedulerErrorCodes.RequestInvalidated
                    : AiBatchSchedulerErrorCodes.RequestAlreadyTerminal;
                return AiRequestTransitionResult.Rejected(duplicateError);
            }

            if (baseRevision < room.CanonicalRevision)
            {
                return AiRequestTransitionResult.Rejected(AiBatchSchedulerErrorCodes.StaleRevision);
            }

            if (room.InFlight is null)
            {
                return AiRequestTransitionResult.Rejected(AiBatchSchedulerErrorCodes.NoActiveRequest);
            }

            return AiRequestTransitionResult.Rejected(AiBatchSchedulerErrorCodes.RequestTokenMismatch);
        }
    }

    private static Guid? InvalidateActiveWorkForRevisionAdvance(RoomState room, long newCanonicalRevision)
    {
        room.CanonicalRevision = newCanonicalRevision;
        room.Collecting = null;

        if (room.InFlight is null)
        {
            return null;
        }

        var invalidatedRequestId = room.InFlight.RequestId;
        room.LastTerminal = new AiRequestTerminalSummary(
            room.InFlight.RequestId,
            room.InFlight.BaseRevision,
            AiNarrativeRequestOutcome.Invalidated,
            FailureReason: null);
        room.InFlight = null;

        return invalidatedRequestId;
    }

    private static bool IsValidId(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        if (char.IsWhiteSpace(value[0]) || char.IsWhiteSpace(value[^1]))
        {
            return false;
        }

        foreach (var ch in value)
        {
            if (char.IsControl(ch))
            {
                return false;
            }
        }

        try
        {
            var byteCount = StrictUtf8.GetByteCount(value);
            return byteCount is > 0 and <= MaxIdUtf8Bytes;
        }
        catch (EncoderFallbackException)
        {
            return false;
        }
    }

    private static bool TryValidateActionText(
        string? actionText,
        out int utf8ByteCount,
        out string? errorCode)
    {
        utf8ByteCount = 0;

        if (string.IsNullOrWhiteSpace(actionText))
        {
            errorCode = AiBatchSchedulerErrorCodes.InvalidActionText;
            return false;
        }

        if (actionText.Any(ch => char.IsControl(ch) && ch is not ('\n' or '\r' or '\t')))
        {
            errorCode = AiBatchSchedulerErrorCodes.InvalidActionText;
            return false;
        }

        try
        {
            utf8ByteCount = StrictUtf8.GetByteCount(actionText);
        }
        catch (EncoderFallbackException)
        {
            errorCode = AiBatchSchedulerErrorCodes.InvalidActionText;
            return false;
        }

        if (utf8ByteCount > MaxDeclarationTextUtf8Bytes)
        {
            utf8ByteCount = 0;
            errorCode = AiBatchSchedulerErrorCodes.ActionTextTooLarge;
            return false;
        }

        errorCode = null;
        return true;
    }

    private sealed class RoomState(long canonicalRevision)
    {
        public long CanonicalRevision { get; set; } = canonicalRevision;
        public CollectingBatchState? Collecting { get; set; }
        public InFlightRequestState? InFlight { get; set; }
        public AiRequestTerminalSummary? LastTerminal { get; set; }
    }

    private sealed class CollectingBatchState(long baseRevision)
    {
        private readonly List<AiPlayerActionDeclaration> _declarations = new(capacity: 4);
        private readonly HashSet<string> _playerIds = new(StringComparer.Ordinal);
        private readonly HashSet<string> _characterIds = new(StringComparer.Ordinal);

        public long BaseRevision { get; } = baseRevision;
        public int Count => _declarations.Count;
        public int TotalTextUtf8Bytes { get; private set; }

        public bool ContainsPlayer(string playerId) => _playerIds.Contains(playerId);

        public bool ContainsCharacter(string characterId) => _characterIds.Contains(characterId);

        public AiPlayerActionDeclaration Add(
            string playerId,
            string characterId,
            string actionText,
            int textUtf8Bytes)
        {
            var declaration = new AiPlayerActionDeclaration(
                Order: _declarations.Count + 1,
                PlayerId: playerId,
                CharacterId: characterId,
                ActionText: actionText,
                TextUtf8Bytes: textUtf8Bytes);

            _declarations.Add(declaration);
            _playerIds.Add(playerId);
            _characterIds.Add(characterId);
            TotalTextUtf8Bytes += textUtf8Bytes;

            return declaration;
        }

        public IReadOnlyList<AiPlayerActionDeclaration> CreateImmutableDeclarationsCopy()
        {
            var copy = _declarations.ToArray();
            return new ReadOnlyCollection<AiPlayerActionDeclaration>(copy);
        }

        public AiNarrativeBatchSnapshot CreateSnapshot(string roomId) =>
            new(
                roomId,
                BaseRevision,
                CreateImmutableDeclarationsCopy(),
                TotalTextUtf8Bytes);
    }

    private sealed class InFlightRequestState(
        Guid requestId,
        long baseRevision,
        int declarationCount,
        int totalTextUtf8Bytes)
    {
        public Guid RequestId { get; } = requestId;
        public long BaseRevision { get; } = baseRevision;
        public int DeclarationCount { get; } = declarationCount;
        public int TotalTextUtf8Bytes { get; } = totalTextUtf8Bytes;
    }
}
