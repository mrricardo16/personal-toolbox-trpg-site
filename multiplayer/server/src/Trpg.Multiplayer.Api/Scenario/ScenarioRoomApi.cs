using System.Text.Json;
using Trpg.Multiplayer.Api.Gameplay;
using Trpg.Multiplayer.Api.Rooms;

namespace Trpg.Multiplayer.Api.Scenario;

/// <summary>Maintains a bounded lobby catalog for each room. Built-in packages are shared immutable definitions.</summary>
internal sealed class RoomScenarioCatalog
{
    private const int MaxRoomCatalogs = 64;
    private const int MaxPackagesPerRoom = 8;
    private readonly object sync = new();
    private readonly Dictionary<Guid, InMemoryScenarioCatalogStore> catalogs = [];
    private readonly ScenarioPackage builtIn = BuiltInExampleScenario.LoadValidatedPackage(DateTimeOffset.UnixEpoch);
    private readonly InMemoryScenarioCatalogStore builtInCatalog;

    public RoomScenarioCatalog()
    {
        builtInCatalog = CreateCatalog();
    }

    internal IScenarioManagementService View(Guid roomId)
    {
        lock (sync)
        {
            return new ScenarioManagementService(catalogs.GetValueOrDefault(roomId) ?? builtInCatalog);
        }
    }

    // The caller holds the room mutation gate. A rejected request does not allocate a room catalog.
    internal ScenarioCatalogResult<T> Mutate<T>(
        Guid roomId, Func<IScenarioManagementService, ScenarioCatalogResult<T>> operation)
    {
        InMemoryScenarioCatalogStore? existing;
        lock (sync)
        {
            catalogs.TryGetValue(roomId, out existing);
        }

        var catalog = existing ?? CreateCatalog();
        var result = operation(new ScenarioManagementService(catalog));
        if (existing is not null || !result.IsSuccess)
        {
            return result;
        }

        lock (sync)
        {
            if (catalogs.Count >= MaxRoomCatalogs)
            {
                return ScenarioCatalogResult<T>.Failure(ScenarioCatalogErrorCode.CatalogCapacityReached);
            }

            catalogs.Add(roomId, catalog);
        }

        return result;
    }

    internal bool TryRestorePinned(Guid roomId, ScenarioPackage package)
    {
        lock (sync)
        {
            if (catalogs.ContainsKey(roomId) || catalogs.Count >= MaxRoomCatalogs)
            {
                return false;
            }

            var catalog = CreateCatalog();
            if (!catalog.Register(package).IsSuccess || !catalog.PinToRoom(roomId, package.Ref).IsSuccess)
            {
                return false;
            }

            catalogs.Add(roomId, catalog);
            return true;
        }
    }

    internal ScenarioPackage? GetPinned(Guid roomId)
    {
        lock (sync)
        {
            return catalogs.TryGetValue(roomId, out var catalog) && catalog.TryGetPinnedForRoom(roomId, out var package)
                ? package : null;
        }
    }

    internal void RemoveRoom(Guid roomId)
    {
        lock (sync)
        {
            if (catalogs.Remove(roomId, out var catalog))
            {
                catalog.ReleaseRoomPin(roomId);
            }
        }
    }

    private InMemoryScenarioCatalogStore CreateCatalog()
    {
        var catalog = new InMemoryScenarioCatalogStore(maxTotalPackages: MaxPackagesPerRoom, maxPinnedRooms: 1);
        if (!catalog.Register(builtIn).IsSuccess)
        {
            throw new InvalidOperationException("Could not register the built-in scenario.");
        }

        return catalog;
    }
}

internal static class ScenarioRoomApi
{
    private const int MaxPinBytes = 1024;

    internal static void MapScenarioRoomEndpoints(this WebApplication app)
    {
        var scenarios = app.MapGroup("/api/rooms/{roomId:guid}/scenarios");
        scenarios.MapGet("", ListAsync);
        scenarios.MapPost("/preview", PreviewAsync);
        scenarios.MapPost("/import", ImportAsync);
        scenarios.MapPost("/pin", PinAsync);
    }

    private static Task<IResult> ListAsync(Guid roomId, HttpRequest request, IPlayerSessionStore sessions,
        IRoomStore rooms, RoomMutationDeliveryGate gate, RoomScenarioCatalog catalogs) =>
        gate.RunAsync(roomId, () =>
        {
            var denied = Authorize(roomId, request, sessions, rooms, hostRequired: false, out var caller);
            if (denied is not null)
            {
                return Task.FromResult(denied);
            }

            var catalog = catalogs.View(roomId);
            return Task.FromResult<IResult>(Results.Ok(new
            {
                catalog = catalog.ListCatalog(caller!).Value,
                pinned = catalog.GetPinnedSummary(caller!).Value
            }));
        });

    private static Task<IResult> PreviewAsync(Guid roomId, HttpRequest request, IPlayerSessionStore sessions,
        IRoomStore rooms, RoomMutationDeliveryGate gate, RoomScenarioCatalog catalogs) =>
        RunHostCommandAsync(roomId, request, sessions, rooms, gate, ScenarioLimits.MaxImportBytes,
            (caller, body) => ToResult(catalogs.View(roomId).PreviewImport(caller, body)));

    private static Task<IResult> ImportAsync(Guid roomId, HttpRequest request, IPlayerSessionStore sessions,
        IRoomStore rooms, RoomMutationDeliveryGate gate, RoomScenarioCatalog catalogs) =>
        RunHostCommandAsync(roomId, request, sessions, rooms, gate, ScenarioLimits.MaxImportBytes,
            (caller, body) => ToResult(catalogs.Mutate(roomId, catalog => catalog.Import(caller, body))));

    private static Task<IResult> PinAsync(Guid roomId, HttpRequest request, IPlayerSessionStore sessions,
        IRoomStore rooms, RoomMutationDeliveryGate gate, RoomScenarioCatalog catalogs, IGameStateStore games) =>
        RunHostCommandAsync(roomId, request, sessions, rooms, gate, MaxPinBytes, (caller, body) =>
        {
            var reference = ParsePin(body);
            if (reference is null)
            {
                return Error(400, "invalid_scenario_ref");
            }

            if (games.Exists(roomId) && catalogs.GetPinned(roomId)?.Ref != reference)
            {
                return Error(409, "scenario_selection_closed");
            }

            return ToResult(catalogs.Mutate(roomId, catalog => catalog.PinToRoom(caller, reference)));
        });

    private static async Task<IResult> RunHostCommandAsync(Guid roomId, HttpRequest request,
        IPlayerSessionStore sessions, IRoomStore rooms, RoomMutationDeliveryGate gate, int maxBytes,
        Func<ScenarioCallerContext, ReadOnlyMemory<byte>, IResult> operation)
    {
        var denied = Authorize(roomId, request, sessions, rooms, hostRequired: true, out _);
        if (denied is not null)
        {
            return denied;
        }

        if (!request.HasJsonContentType())
        {
            return Error(400, "malformed_json");
        }

        var bytes = await ReadBoundedBodyAsync(request, maxBytes);
        if (bytes is null)
        {
            return Error(413, "payload_too_large");
        }

        return await gate.RunAsync(roomId, () =>
        {
            var rechecked = Authorize(roomId, request, sessions, rooms, hostRequired: true, out var caller);
            return Task.FromResult(rechecked ?? operation(caller!, bytes));
        });
    }

    private static IResult? Authorize(Guid roomId, HttpRequest request, IPlayerSessionStore sessions,
        IRoomStore rooms, bool hostRequired, out ScenarioCallerContext? caller)
    {
        caller = null;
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

        if (!rooms.TryGet(roomId, out var room) || room is null || room.Status == RoomStatus.Closed)
        {
            return Error(404, "room_not_found");
        }

        if (!room.Players.Any(player => player.PlayerId == session.PlayerId))
        {
            return Error(403, "unauthorized");
        }

        var isHost = session.IsHost && room.HostPlayerId == session.PlayerId;
        if (hostRequired && !isHost)
        {
            return Error(403, "host_required");
        }

        caller = isHost
            ? ScenarioCallerContext.ForHost(roomId, session.PlayerId)
            : ScenarioCallerContext.ForMember(roomId, session.PlayerId);
        return null;
    }

    private static async Task<byte[]?> ReadBoundedBodyAsync(HttpRequest request, int maxBytes)
    {
        if (request.ContentLength > maxBytes)
        {
            return null;
        }

        using var body = new MemoryStream();
        var buffer = new byte[4096];
        while (body.Length <= maxBytes)
        {
            var count = Math.Min(buffer.Length, maxBytes + 1 - (int)body.Length);
            var read = await request.Body.ReadAsync(buffer.AsMemory(0, count), request.HttpContext.RequestAborted);
            if (read == 0)
            {
                return body.ToArray();
            }

            body.Write(buffer, 0, read);
        }

        return null;
    }

    private static ScenarioRef? ParsePin(ReadOnlyMemory<byte> bytes)
    {
        try
        {
            using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 2 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in root.EnumerateObject())
            {
                if (!keys.Add(property.Name) || property.Name is not ("scenarioId" or "version" or "contentSha256"))
                {
                    return null;
                }
            }

            if (keys.Count != 3
                || root.GetProperty("scenarioId").ValueKind != JsonValueKind.String
                || root.GetProperty("contentSha256").ValueKind != JsonValueKind.String
                || root.GetProperty("version").ValueKind != JsonValueKind.Number
                || !root.GetProperty("version").TryGetInt32(out var version))
            {
                return null;
            }

            var reference = new ScenarioRef(root.GetProperty("scenarioId").GetString()!, version,
                root.GetProperty("contentSha256").GetString()!);
            return ScenarioRef.IsValid(reference) ? reference : null;
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    private static IResult ToResult<T>(ScenarioCatalogResult<T> result)
    {
        if (result.IsSuccess)
        {
            return Results.Ok(result.Value);
        }

        return result.Error!.Code switch
        {
            ScenarioCatalogErrorCode.Unauthorized => Error(401, "unauthorized"),
            ScenarioCatalogErrorCode.HostRequired => Error(403, "host_required"),
            ScenarioCatalogErrorCode.ScenarioNotFound => Error(404, "scenario_not_found"),
            ScenarioCatalogErrorCode.VersionConflict => Error(409, "version_conflict"),
            ScenarioCatalogErrorCode.ContentHashMismatch => Error(409, "content_hash_mismatch"),
            ScenarioCatalogErrorCode.RoomAlreadyPinned => Error(409, "room_already_pinned"),
            ScenarioCatalogErrorCode.CatalogCapacityReached => Error(409, "catalog_capacity_reached"),
            ScenarioCatalogErrorCode.InvalidScenarioRef => Error(400, "invalid_scenario_ref"),
            _ => Error(400, result.Error.ValidationError?.Code switch
            {
                ScenarioValidationErrorCode.MalformedJson or ScenarioValidationErrorCode.InvalidUtf8 => "malformed_json",
                ScenarioValidationErrorCode.DuplicateProperty => "duplicate_property",
                ScenarioValidationErrorCode.UnknownProperty => "unknown_property",
                ScenarioValidationErrorCode.UnreachableScene => "unreachable_scene",
                ScenarioValidationErrorCode.NonTerminalDeadEnd => "non_terminal_dead_end",
                ScenarioValidationErrorCode.FailForwardPathMissing => "fail_forward_path_missing",
                _ => "validation_failed"
            })
        };
    }

    private static IResult Error(int status, string code) => Results.Json(new { code }, statusCode: status);
}
