using System.Text.Json;
using System.Text.Json.Serialization;
using Trpg.Multiplayer.Api.Ai.Runtime;
using Trpg.Multiplayer.Api.Gameplay;
using Trpg.Multiplayer.Api.Realtime;
using Trpg.Multiplayer.Api.Rooms;
using Trpg.Multiplayer.Api.Scenario;

namespace Trpg.Multiplayer.Api.Characters;

internal sealed class RoomCharacterSheetStore
{
    private const int MaxRooms = 512;
    private readonly object sync = new();
    private readonly Dictionary<Guid, Dictionary<Guid, ValidatedCharacterSheetV1>> sheets = [];

    internal CharacterOperationResult<ValidatedCharacterSheetV1>? Submit(
        CharacterCreationContext context, CharacterSheetDraftV1 draft, ICoc7CharacterCreationService service)
    {
        lock (sync)
        {
            if (!sheets.TryGetValue(context.RoomId, out var roomSheets) && sheets.Count >= MaxRooms)
            {
                return null;
            }

            if (roomSheets is not null && roomSheets.Count >= 16 && !roomSheets.ContainsKey(context.OwnerPlayerId))
            {
                return null;
            }

            var result = service.ValidateAndBuild(context, draft);
            if (result.IsSuccess)
            {
                if (roomSheets is null)
                {
                    roomSheets = [];
                    sheets.Add(context.RoomId, roomSheets);
                }

                roomSheets[context.OwnerPlayerId] = result.Value!;
            }

            return result;
        }
    }

    internal ValidatedCharacterSheetV1[] ForMembers(RoomSession room)
    {
        lock (sync)
        {
            if (!sheets.TryGetValue(room.RoomId, out var roomSheets))
            {
                return [];
            }

            return room.Players.Where(p => roomSheets.ContainsKey(p.PlayerId))
                .Select(p => roomSheets[p.PlayerId]).ToArray();
        }
    }

    internal bool TryRestoreRoom(Guid roomId, IReadOnlyList<ValidatedCharacterSheetV1> restored)
    {
        lock (sync)
        {
            if (restored.Count == 0)
            {
                return !sheets.ContainsKey(roomId);
            }

            return sheets.Count < MaxRooms
                && sheets.TryAdd(roomId, restored.ToDictionary(sheet => sheet.OwnerPlayerId));
        }
    }

    internal bool HasAny(Guid roomId)
    {
        lock (sync)
        {
            return sheets.TryGetValue(roomId, out var roomSheets) && roomSheets.Count > 0;
        }
    }

    internal void RemoveMember(Guid roomId, Guid playerId)
    {
        lock (sync)
        {
            if (sheets.TryGetValue(roomId, out var roomSheets))
            {
                roomSheets.Remove(playerId);
                if (roomSheets.Count == 0)
                {
                    sheets.Remove(roomId);
                }
            }
        }
    }

    internal void RemoveRoom(Guid roomId)
    {
        lock (sync)
        {
            sheets.Remove(roomId);
        }
    }
}

internal static class CharacterRoomApi
{
    private const int MaxBodyBytes = 65536;
    private static readonly JsonSerializerOptions DraftJsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        NumberHandling = JsonNumberHandling.Strict,
        MaxDepth = 16
    };

    internal static void MapCharacterRoomEndpoints(this WebApplication app)
    {
        app.MapGet("/api/rooms/{roomId:guid}/game/characters", GetAsync);
        app.MapPost("/api/rooms/{roomId:guid}/game/characters/roll-coc5", RollCoc5Async);
        app.MapPost("/api/rooms/{roomId:guid}/game/characters/roll-luck", RollLuckAsync);
        app.MapPost("/api/rooms/{roomId:guid}/game/characters/submit", SubmitAsync);
        app.MapPost("/api/rooms/{roomId:guid}/game/initialize-from-sheets", InitializeAsync);
    }

    private static Task<IResult> GetAsync(Guid roomId, HttpRequest request,
        IPlayerSessionStore sessions, IRoomStore rooms, RoomMutationDeliveryGate gate, RoomCharacterSheetStore store) =>
        gate.RunAsync(roomId, () =>
        {
            var denied = Authorize(roomId, request, sessions, rooms, out var session, out var room);
            if (denied is not null)
            {
                return Task.FromResult(denied);
            }

            var sheets = store.ForMembers(room!);
            return Task.FromResult(Results.Ok(new
            {
                roomId,
                preparedPlayerIds = sheets.Select(sheet => sheet.OwnerPlayerId).ToArray(),
                ownSheet = sheets.SingleOrDefault(sheet => sheet.OwnerPlayerId == session!.PlayerId)
            }));
        });

    private static Task<IResult> RollCoc5Async(Guid roomId, HttpRequest request,
        IPlayerSessionStore sessions, IRoomStore rooms, IGameStateStore games,
        RoomMutationDeliveryGate gate, ICoc7RollTicketService tickets) =>
        RollAsync(roomId, request, sessions, rooms, games, gate, tickets.IssueCoc5RollSet);

    private static Task<IResult> RollLuckAsync(Guid roomId, HttpRequest request,
        IPlayerSessionStore sessions, IRoomStore rooms, IGameStateStore games,
        RoomMutationDeliveryGate gate, ICoc7RollTicketService tickets) =>
        RollAsync(roomId, request, sessions, rooms, games, gate, tickets.IssueLuckRoll);

    private static Task<IResult> RollAsync<T>(Guid roomId, HttpRequest request,
        IPlayerSessionStore sessions, IRoomStore rooms, IGameStateStore games,
        RoomMutationDeliveryGate gate, Func<CharacterCreationContext, CharacterOperationResult<T>> issue) =>
        gate.RunAsync(roomId, () =>
        {
            var denied = Authorize(roomId, request, sessions, rooms, out var session, out _);
            if (denied is not null)
            {
                return Task.FromResult(denied);
            }

            if (games.Exists(roomId))
            {
                return Task.FromResult(Error(409, "character_creation_closed"));
            }

            var result = issue(new CharacterCreationContext(roomId, session!.PlayerId));
            return Task.FromResult(result.IsSuccess ? Results.Ok(result.Value) : Error(409, "character_roll_unavailable"));
        });

    private static async Task<IResult> SubmitAsync(Guid roomId, HttpRequest request,
        IPlayerSessionStore sessions, IRoomStore rooms, IGameStateStore games,
        RoomMutationDeliveryGate gate, RoomCharacterSheetStore store, ICoc7CharacterCreationService creation)
    {
        var denied = Authorize(roomId, request, sessions, rooms, out _, out _);
        if (denied is not null)
        {
            return denied;
        }

        var draft = await ReadDraftAsync(request);
        if (draft is null)
        {
            return InvalidDraft();
        }

        return await gate.RunAsync(roomId, () =>
        {
            var rechecked = Authorize(roomId, request, sessions, rooms, out var session, out _);
            if (rechecked is not null)
            {
                return Task.FromResult(rechecked);
            }

            if (games.Exists(roomId))
            {
                return Task.FromResult(Error(409, "character_creation_closed"));
            }

            var result = store.Submit(new CharacterCreationContext(roomId, session!.PlayerId), draft, creation);
            if (result is null)
            {
                return Task.FromResult(Error(503, "character_capacity_reached"));
            }

            return Task.FromResult(result.IsSuccess
                ? Results.Ok(new { ok = true, sheet = result.Value })
                : Results.Json(new
                {
                    ok = false,
                    errors = result.Errors.Select(e => new
                    {
                        code = e.Code.ToString(),
                        e.Message,
                        e.Field
                    }).ToArray()
                }, statusCode: 400));
        });
    }

    private static Task<IResult> InitializeAsync(Guid roomId, HttpRequest request,
        IPlayerSessionStore sessions, IRoomStore rooms, IGameCoordinator games, IGameStateStore gameStates,
        RoomMutationDeliveryGate gate, RoomCharacterSheetStore store, IGameRealtimeNotifier notifier, RoomScenarioCatalog scenarios) =>
        gate.RunAsync(roomId, async () =>
        {
            var denied = Authorize(roomId, request, sessions, rooms, out var session, out var room);
            if (denied is not null)
            {
                return denied;
            }

            if (room!.HostPlayerId != session!.PlayerId || !session.IsHost)
            {
                return Error(403, "character_not_host");
            }

            if (gameStates.Exists(roomId))
            {
                return Error(409, "character_creation_closed");
            }

            var sheets = store.ForMembers(room);
            if (sheets.Length != room.Players.Count || sheets.Length == 0)
            {
                return Error(409, "character_sheets_missing");
            }

            var result = await games.InitializeAsync(new InitializeGameCommand(
                roomId, session.PlayerId, sheets.Select(CharacterRuntimeMapper.ToInitializeCharacterCommand).ToArray())
            {
                PinnedScenario = scenarios.GetPinned(roomId)
            });
            if (!result.IsSuccess)
            {
                return Error(409, "character_initialize_rejected");
            }

            var projection = await games.GetProjectionAsync(roomId, session.PlayerId);
            if (!projection.IsSuccess)
            {
                return Error(503, "character_initialize_unconfirmed");
            }

            try
            {
                request.HttpContext.RequestServices.GetRequiredService<AiNarrativeRuntimeOrchestrator>()
                    .HandleGameRevisionChangedUnderGate(roomId, projection.Value!.Revision);
                await notifier.PublishGameSnapshotAsync(roomId);
            }
            catch
            {
                return Error(503, "character_initialize_unconfirmed");
            }

            return Results.Created($"/api/rooms/{roomId}/game", projection.Value);
        });

    private static IResult? Authorize(Guid roomId, HttpRequest request, IPlayerSessionStore sessions,
        IRoomStore rooms, out PlayerSessionContext? session, out RoomSession? room)
    {
        session = null;
        room = null;
        var header = request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
            || !sessions.TryGet(header[7..].Trim(), out session) || session is null)
        {
            return Error(401, "invalid_session");
        }

        if (session.RoomId != roomId)
        {
            return Error(403, "character_not_member");
        }

        if (!rooms.TryGet(roomId, out room) || room is null || room.Status == RoomStatus.Closed)
        {
            return Error(404, "room_not_found");
        }

        var playerId = session.PlayerId;
        return room.Players.Any(p => p.PlayerId == playerId) ? null : Error(403, "character_not_member");
    }

    private static IResult Error(int status, string code) => Results.Json(new { code }, statusCode: status);
    private static IResult InvalidDraft() => Results.Json(new
    {
        ok = false,
        errors = new[] { new { code = "invalid_draft", message = "角色卡请求格式无效。", field = (string?)null } }
    }, statusCode: 400);

    private static async Task<CharacterSheetDraftV1?> ReadDraftAsync(HttpRequest request)
    {
        if (!request.HasJsonContentType() || request.ContentLength is > MaxBodyBytes)
        {
            return null;
        }

        using var body = new MemoryStream();
        var buffer = new byte[4096];
        while (body.Length <= MaxBodyBytes)
        {
            var count = Math.Min(buffer.Length, MaxBodyBytes + 1 - (int)body.Length);
            var read = await request.Body.ReadAsync(buffer.AsMemory(0, count), request.HttpContext.RequestAborted);
            if (read == 0)
            {
                break;
            }

            body.Write(buffer, 0, read);
        }

        return body.Length > MaxBodyBytes ? null : ParseDraft(body.ToArray());
    }

    private static CharacterSheetDraftV1? ParseDraft(byte[] bytes)
    {
        try
        {
            using var doc = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 16 });
            var root = doc.RootElement;
            if (!ExactKeys(root, ["schemaVersion", "system", "profile", "creationMethod", "attributes",
                    "luck", "occupationId", "occupationFormulaId", "occupationChoices", "allocations"],
                    ["coc5Selection", "luckTicketId"])
                || !ExactKeys(root.GetProperty("profile"), ["name", "age", "background"], [])
                || !ExactKeys(root.GetProperty("attributes"), ["str", "con", "siz", "dex", "app", "int", "pow", "edu"], []))
            {
                return null;
            }

            var choices = root.GetProperty("occupationChoices");
            var allocations = root.GetProperty("allocations");
            if (choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() > 16
                || choices.EnumerateArray().Any(c => c.ValueKind != JsonValueKind.String)
                || allocations.ValueKind != JsonValueKind.Array || allocations.GetArrayLength() > 64
                || allocations.EnumerateArray().Any(a => !ExactKeys(a, ["skillId", "occupationPoints", "interestPoints"], [])))
            {
                return null;
            }

            if (root.TryGetProperty("coc5Selection", out var selection) && selection.ValueKind != JsonValueKind.Null
                && !ExactKeys(selection, ["ticketId", "candidateIndex"], ["luckTicketId"]))
            {
                return null;
            }

            return root.Deserialize<CharacterSheetDraftV1>(DraftJsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private static bool ExactKeys(JsonElement value, string[] required, string[] optional)
    {
        if (value.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in value.EnumerateObject())
        {
            if (!keys.Add(property.Name) || (!required.Contains(property.Name) && !optional.Contains(property.Name)))
            {
                return false;
            }
        }

        return required.All(keys.Contains);
    }
}
