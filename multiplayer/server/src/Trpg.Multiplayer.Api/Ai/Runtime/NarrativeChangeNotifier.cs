using Microsoft.AspNetCore.SignalR;
using Trpg.Multiplayer.Api.Realtime;
using Trpg.Multiplayer.Api.Rooms;

namespace Trpg.Multiplayer.Api.Ai.Runtime;

internal sealed class NarrativeChangeNotifier(
    IHubContext<RoomHub> hub,
    IRoomStore rooms,
    IPlayerConnectionRegistry connections)
{
    internal Task PublishAsync(Guid roomId)
    {
        if (!rooms.TryGet(roomId, out var room) || room is null || room.Status == RoomStatus.Closed)
        {
            return Task.CompletedTask;
        }

        var members = room.Players.Select(player => player.PlayerId).ToHashSet();
        var ids = connections.GetRoomConnections(roomId)
            .Where(connection => connection.RoomId == roomId && members.Contains(connection.PlayerId))
            .Select(connection => connection.ConnectionId).Distinct(StringComparer.Ordinal).ToArray();
        return ids.Length == 0
            ? Task.CompletedTask
            : hub.Clients.Clients(ids).SendAsync("NarrativeChanged", new { roomId });
    }
}
