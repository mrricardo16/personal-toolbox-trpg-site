using Trpg.Multiplayer.Api.Characters;
using Trpg.Multiplayer.Api.Scenario;
using Trpg.Multiplayer.Api.Ai.Runtime;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using Trpg.Multiplayer.Api.Gameplay;
using Trpg.Multiplayer.Api.Realtime;
using Trpg.Multiplayer.Api.Rooms;

namespace Trpg.Multiplayer.Api;

public static class GameApi
{
    private const int MaxStartCombatRequestBytes = 16_384;
    private const int MaxInvestigationRequestBytes = 16_384;
    private static readonly JsonSerializerOptions CombatRequestJsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly JsonSerializerOptions StartCombatRequestJsonOptions = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };
    private static readonly JsonSerializerOptions InvestigationRequestJsonOptions = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        NumberHandling = JsonNumberHandling.Strict
    };

    public static void MapGameEndpoints(this WebApplication app)
    {
        app.MapPost("/api/rooms/{roomId:guid}/game/initialize", InitializeAsync);
        app.MapGet("/api/rooms/{roomId:guid}/game", GetProjectionAsync);
        app.MapPost("/api/rooms/{roomId:guid}/game/check", ResolveCheckAsync);
        app.MapPost("/api/rooms/{roomId:guid}/game/investigation/search", SearchInvestigationAsync);
        app.MapPost("/api/rooms/{roomId:guid}/game/investigation/travel", TravelInvestigationAsync);
        app.MapPost("/api/rooms/{roomId:guid}/game/combat/melee-attack", MeleeAttackAsync);
        app.MapPost("/api/rooms/{roomId:guid}/game/combat/respond", RespondAsync);
        app.MapPost("/api/rooms/{roomId:guid}/game/combat/pass", PassCombatAsync);
        app.MapGet("/api/rooms/{roomId:guid}/game/combat/encounters", GetCombatEncountersAsync);
        app.MapPost("/api/rooms/{roomId:guid}/game/combat/start", StartCombatAsync);
    }

    private static async Task<IResult> SearchInvestigationAsync(
        Guid roomId,
        HttpRequest httpRequest,
        IPlayerSessionStore sessions,
        IRoomStore rooms,
        RoomMutationDeliveryGate mutationGate,
        IInternalInvestigationCoordinator investigation,
        IGameRealtimeNotifier notifier,
        ILoggerFactory loggerFactory)
    {
        if (!TryGetSession(httpRequest, sessions, out var session))
        {
            return CombatIntentError(StatusCodes.Status401Unauthorized, "invalid_session");
        }

        var access = CheckMemberAccess(roomId, session!, rooms);
        if (access is not null)
        {
            return access;
        }

        if (!httpRequest.HasJsonContentType())
        {
            return CombatIntentError(StatusCodes.Status400BadRequest, "invalid_intent");
        }

        var request = await ReadBoundedInvestigationRequestAsync<SearchInvestigationRequest>(httpRequest);
        if (request is null
            || request.ExpectedGameRevision <= 0
            || request.CharacterId == Guid.Empty
            || string.IsNullOrWhiteSpace(request.ActionId)
            || request.ActionId.Length > 80
            || request.ActionId != request.ActionId.Trim())
        {
            return CombatIntentError(StatusCodes.Status400BadRequest, "invalid_intent");
        }

        return await mutationGate.RunAsync(roomId, async () =>
        {
            var rechecked = TryGetSession(httpRequest, sessions, out var currentSession)
                ? CheckMemberAccess(roomId, currentSession!, rooms)
                : CombatIntentError(StatusCodes.Status401Unauthorized, "invalid_session");
            if (rechecked is not null)
            {
                return rechecked;
            }

            InvestigationSearchResult result;
            try
            {
                result = await investigation.SearchAsync(new InvestigationSearchCommand(
                    roomId,
                    currentSession!.PlayerId,
                    request.ExpectedGameRevision,
                    request.CharacterId,
                    request.ActionId));
            }
            catch (InvestigationCommitInvariantException exception)
            {
                loggerFactory.CreateLogger(typeof(GameApi).FullName ?? nameof(GameApi)).LogError(
                    exception,
                    "Investigation search commit invariant failure. RoomId: {RoomId}",
                    roomId);
                return CombatIntentError(StatusCodes.Status500InternalServerError, "investigation_consistency_failure");
            }

            if (!result.IsSuccess)
            {
                return ToInvestigationError(result.Error!.Value, result.CurrentGameRevision, roomId, loggerFactory);
            }

            try
            {
                ReconcileNarrativeRevisionUnderGate(httpRequest, roomId);
                await notifier.PublishGameSnapshotAsync(roomId);
            }
            catch (Exception exception)
            {
                loggerFactory.CreateLogger(typeof(GameApi).FullName ?? nameof(GameApi)).LogError(
                    exception,
                    "Investigation search committed but publication failed. RoomId: {RoomId}, Revision: {Revision}",
                    roomId,
                    result.Snapshot!.Revision);
                return CombatIntentError(StatusCodes.Status503ServiceUnavailable, "investigation_publication_failed");
            }

            return Results.Ok(result.Snapshot);
        });
    }

    private static async Task<IResult> TravelInvestigationAsync(
        Guid roomId,
        HttpRequest httpRequest,
        IPlayerSessionStore sessions,
        IRoomStore rooms,
        RoomMutationDeliveryGate mutationGate,
        IInternalInvestigationCoordinator investigation,
        IGameRealtimeNotifier notifier,
        ILoggerFactory loggerFactory)
    {
        if (!TryGetSession(httpRequest, sessions, out var session))
        {
            return CombatIntentError(StatusCodes.Status401Unauthorized, "invalid_session");
        }

        var access = CheckMemberAccess(roomId, session!, rooms);
        if (access is not null)
        {
            return access;
        }

        if (!httpRequest.HasJsonContentType())
        {
            return CombatIntentError(StatusCodes.Status400BadRequest, "invalid_intent");
        }

        var request = await ReadBoundedInvestigationRequestAsync<TravelInvestigationRequest>(httpRequest);
        if (request is null
            || request.ExpectedGameRevision <= 0
            || request.CharacterId == Guid.Empty
            || string.IsNullOrWhiteSpace(request.ExitId)
            || request.ExitId.Length > 80
            || request.ExitId != request.ExitId.Trim())
        {
            return CombatIntentError(StatusCodes.Status400BadRequest, "invalid_intent");
        }

        return await mutationGate.RunAsync(roomId, async () =>
        {
            var rechecked = TryGetSession(httpRequest, sessions, out var currentSession)
                ? CheckMemberAccess(roomId, currentSession!, rooms)
                : CombatIntentError(StatusCodes.Status401Unauthorized, "invalid_session");
            if (rechecked is not null)
            {
                return rechecked;
            }

            InvestigationTravelResult result;
            try
            {
                result = await investigation.TravelAsync(new InvestigationTravelCommand(
                    roomId,
                    currentSession!.PlayerId,
                    request.ExpectedGameRevision,
                    request.CharacterId,
                    request.ExitId));
            }
            catch (InvestigationCommitInvariantException exception)
            {
                loggerFactory.CreateLogger(typeof(GameApi).FullName ?? nameof(GameApi)).LogError(
                    exception,
                    "Investigation travel commit invariant failure. RoomId: {RoomId}",
                    roomId);
                return CombatIntentError(StatusCodes.Status500InternalServerError, "investigation_consistency_failure");
            }

            if (!result.IsSuccess)
            {
                return ToInvestigationTravelError(result.Error!.Value, result.CurrentGameRevision, roomId, loggerFactory);
            }

            try
            {
                ReconcileNarrativeRevisionUnderGate(httpRequest, roomId);
                await notifier.PublishGameSnapshotAsync(roomId);
            }
            catch (Exception exception)
            {
                loggerFactory.CreateLogger(typeof(GameApi).FullName ?? nameof(GameApi)).LogError(
                    exception,
                    "Investigation travel committed but publication failed. RoomId: {RoomId}, Revision: {Revision}",
                    roomId,
                    result.Snapshot!.Revision);
                return CombatIntentError(StatusCodes.Status503ServiceUnavailable, "investigation_publication_failed");
            }

            return Results.Ok(result.Snapshot);
        });
    }

    private static IResult? CheckMemberAccess(Guid roomId, PlayerSessionContext session, IRoomStore rooms)
    {
        if (session.RoomId != roomId)
        {
            return CombatIntentError(StatusCodes.Status403Forbidden, "not_member");
        }

        if (!rooms.TryGet(roomId, out var room) || room is null)
        {
            return CombatIntentError(StatusCodes.Status404NotFound, "room_not_found");
        }

        if (room.Status == RoomStatus.Closed)
        {
            return CombatIntentError(StatusCodes.Status401Unauthorized, "invalid_session");
        }

        return room.Players.Any(player => player.PlayerId == session.PlayerId)
            ? null
            : CombatIntentError(StatusCodes.Status403Forbidden, "not_member");
    }

    private static IResult ToInvestigationError(
        InvestigationSearchErrorCode error,
        long? currentGameRevision,
        Guid roomId,
        ILoggerFactory loggerFactory)
    {
        if (error == InvestigationSearchErrorCode.ConsistencyFailure)
        {
            loggerFactory.CreateLogger(typeof(GameApi).FullName ?? nameof(GameApi)).LogError(
                "Investigation coordinator reported a consistency failure. RoomId: {RoomId}",
                roomId);
            return CombatIntentError(StatusCodes.Status500InternalServerError, "investigation_consistency_failure");
        }

        return error switch
        {
            InvestigationSearchErrorCode.InvalidIntent => CombatIntentError(StatusCodes.Status400BadRequest, "invalid_intent"),
            InvestigationSearchErrorCode.RoomNotFound => CombatIntentError(StatusCodes.Status404NotFound, "room_not_found"),
            InvestigationSearchErrorCode.RoomClosed => CombatIntentError(StatusCodes.Status401Unauthorized, "invalid_session"),
            InvestigationSearchErrorCode.NotMember => CombatIntentError(StatusCodes.Status403Forbidden, "not_member"),
            InvestigationSearchErrorCode.GameNotFound => CombatIntentError(StatusCodes.Status404NotFound, "game_not_found"),
            InvestigationSearchErrorCode.CharacterNotFound => CombatIntentError(StatusCodes.Status404NotFound, "character_not_found"),
            InvestigationSearchErrorCode.CharacterNotOwned => CombatIntentError(StatusCodes.Status403Forbidden, "character_not_owned"),
            InvestigationSearchErrorCode.StaleGameRevision => Results.Json(
                new CombatIntentErrorResponse("stale_game_revision", currentGameRevision),
                statusCode: StatusCodes.Status409Conflict),
            InvestigationSearchErrorCode.CombatActive => CombatIntentError(StatusCodes.Status409Conflict, "combat_active"),
            InvestigationSearchErrorCode.CharacterNotEligible => CombatIntentError(StatusCodes.Status409Conflict, "character_not_eligible"),
            InvestigationSearchErrorCode.AlreadyAttempted => CombatIntentError(StatusCodes.Status409Conflict, "investigation_already_attempted"),
            InvestigationSearchErrorCode.CapacityReached => CombatIntentError(StatusCodes.Status409Conflict, "investigation_capacity_reached"),
            _ => CombatIntentError(StatusCodes.Status500InternalServerError, "investigation_consistency_failure")
        };
    }

    private static IResult ToInvestigationTravelError(
        InvestigationTravelErrorCode error,
        long? currentGameRevision,
        Guid roomId,
        ILoggerFactory loggerFactory)
    {
        if (error == InvestigationTravelErrorCode.ConsistencyFailure)
        {
            loggerFactory.CreateLogger(typeof(GameApi).FullName ?? nameof(GameApi)).LogError(
                "Investigation coordinator reported a travel consistency failure. RoomId: {RoomId}",
                roomId);
            return CombatIntentError(StatusCodes.Status500InternalServerError, "investigation_consistency_failure");
        }

        return error switch
        {
            InvestigationTravelErrorCode.InvalidIntent => CombatIntentError(StatusCodes.Status400BadRequest, "invalid_intent"),
            InvestigationTravelErrorCode.RoomNotFound => CombatIntentError(StatusCodes.Status404NotFound, "room_not_found"),
            InvestigationTravelErrorCode.RoomClosed => CombatIntentError(StatusCodes.Status401Unauthorized, "invalid_session"),
            InvestigationTravelErrorCode.NotMember => CombatIntentError(StatusCodes.Status403Forbidden, "not_member"),
            InvestigationTravelErrorCode.GameNotFound => CombatIntentError(StatusCodes.Status404NotFound, "game_not_found"),
            InvestigationTravelErrorCode.CharacterNotFound => CombatIntentError(StatusCodes.Status404NotFound, "character_not_found"),
            InvestigationTravelErrorCode.CharacterNotOwned => CombatIntentError(StatusCodes.Status403Forbidden, "character_not_owned"),
            InvestigationTravelErrorCode.StaleGameRevision => Results.Json(
                new CombatIntentErrorResponse("stale_game_revision", currentGameRevision),
                statusCode: StatusCodes.Status409Conflict),
            InvestigationTravelErrorCode.CombatActive => CombatIntentError(StatusCodes.Status409Conflict, "combat_active"),
            InvestigationTravelErrorCode.CharacterNotEligible => CombatIntentError(StatusCodes.Status409Conflict, "character_not_eligible"),
            InvestigationTravelErrorCode.StateConflict => Results.Json(
                new CombatIntentErrorResponse("investigation_state_conflict", currentGameRevision),
                statusCode: StatusCodes.Status409Conflict),
            _ => CombatIntentError(StatusCodes.Status500InternalServerError, "investigation_consistency_failure")
        };
    }

    private static async Task<TRequest?> ReadBoundedInvestigationRequestAsync<TRequest>(HttpRequest request)
        where TRequest : class
    {
        if (request.ContentLength is > MaxInvestigationRequestBytes)
        {
            return null;
        }

        using var body = new MemoryStream();
        var buffer = new byte[4096];
        while (body.Length <= MaxInvestigationRequestBytes)
        {
            var remaining = MaxInvestigationRequestBytes + 1 - (int)body.Length;
            var read = await request.Body.ReadAsync(
                buffer.AsMemory(0, Math.Min(buffer.Length, remaining)),
                request.HttpContext.RequestAborted);
            if (read == 0)
            {
                break;
            }

            await body.WriteAsync(buffer.AsMemory(0, read), request.HttpContext.RequestAborted);
        }

        if (body.Length == 0 || body.Length > MaxInvestigationRequestBytes)
        {
            return null;
        }

        return ParseInvestigationRequest<TRequest>(body.GetBuffer().AsSpan(0, (int)body.Length));
    }

    private static TRequest? ParseInvestigationRequest<TRequest>(ReadOnlySpan<byte> span)
        where TRequest : class
    {
        try
        {
            if (HasDuplicateOrNonObjectJson(span))
            {
                return null;
            }

            return JsonSerializer.Deserialize<TRequest>(span, InvestigationRequestJsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool HasDuplicateOrNonObjectJson(ReadOnlySpan<byte> utf8Json)
    {
        var reader = new Utf8JsonReader(utf8Json, new JsonReaderOptions
        {
            AllowTrailingCommas = false,
            CommentHandling = JsonCommentHandling.Disallow
        });
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
        {
            return true;
        }

        var scopes = new Stack<HashSet<string>>();
        scopes.Push(new HashSet<string>(StringComparer.OrdinalIgnoreCase));
        while (reader.Read())
        {
            switch (reader.TokenType)
            {
                case JsonTokenType.StartObject:
                    scopes.Push(new HashSet<string>(StringComparer.OrdinalIgnoreCase));
                    break;
                case JsonTokenType.EndObject:
                    if (scopes.Count > 0)
                    {
                        scopes.Pop();
                    }

                    break;
                case JsonTokenType.PropertyName:
                    if (scopes.Count > 0 && !scopes.Peek().Add(reader.GetString() ?? string.Empty))
                    {
                        return true;
                    }

                    break;
            }
        }

        return false;
    }

    private static async Task<IResult> GetCombatEncountersAsync(
        Guid roomId,
        HttpRequest httpRequest,
        IPlayerSessionStore sessions,
        IRoomStore rooms,
        ICombatEncounterCatalog catalog,
        RoomMutationDeliveryGate mutationGate)
    {
        if (!TryGetSession(httpRequest, sessions, out var session))
        {
            return CombatIntentError(StatusCodes.Status401Unauthorized, "invalid_session");
        }

        var access = CheckHostAccess(roomId, session!, rooms);
        if (access is not null)
        {
            return access;
        }

        return await mutationGate.RunAsync(roomId, () =>
        {
            var rechecked = TryGetSession(httpRequest, sessions, out var currentSession)
                ? CheckHostAccess(roomId, currentSession!, rooms)
                : CombatIntentError(StatusCodes.Status401Unauthorized, "invalid_session");
            return Task.FromResult<IResult>(rechecked ?? Results.Ok(catalog.ListForHost()));
        });
    }

    private static async Task<IResult> StartCombatAsync(
        Guid roomId,
        HttpRequest httpRequest,
        IPlayerSessionStore sessions,
        IRoomStore rooms,
        RoomMutationDeliveryGate mutationGate,
        ICombatEncounterStartCoordinator starts)
    {
        if (!TryGetSession(httpRequest, sessions, out var session))
        {
            return CombatIntentError(StatusCodes.Status401Unauthorized, "invalid_session");
        }

        var access = CheckHostAccess(roomId, session!, rooms);
        if (access is not null)
        {
            return access;
        }

        if (!httpRequest.HasJsonContentType())
        {
            return CombatIntentError(StatusCodes.Status400BadRequest, "invalid_intent");
        }

        var request = await ReadBoundedStartCombatRequestAsync(httpRequest);
        if (request is null
            || request.ExpectedGameRevision <= 0
            || request.RequestId == Guid.Empty
            || string.IsNullOrWhiteSpace(request.EncounterId)
            || request.EncounterId.Length > 80
            || request.EncounterId != request.EncounterId.Trim()
            || request.CharacterIds is not { Count: > 0 and <= 16 }
            || request.CharacterIds.Any(id => id == Guid.Empty)
            || request.CharacterIds.Distinct().Count() != request.CharacterIds.Count)
        {
            return CombatIntentError(StatusCodes.Status400BadRequest, "invalid_intent");
        }

        return await mutationGate.RunAsync(roomId, async () =>
        {
            var rechecked = TryGetSession(httpRequest, sessions, out var currentSession)
                ? CheckHostAccess(roomId, currentSession!, rooms)
                : CombatIntentError(StatusCodes.Status401Unauthorized, "invalid_session");
            if (rechecked is not null)
            {
                return rechecked;
            }

            try
            {
                var result = await starts.StartAsync(roomId, currentSession!.PlayerId, request);
                return result.IsSuccess
                    ? Results.Ok(result.Snapshot)
                    : ToCombatStartError(roomId, httpRequest, result.Error!.Value, result.CurrentGameRevision);
            }
            catch (CommittedCombatTransitionException exception)
            {
                httpRequest.HttpContext.RequestServices
                    .GetRequiredService<ILoggerFactory>()
                    .CreateLogger(typeof(GameApi).FullName ?? nameof(GameApi))
                    .LogError(exception, "Combat Start committed but publication failed. RoomId: {RoomId}, Revision: {Revision}", roomId, exception.State.Revision);
                return CombatIntentError(StatusCodes.Status503ServiceUnavailable, "request_in_progress");
            }
            catch (CombatDamageCommitInvariantException exception)
            {
                return CombatStartInvariantError(roomId, httpRequest, exception);
            }
            catch (CombatDamageStateInvariantException exception)
            {
                return CombatStartInvariantError(roomId, httpRequest, exception);
            }
            catch (PlayerCombatIntentInvariantException exception)
            {
                return CombatStartInvariantError(roomId, httpRequest, exception);
            }
            catch (NpcCombatContinuationInvariantException exception)
            {
                return CombatStartInvariantError(roomId, httpRequest, exception);
            }
            finally
            {
                ReconcileNarrativeRevisionUnderGate(httpRequest, roomId);
            }
        });
    }

    private static IResult? CheckHostAccess(Guid roomId, PlayerSessionContext session, IRoomStore rooms)
    {
        if (session.RoomId != roomId)
        {
            return CombatIntentError(StatusCodes.Status403Forbidden, "not_member");
        }

        if (!rooms.TryGet(roomId, out var room) || room is null)
        {
            return CombatIntentError(StatusCodes.Status404NotFound, "room_not_found");
        }

        if (room.Status == RoomStatus.Closed)
        {
            return CombatIntentError(StatusCodes.Status401Unauthorized, "invalid_session");
        }

        if (!room.Players.Any(player => player.PlayerId == session.PlayerId))
        {
            return CombatIntentError(StatusCodes.Status403Forbidden, "not_member");
        }

        return room.HostPlayerId == session.PlayerId
            ? null
            : CombatIntentError(StatusCodes.Status403Forbidden, "not_host");
    }

    private static IResult CombatStartInvariantError(Guid roomId, HttpRequest request, Exception exception)
    {
        request.HttpContext.RequestServices
            .GetRequiredService<ILoggerFactory>()
            .CreateLogger(typeof(GameApi).FullName ?? nameof(GameApi))
            .LogError(exception, "Combat Start invariant failure. RoomId: {RoomId}", roomId);
        return CombatIntentError(StatusCodes.Status500InternalServerError, "combat_consistency_failure");
    }

    private static IResult ToCombatStartError(
        Guid roomId,
        HttpRequest request,
        CombatStartError error,
        long? currentGameRevision)
    {
        if (error == CombatStartError.CombatConsistencyFailure)
        {
            request.HttpContext.RequestServices
                .GetRequiredService<ILoggerFactory>()
                .CreateLogger(typeof(GameApi).FullName ?? nameof(GameApi))
                .LogError("Combat Start coordinator reported a terminal consistency failure. RoomId: {RoomId}", roomId);
            return CombatIntentError(StatusCodes.Status500InternalServerError, "combat_consistency_failure");
        }

        return error switch
        {
            CombatStartError.InvalidIntent => CombatIntentError(StatusCodes.Status400BadRequest, "invalid_intent"),
            CombatStartError.RoomNotFound => CombatIntentError(StatusCodes.Status404NotFound, "room_not_found"),
            CombatStartError.RoomClosed => CombatIntentError(StatusCodes.Status401Unauthorized, "invalid_session"),
            CombatStartError.NotMember => CombatIntentError(StatusCodes.Status403Forbidden, "not_member"),
            CombatStartError.NotHost => CombatIntentError(StatusCodes.Status403Forbidden, "not_host"),
            CombatStartError.GameNotFound => CombatIntentError(StatusCodes.Status404NotFound, "game_not_found"),
            CombatStartError.EncounterNotFound => CombatIntentError(StatusCodes.Status404NotFound, "encounter_not_found"),
            CombatStartError.StaleGameRevision => Results.Json(
                new CombatIntentErrorResponse("stale_game_revision", currentGameRevision),
                statusCode: StatusCodes.Status409Conflict),
            CombatStartError.CombatAlreadyActive => CombatIntentError(StatusCodes.Status409Conflict, "combat_already_active"),
            CombatStartError.InvalidRoster => CombatIntentError(StatusCodes.Status409Conflict, "invalid_roster"),
            CombatStartError.RequestIdConflict => CombatIntentError(StatusCodes.Status409Conflict, "request_id_conflict"),
            CombatStartError.RequestInProgress => CombatIntentError(StatusCodes.Status503ServiceUnavailable, "request_in_progress"),
            CombatStartError.RequestRecoveryExpired => CombatIntentError(StatusCodes.Status410Gone, "request_recovery_expired"),
            CombatStartError.RequestStoreFull => CombatIntentError(StatusCodes.Status503ServiceUnavailable, "request_store_full"),
            _ => CombatIntentError(StatusCodes.Status500InternalServerError, "combat_consistency_failure")
        };
    }

    private static async Task<IResult> MeleeAttackAsync(
        Guid roomId,
        HttpRequest httpRequest,
        IPlayerSessionStore sessions,
        RoomMutationDeliveryGate mutationGate,
        IPlayerCombatIntentCoordinator intents,
        ILoggerFactory loggerFactory)
    {
        if (!TryGetSession(httpRequest, sessions, out var session))
        {
            return CombatIntentError(StatusCodes.Status401Unauthorized, "invalid_session");
        }

        if (session!.RoomId != roomId)
        {
            return CombatIntentError(StatusCodes.Status403Forbidden, "not_member");
        }

        if (!httpRequest.HasJsonContentType())
        {
            return CombatIntentError(StatusCodes.Status400BadRequest, "invalid_intent");
        }

        var request = await ReadCombatRequestAsync<MeleeAttackRequest>(httpRequest);
        if (request is null
            || request.ExpectedGameRevision <= 0
            || request.ActorCharacterId == Guid.Empty
            || string.IsNullOrWhiteSpace(request.TargetParticipantId))
        {
            return CombatIntentError(StatusCodes.Status400BadRequest, "invalid_intent");
        }

        return await RunCombatIntentWithNarrativeAsync(
            roomId,
            httpRequest,
            mutationGate,
            loggerFactory,
            () => intents.MeleeAttackAsync(new PlayerMeleeAttackIntent(
                roomId,
                session.PlayerId,
                request.ExpectedGameRevision,
                request.ActorCharacterId,
                request.TargetParticipantId.Trim())));
    }

    private static async Task<IResult> RespondAsync(
        Guid roomId,
        HttpRequest httpRequest,
        IPlayerSessionStore sessions,
        RoomMutationDeliveryGate mutationGate,
        IPlayerCombatIntentCoordinator intents,
        ILoggerFactory loggerFactory)
    {
        if (!TryGetSession(httpRequest, sessions, out var session))
        {
            return CombatIntentError(StatusCodes.Status401Unauthorized, "invalid_session");
        }

        if (session!.RoomId != roomId)
        {
            return CombatIntentError(StatusCodes.Status403Forbidden, "not_member");
        }

        if (!httpRequest.HasJsonContentType())
        {
            return CombatIntentError(StatusCodes.Status400BadRequest, "invalid_intent");
        }

        var request = await ReadCombatRequestAsync<CombatRespondRequest>(httpRequest);
        if (request is null
            || request.ExpectedGameRevision <= 0
            || string.IsNullOrWhiteSpace(request.ExchangeId))
        {
            return CombatIntentError(StatusCodes.Status400BadRequest, "invalid_intent");
        }

        if (!TryParseCombatResponse(request.Response, out var response))
        {
            return CombatIntentError(StatusCodes.Status400BadRequest, "invalid_response");
        }

        return await RunCombatIntentWithNarrativeAsync(
            roomId,
            httpRequest,
            mutationGate,
            loggerFactory,
            () => intents.RespondAsync(new PlayerRespondIntent(
                roomId,
                session.PlayerId,
                request.ExpectedGameRevision,
                request.ExchangeId.Trim(),
                response)));
    }

    private static async Task<IResult> PassCombatAsync(
        Guid roomId,
        HttpRequest httpRequest,
        IPlayerSessionStore sessions,
        RoomMutationDeliveryGate mutationGate,
        IPlayerCombatIntentCoordinator intents,
        ILoggerFactory loggerFactory)
    {
        if (!TryGetSession(httpRequest, sessions, out var session))
        {
            return CombatIntentError(StatusCodes.Status401Unauthorized, "invalid_session");
        }

        if (session!.RoomId != roomId)
        {
            return CombatIntentError(StatusCodes.Status403Forbidden, "not_member");
        }

        if (!httpRequest.HasJsonContentType())
        {
            return CombatIntentError(StatusCodes.Status400BadRequest, "invalid_intent");
        }

        var request = await ReadCombatRequestAsync<CombatPassRequest>(httpRequest);
        if (request is null || request.ExpectedGameRevision <= 0 || request.ActorCharacterId == Guid.Empty)
        {
            return CombatIntentError(StatusCodes.Status400BadRequest, "invalid_intent");
        }

        return await RunCombatIntentWithNarrativeAsync(
            roomId,
            httpRequest,
            mutationGate,
            loggerFactory,
            () => intents.PassAsync(new PlayerPassIntent(
                roomId,
                session.PlayerId,
                request.ExpectedGameRevision,
                request.ActorCharacterId)));
    }

    private static Task<IResult> RunCombatIntentWithNarrativeAsync(
        Guid roomId,
        HttpRequest httpRequest,
        RoomMutationDeliveryGate mutationGate,
        ILoggerFactory loggerFactory,
        Func<Task<PlayerCombatIntentResult>> invokeIntent) =>
        RunCombatIntentAsync(roomId, mutationGate, loggerFactory, async () =>
        {
            try
            {
                return await invokeIntent();
            }
            finally
            {
                ReconcileNarrativeRevisionUnderGate(httpRequest, roomId);
            }
        });

    private static async Task<IResult> RunCombatIntentAsync(
        Guid roomId,
        RoomMutationDeliveryGate mutationGate,
        ILoggerFactory loggerFactory,
        Func<Task<PlayerCombatIntentResult>> invokeIntent)
    {
        return await mutationGate.RunAsync(roomId, async () =>
        {
            try
            {
                var result = await invokeIntent();
                return result.IsSuccess
                    ? Results.Ok(result.Snapshot)
                    : ToCombatIntentError(result.Error!, roomId, loggerFactory);
            }
            catch (CombatDamageCommitInvariantException exception)
            {
                return CombatInvariantError(roomId, loggerFactory, exception);
            }
            catch (CombatDamageStateInvariantException exception)
            {
                return CombatInvariantError(roomId, loggerFactory, exception);
            }
            catch (PlayerCombatIntentInvariantException exception)
            {
                return CombatInvariantError(roomId, loggerFactory, exception);
            }
            catch (NpcCombatContinuationInvariantException exception)
            {
                return CombatInvariantError(roomId, loggerFactory, exception);
            }
        });
    }

    private static void ReconcileNarrativeRevisionUnderGate(HttpRequest request, Guid roomId)
    {
        var services = request.HttpContext.RequestServices;
        if (services.GetRequiredService<IGameStateStore>().TryGet(roomId, out var state) && state is not null)
        {
            services.GetRequiredService<AiNarrativeRuntimeOrchestrator>()
                .HandleGameRevisionChangedUnderGate(roomId, state.Revision);
        }
    }

    private static IResult CombatInvariantError(
        Guid roomId,
        ILoggerFactory loggerFactory,
        Exception exception)
    {
        loggerFactory.CreateLogger(typeof(GameApi).FullName ?? nameof(GameApi)).LogError(
            exception,
            "Combat intent invariant failure. RoomId: {RoomId}",
            roomId);
        return CombatIntentError(
            StatusCodes.Status500InternalServerError,
            "combat_consistency_failure");
    }

    private static async Task<T?> ReadCombatRequestAsync<T>(
        HttpRequest request,
        JsonSerializerOptions? jsonOptions = null)
        where T : class
    {
        try
        {
            return await JsonSerializer.DeserializeAsync<T>(
                request.Body,
                jsonOptions ?? CombatRequestJsonOptions,
                request.HttpContext.RequestAborted);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static async Task<StartCombatRequest?> ReadBoundedStartCombatRequestAsync(HttpRequest request)
    {
        if (request.ContentLength is > MaxStartCombatRequestBytes)
        {
            return null;
        }

        using var body = new MemoryStream();
        var buffer = new byte[4096];
        while (body.Length <= MaxStartCombatRequestBytes)
        {
            var remaining = MaxStartCombatRequestBytes + 1 - (int)body.Length;
            var read = await request.Body.ReadAsync(
                buffer.AsMemory(0, Math.Min(buffer.Length, remaining)),
                request.HttpContext.RequestAborted);
            if (read == 0)
            {
                break;
            }

            await body.WriteAsync(buffer.AsMemory(0, read), request.HttpContext.RequestAborted);
        }

        if (body.Length > MaxStartCombatRequestBytes)
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<StartCombatRequest>(
                body.GetBuffer().AsSpan(0, (int)body.Length),
                StartCombatRequestJsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static IResult CombatIntentError(int statusCode, string code) => Results.Json(
        new CombatIntentErrorResponse(code),
        statusCode: statusCode);

    private static async Task<IResult> InitializeAsync(
        Guid roomId,
        InitializeGameRequest? request,
        HttpRequest httpRequest,
        IPlayerSessionStore sessions,
        IGameCoordinator games,
        RoomMutationDeliveryGate mutationGate,
        IGameRealtimeNotifier notifier)
    {
        if (request is null || request.Characters is null)
        {
            return Results.BadRequest();
        }

        if (!TryGetSession(httpRequest, sessions, out var session))
        {
            return Results.Unauthorized();
        }

        if (session!.RoomId != roomId)
        {
            return Results.StatusCode((int)HttpStatusCode.Forbidden);
        }

        return await mutationGate.RunAsync(roomId, async () =>
        {
            if (httpRequest.HttpContext.RequestServices.GetRequiredService<RoomCharacterSheetStore>().HasAny(roomId))
            {
                return Results.Conflict();
            }

            var result = await games.InitializeAsync(new InitializeGameCommand(
                roomId,
                session.PlayerId,
                request.Characters
                    .Select(character => new InitializeCharacterCommand(
                        character.PlayerId,
                        character.Name ?? string.Empty,
                        character.CheckValues ?? new Dictionary<string, int>(),
                        character.Health is null
                            ? null
                            : new CharacterHealthSetup(character.Health.CurrentHp, character.Health.MaxHp, character.Health.Con)))
                    .ToArray())
            {
                PinnedScenario = httpRequest.HttpContext.RequestServices.GetRequiredService<RoomScenarioCatalog>().GetPinned(roomId)
            });
            if (!result.IsSuccess)
            {
                return ToError(result.Error!.Code);
            }

            var projection = await games.GetProjectionAsync(roomId, session.PlayerId);
            if (!projection.IsSuccess)
            {
                return ToError(projection.Error!.Code);
            }

            ReconcileNarrativeRevisionUnderGate(httpRequest, roomId);
            await notifier.PublishGameSnapshotAsync(roomId);
            return Results.Created($"/api/rooms/{roomId}/game", projection.Value);
        });
    }

    private static async Task<IResult> GetProjectionAsync(
        Guid roomId,
        HttpRequest httpRequest,
        IPlayerSessionStore sessions,
        IGameCoordinator games,
        RoomMutationDeliveryGate mutationGate)
    {
        if (!TryGetSession(httpRequest, sessions, out var session))
        {
            return Results.Unauthorized();
        }

        if (session!.RoomId != roomId)
        {
            return Results.StatusCode((int)HttpStatusCode.Forbidden);
        }

        return await mutationGate.RunAsync(roomId, async () =>
        {
            var result = await games.GetProjectionAsync(roomId, session.PlayerId);
            return result.IsSuccess ? Results.Ok(result.Value) : ToError(result.Error!.Code);
        });
    }

    private static async Task<IResult> ResolveCheckAsync(
        Guid roomId,
        ResolveCheckRequest? request,
        HttpRequest httpRequest,
        IPlayerSessionStore sessions,
        IGameCoordinator games,
        RoomMutationDeliveryGate mutationGate,
        IGameRealtimeNotifier notifier)
    {
        if (request is null || request.CharacterId == Guid.Empty || string.IsNullOrWhiteSpace(request.CheckKey))
        {
            return Results.BadRequest();
        }

        if (!TryGetSession(httpRequest, sessions, out var session))
        {
            return Results.Unauthorized();
        }

        if (session!.RoomId != roomId)
        {
            return Results.StatusCode((int)HttpStatusCode.Forbidden);
        }

        return await mutationGate.RunAsync(roomId, async () =>
        {
            var result = await games.ResolveCheckAsync(new ResolveCheckCommand(
                roomId,
                session.PlayerId,
                request.CharacterId,
                request.CheckKey.Trim(),
                string.IsNullOrWhiteSpace(request.Difficulty) ? "regular" : request.Difficulty.Trim(),
                request.BonusDice,
                request.PenaltyDice));
            if (!result.IsSuccess)
            {
                return ToError(result.Error!.Code);
            }

            var check = result.Value!.Snapshot.LastCheck!;
            ReconcileNarrativeRevisionUnderGate(httpRequest, roomId);
            await notifier.PublishGameSnapshotAsync(roomId);
            await notifier.PublishCheckResolvedAsync(
                roomId,
                new CheckResolvedEvent(
                    roomId,
                    check.CheckId,
                    check.PlayerId,
                    check.CharacterId,
                    check.CheckKey,
                    check.GameRevision));
            return Results.Ok(result.Value);
        });
    }

    private static bool TryGetSession(HttpRequest request, IPlayerSessionStore sessions, out PlayerSessionContext? session)
    {
        session = null;
        const string bearerPrefix = "Bearer ";
        var authorization = request.Headers.Authorization.ToString();
        if (!authorization.StartsWith(bearerPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var token = authorization[bearerPrefix.Length..].Trim();
        return !string.IsNullOrWhiteSpace(token) && sessions.TryGet(token, out session);
    }

    private static bool TryParseCombatResponse(string? value, out CombatResponse response)
    {
        response = value switch
        {
            "dodge" => CombatResponse.Dodge,
            "fight_back" => CombatResponse.FightBack,
            _ => default
        };
        return value is "dodge" or "fight_back";
    }

    private static IResult ToCombatIntentError(
        PlayerCombatIntentError error,
        Guid roomId,
        ILoggerFactory loggerFactory)
    {
        var (statusCode, wireCode) = error.Code switch
        {
            PlayerCombatIntentErrorCode.InvalidIntent => (StatusCodes.Status400BadRequest, "invalid_intent"),
            PlayerCombatIntentErrorCode.InvalidResponse => (StatusCodes.Status400BadRequest, "invalid_response"),
            PlayerCombatIntentErrorCode.InvalidSession => (StatusCodes.Status401Unauthorized, "invalid_session"),
            PlayerCombatIntentErrorCode.NotMember => (StatusCodes.Status403Forbidden, "not_member"),
            PlayerCombatIntentErrorCode.ActorNotOwned => (StatusCodes.Status403Forbidden, "actor_not_owned"),
            PlayerCombatIntentErrorCode.DefenderNotOwned => (StatusCodes.Status403Forbidden, "defender_not_owned"),
            PlayerCombatIntentErrorCode.RoomNotFound => (StatusCodes.Status404NotFound, "room_not_found"),
            PlayerCombatIntentErrorCode.GameNotFound => (StatusCodes.Status404NotFound, "game_not_found"),
            PlayerCombatIntentErrorCode.StaleGameRevision => (StatusCodes.Status409Conflict, "stale_game_revision"),
            PlayerCombatIntentErrorCode.CombatInactive => (StatusCodes.Status409Conflict, "combat_inactive"),
            PlayerCombatIntentErrorCode.NotCurrentActor => (StatusCodes.Status409Conflict, "not_current_actor"),
            PlayerCombatIntentErrorCode.TargetNotEligible => (StatusCodes.Status409Conflict, "target_not_eligible"),
            PlayerCombatIntentErrorCode.ExchangeNotPending => (StatusCodes.Status409Conflict, "exchange_not_pending"),
            PlayerCombatIntentErrorCode.ProgressionBlocked => (StatusCodes.Status409Conflict, "progression_blocked"),
            PlayerCombatIntentErrorCode.CombatConsistencyFailure => (StatusCodes.Status500InternalServerError, "combat_consistency_failure"),
            _ => (StatusCodes.Status500InternalServerError, "combat_consistency_failure")
        };

        if (statusCode == StatusCodes.Status500InternalServerError)
        {
            loggerFactory.CreateLogger(typeof(GameApi).FullName ?? nameof(GameApi)).LogError(
                "Combat intent coordinator reported a consistency failure. RoomId: {RoomId}",
                roomId);
            return CombatIntentError(statusCode, wireCode);
        }

        return Results.Json(
            new CombatIntentErrorResponse(wireCode, error.CurrentGameRevision),
            statusCode: statusCode);
    }

    private static IResult ToError(GameErrorCode code) => code switch
    {
        GameErrorCode.RoomNotFound or GameErrorCode.GameNotFound or GameErrorCode.CharacterNotFound => Results.NotFound(),
        GameErrorCode.RoomClosed or GameErrorCode.AlreadyInitialized => Results.Conflict(),
        GameErrorCode.NotMember or GameErrorCode.NotHost or GameErrorCode.CharacterNotOwned => Results.StatusCode((int)HttpStatusCode.Forbidden),
        GameErrorCode.InvalidRoster or GameErrorCode.UnknownPlayer or GameErrorCode.DuplicateCharacterOwnership or GameErrorCode.InvalidCheckKey or GameErrorCode.InvalidCheckRequest or GameErrorCode.InvalidHealthSetup => Results.BadRequest(),
        GameErrorCode.StateConflict => Results.Conflict(),
        _ => Results.StatusCode((int)HttpStatusCode.InternalServerError)
    };
}

public sealed class InitializeGameRequest
{
    public IReadOnlyList<InitializeCharacterRequest>? Characters { get; init; }
}

public sealed class InitializeCharacterRequest
{
    public Guid PlayerId { get; init; }

    public string? Name { get; init; }

    public Dictionary<string, int>? CheckValues { get; init; }

    public InitializeCharacterHealthRequest? Health { get; init; }
}

public sealed class InitializeCharacterHealthRequest
{
    public int CurrentHp { get; init; }

    public int MaxHp { get; init; }

    public int Con { get; init; }
}

public sealed class ResolveCheckRequest
{
    public Guid CharacterId { get; init; }

    public string? CheckKey { get; init; }

    public string? Difficulty { get; init; }

    public int BonusDice { get; init; }

    public int PenaltyDice { get; init; }
}

public sealed record MeleeAttackRequest(
    long ExpectedGameRevision,
    Guid ActorCharacterId,
    string? TargetParticipantId);

public sealed record CombatRespondRequest(
    long ExpectedGameRevision,
    string? ExchangeId,
    string? Response);

public sealed record CombatPassRequest(
    long ExpectedGameRevision,
    Guid ActorCharacterId);

public sealed record SearchInvestigationRequest(
    long ExpectedGameRevision,
    Guid CharacterId,
    string? ActionId);

public sealed record TravelInvestigationRequest(
    long ExpectedGameRevision,
    Guid CharacterId,
    string? ExitId);

public sealed record CombatIntentErrorResponse(
    string Code,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? CurrentGameRevision = null);
