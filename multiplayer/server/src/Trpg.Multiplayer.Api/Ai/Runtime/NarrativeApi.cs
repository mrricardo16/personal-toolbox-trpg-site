using System.Text.Json;
using Trpg.Multiplayer.Api.Rooms;

namespace Trpg.Multiplayer.Api.Ai.Runtime;

internal static class NarrativeApi
{
    private const int MaxBodyBytes = 16 * 1024;
    private const long MaxSafeInteger = 9007199254740991L;

    internal static void MapNarrativeEndpoints(this WebApplication app)
    {
        app.MapGet("/api/rooms/{roomId:guid}/game/narrative", GetAsync);
        app.MapPost("/api/rooms/{roomId:guid}/game/narrative/declare", DeclareAsync);
        app.MapPost("/api/rooms/{roomId:guid}/game/narrative/generate", GenerateAsync);
    }

    private static async Task<IResult> GetAsync(Guid roomId, HttpRequest request,
        IPlayerSessionStore sessions, IRoomStore rooms, IAiNarrativeRuntimeOrchestrator runtime)
    {
        var denied = Authorize(roomId, request, sessions, rooms, out var session, out var token);
        if (denied is not null) return denied;
        return Project(await runtime.GetProjectionAsync(roomId, session!.PlayerId, token));
    }

    private static async Task<IResult> DeclareAsync(Guid roomId, HttpRequest request,
        IPlayerSessionStore sessions, IRoomStore rooms, IAiNarrativeRuntimeOrchestrator runtime)
    {
        var denied = Authorize(roomId, request, sessions, rooms, out var session, out var token);
        if (denied is not null) return denied;
        var intent = await ReadIntentAsync(request, true);
        if (intent is null) return Error(400, "narrative_invalid_intent");
        return Project(await runtime.DeclareActionAsync(new DeclareNarrativeActionCommand(
            roomId, session!.PlayerId, intent.Revision, intent.CharacterId, intent.Text!)
        { SessionToken = token }));
    }

    private static async Task<IResult> GenerateAsync(Guid roomId, HttpRequest request,
        IPlayerSessionStore sessions, IRoomStore rooms, IAiNarrativeRuntimeOrchestrator runtime)
    {
        var denied = Authorize(roomId, request, sessions, rooms, out var session, out var token);
        if (denied is not null) return denied;
        var intent = await ReadIntentAsync(request, false);
        if (intent is null) return Error(400, "narrative_invalid_intent");
        var result = await runtime.GenerateAsync(
            new GenerateNarrativeCommand(roomId, session!.PlayerId, intent.Revision) { SessionToken = token },
            request.HttpContext.RequestAborted);
        return result.IsSuccess && result.Value is not null
            ? WireProjection(result.Value.Projection)
            : Failure(result.Error, result.CurrentGameRevision);
    }

    private static IResult? Authorize(Guid roomId, HttpRequest request, IPlayerSessionStore sessions,
        IRoomStore rooms, out PlayerSessionContext? session, out string? token)
    {
        session = null;
        token = null;
        var header = request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            return Error(401, "narrative_not_eligible");
        token = header[7..].Trim();
        if (string.IsNullOrWhiteSpace(token) || !sessions.TryGet(token, out session) || session is null)
            return Error(401, "narrative_not_eligible");
        if (session.RoomId != roomId) return Error(403, "narrative_not_eligible");
        if (!rooms.TryGet(roomId, out var room) || room is null || room.Status == RoomStatus.Closed)
            return Error(404, "narrative_not_eligible");
        var playerId = session.PlayerId;
        return room.Players.Any(player => player.PlayerId == playerId)
            ? null : Error(403, "narrative_not_eligible");
    }

    private static IResult Project(AiNarrativeRuntimeResult<AiNarrativeViewerProjection> result) =>
        result.IsSuccess && result.Value is not null
            ? WireProjection(result.Value)
            : Failure(result.Error, result.CurrentGameRevision);

    private static IResult WireProjection(AiNarrativeViewerProjection view)
    {
        if (view.GameRevision > MaxSafeInteger || view.History.Sequence > MaxSafeInteger)
            return Error(500, "narrative_failed");
        return Results.Ok(new
        {
            view.RoomId,
            view.GameRevision,
            view.History,
            Batch = new
            {
                view.Batch.State,
                BaseRevision = view.Batch.BaseRevision ?? view.GameRevision,
                view.Batch.DeclarationCount,
                view.Batch.HasSubmitted,
                view.Batch.CanSubmit,
                view.Batch.CanGenerate
            }
        });
    }

    private static IResult Failure(AiNarrativeRuntimeError? error, long? revision) =>
        error?.Code switch
        {
            AiNarrativeRuntimeErrorCode.InvalidRequest or AiNarrativeRuntimeErrorCode.InvalidCharacter
                or AiNarrativeRuntimeErrorCode.InvalidActionText or AiNarrativeRuntimeErrorCode.ActionTextTooLarge
                => Error(400, "narrative_invalid_intent"),
            AiNarrativeRuntimeErrorCode.NotMember or AiNarrativeRuntimeErrorCode.NotHost
                or AiNarrativeRuntimeErrorCode.CharacterNotOwned or AiNarrativeRuntimeErrorCode.CharacterNotEligible
                or AiNarrativeRuntimeErrorCode.CombatActive or AiNarrativeRuntimeErrorCode.InvalidGameState
                => Error(403, "narrative_not_eligible"),
            AiNarrativeRuntimeErrorCode.RoomNotFound or AiNarrativeRuntimeErrorCode.RoomClosed
                or AiNarrativeRuntimeErrorCode.GameNotFound => Error(404, "narrative_not_eligible"),
            AiNarrativeRuntimeErrorCode.StaleGameRevision or AiNarrativeRuntimeErrorCode.MembershipChanged
                => Error(409, "narrative_stale_revision", revision),
            AiNarrativeRuntimeErrorCode.DuplicateDeclaration => Error(409, "narrative_already_submitted"),
            AiNarrativeRuntimeErrorCode.BatchCapacityReached or AiNarrativeRuntimeErrorCode.EmptyBatch
                or AiNarrativeRuntimeErrorCode.GenerationInProgress => Error(409, "narrative_busy"),
            AiNarrativeRuntimeErrorCode.RoomCapacityReached or AiNarrativeRuntimeErrorCode.GlobalCapacityReached
                or AiNarrativeRuntimeErrorCode.ProviderUnavailable or AiNarrativeRuntimeErrorCode.ProviderTimeout
                or AiNarrativeRuntimeErrorCode.RequestCancelled => Error(503, "narrative_unavailable"),
            AiNarrativeRuntimeErrorCode.InvalidProposal or AiNarrativeRuntimeErrorCode.ContextRejected
                => Error(502, "narrative_rejected"),
            _ => Error(500, "narrative_failed")
        };

    private static IResult Error(int status, string code, long? revision = null) =>
        Results.Json(new
        {
            code,
            message = "Narrative operation could not be completed.",
            currentGameRevision = revision is > 0 and <= MaxSafeInteger ? revision : null
        }, statusCode: status);

    private sealed record Intent(long Revision, Guid CharacterId, string? Text);

    private static async Task<Intent?> ReadIntentAsync(HttpRequest request, bool declare)
    {
        if (!request.HasJsonContentType() || request.ContentLength is > MaxBodyBytes) return null;
        using var body = new MemoryStream();
        var buffer = new byte[4096];
        while (body.Length <= MaxBodyBytes)
        {
            var count = Math.Min(buffer.Length, MaxBodyBytes + 1 - (int)body.Length);
            var read = await request.Body.ReadAsync(buffer.AsMemory(0, count), request.HttpContext.RequestAborted);
            if (read == 0) break;
            body.Write(buffer, 0, read);
        }
        return body.Length > MaxBodyBytes ? null : ParseIntent(body.ToArray(), declare);
    }

    private static Intent? ParseIntent(byte[] data, bool declare)
    {
        try
        {
            using var doc = JsonDocument.Parse(data, new JsonDocumentOptions { MaxDepth = 4 });
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            long revision = 0;
            Guid character = Guid.Empty;
            string? action = null;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in doc.RootElement.EnumerateObject())
            {
                if (!seen.Add(property.Name)) return null;
                switch (property.Name)
                {
                    case "expectedGameRevision":
                        if (property.Value.ValueKind != JsonValueKind.Number ||
                            !property.Value.TryGetInt64(out revision) || revision <= 0 || revision > MaxSafeInteger)
                            return null;
                        break;
                    case "characterId" when declare:
                        if (property.Value.ValueKind != JsonValueKind.String ||
                            !property.Value.TryGetGuid(out character) || character == Guid.Empty) return null;
                        break;
                    case "actionText" when declare:
                        if (property.Value.ValueKind != JsonValueKind.String) return null;
                        action = property.Value.GetString();
                        break;
                    default: return null;
                }
            }
            if (revision <= 0 || seen.Count != (declare ? 3 : 1)) return null;
            return declare && (character == Guid.Empty || string.IsNullOrWhiteSpace(action))
                ? null : new Intent(revision, character, action);
        }
        catch (JsonException) { return null; }
        catch (InvalidOperationException) { return null; }
    }
}
