using System.Globalization;
using Trpg.Multiplayer.Api.Rooms;

namespace Trpg.Multiplayer.Api.Persistence;

internal static class CampaignCheckpointApi
{
    internal static void MapCampaignCheckpointEndpoints(this WebApplication app)
    {
        const string path = "/api/rooms/{roomId:guid}/checkpoint";
        app.MapGet(path, GetAsync);
        app.MapPost(path, SaveAsync);
        app.MapPost("/api/campaigns/{campaignId:guid}/resume", ResumeAsync);
    }

    private static Task<IResult> ResumeAsync(Guid campaignId, MemberResumeRequest? body, HttpContext context,
        RoomMutationDeliveryGate gate, CampaignResumeRuntime runtime)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (campaignId == Guid.Empty || !MemberRecoveryProofs.TryReadIdentity(body?.RecoveryProof, out var roomId, out var playerId))
        {
            return Task.FromResult(Error(401, CheckpointErrorCodes.RecoveryProofRejected));
        }

        if (context.RequestServices.GetService<ICampaignCheckpointRepository>() is not { } repository)
        {
            return Task.FromResult(Error(503, CheckpointErrorCodes.StorageUnavailable));
        }

        return gate.RunAsync<IResult>(roomId, async () =>
        {
            var result = await runtime.ResumeUnderGateAsync(campaignId, roomId, playerId, body!.RecoveryProof!,
                repository, context.RequestAborted);
            if (result.IsSuccess)
            {
                return Results.Json(result.Value);
            }

            var status = result.Error switch
            {
                CheckpointErrorCode.RecoveryProofRejected => 401,
                CheckpointErrorCode.RoomAlreadyActive or CheckpointErrorCode.HostMustResume
                    or CheckpointErrorCode.StaleCheckpointRevision or CheckpointErrorCode.UnsupportedCombatState
                    or CheckpointErrorCode.UnsupportedRuntimeState => 409,
                _ => 503
            };
            return Error(status, result.ErrorCode!, result.CurrentCheckpointRevision);
        });
    }

    internal sealed class MemberResumeRequest
    {
        public string? RecoveryProof { get; init; }
    }

    private static Task<IResult> GetAsync(Guid roomId, HttpRequest request, RoomMutationDeliveryGate gate,
        IRoomStore rooms, IPlayerSessionStore sessions, CampaignCheckpointRuntime runtime)
    {
        if (Authorize(roomId, request, rooms, sessions, out _) is { } denied)
        {
            return Task.FromResult(denied);
        }

        request.HttpContext.Response.Headers.CacheControl = "no-store";
        return gate.RunAsync(roomId, () =>
        {
            var rechecked = Authorize(roomId, request, rooms, sessions, out _);
            var enabled = request.HttpContext.RequestServices.GetService<ICampaignCheckpointRepository>() is not null;
            var summary = rechecked is null && enabled ? runtime.GetSummaryUnderGate(roomId) : null;
            return Task.FromResult(rechecked ?? Results.Json(new { enabled, checkpoint = summary }));
        });
    }

    private static Task<IResult> SaveAsync(Guid roomId, HttpRequest request, RoomMutationDeliveryGate gate,
        IRoomStore rooms, IPlayerSessionStore sessions, CampaignCheckpointRuntime runtime)
    {
        if (Authorize(roomId, request, rooms, sessions, out _) is { } denied)
        {
            return Task.FromResult(denied);
        }

        request.HttpContext.Response.Headers.CacheControl = "no-store";
        return gate.RunAsync<IResult>(roomId, async () =>
        {
            var rechecked = Authorize(roomId, request, rooms, sessions, out var room);
            if (rechecked is not null)
            {
                return rechecked;
            }

            if (request.HttpContext.RequestServices.GetService<ICampaignCheckpointRepository>() is not { } repository)
            {
                return Error(503, CheckpointErrorCodes.StorageUnavailable);
            }

            var values = request.Query["expectedCheckpointRevision"];
            if (request.Query.Count != 1 || values.Count != 1
                || !long.TryParse(values[0], NumberStyles.None, CultureInfo.InvariantCulture, out var expectedRevision)
                || request.HttpContext.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpRequestBodyDetectionFeature>()
                    ?.CanHaveBody == true)
            {
                return Error(400, CheckpointErrorCodes.InvalidRequest);
            }

            var result = await runtime.SaveUnderGateAsync(room!, repository, expectedRevision, request.HttpContext.RequestAborted);
            if (result.IsSuccess)
            {
                return Results.Json(result.Value);
            }

            var status = result.Error switch
            {
                CheckpointErrorCode.StaleCheckpointRevision or CheckpointErrorCode.AlreadyExists
                    or CheckpointErrorCode.UnsupportedCombatState or CheckpointErrorCode.UnsupportedRuntimeState => 409,
                CheckpointErrorCode.PayloadTooLarge => 413,
                CheckpointErrorCode.InvalidRequest => 400,
                _ => 503
            };
            return Error(status, result.ErrorCode!, result.CurrentCheckpointRevision);
        });
    }

    private static IResult? Authorize(Guid roomId, HttpRequest request, IRoomStore rooms,
        IPlayerSessionStore sessions, out RoomSession? room)
    {
        room = null;
        var header = request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
            || !sessions.TryGet(header[7..].Trim(), out var session) || session is null)
        {
            return Error(401, "unauthorized");
        }

        if (session.RoomId != roomId)
        {
            return Error(403, "unauthorized");
        }

        if (!rooms.TryGet(roomId, out room) || room is null || room.Status == RoomStatus.Closed)
        {
            return Error(404, "room_not_found");
        }

        return room.HostPlayerId == session.PlayerId && room.Players.Any(p => p.PlayerId == session.PlayerId && p.IsHost)
            ? null
            : Error(403, "unauthorized");
    }

    private static IResult Error(int status, string code, long? currentCheckpointRevision = null) =>
        Results.Json(new { code, currentCheckpointRevision }, statusCode: status);
}
