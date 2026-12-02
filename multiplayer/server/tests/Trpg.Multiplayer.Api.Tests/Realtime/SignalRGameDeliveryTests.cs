using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using System.Collections.Concurrent;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Trpg.Multiplayer.Api.Gameplay;
using Trpg.Multiplayer.Api.Realtime;
using Trpg.Multiplayer.Api.Rooms;
using Xunit;

namespace Trpg.Multiplayer.Api.Tests.Realtime;

public sealed class SignalRGameDeliveryTests(WebApplicationFactory<Program> factory)
    : IClassFixture<WebApplicationFactory<Program>>, IAsyncLifetime
{
    private static readonly TimeSpan EventTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan IsolationTimeout = TimeSpan.FromSeconds(1);
    private readonly List<HubConnection> connections = [];

    [Fact]
    public async Task Investigation_OwnerPrivateClueParityAcrossHttpLiveSignalRAndReconnectWithNoCheckResolvedBroadcast()
    {
        using var app = CreateDeterministicFactory([20], []);
        var room = await CreateRoomAsync("Host", 4, app);
        var memberA = await JoinRoomAsync(room.InviteCode, "MemberA", app);
        var memberB = await JoinRoomAsync(room.InviteCode, "MemberB", app);
        var stats = new Dictionary<string, int>
        {
            ["spotHidden"] = 60,
            ["dex"] = 60,
            ["fighting_brawl"] = 50,
            ["dodge"] = 30,
            ["str"] = 55,
            ["siz"] = 55
        };
        using var initResponse = await PostAuthorizedAsync(
            $"/api/rooms/{room.RoomId}/game/initialize",
            room.PlayerSessionToken,
            new
            {
                characters = new[]
                {
                    new { playerId = memberA.PlayerId, name = "Investigator A", checkValues = stats, health = new { currentHp = 12, maxHp = 12, con = 60 } },
                    new { playerId = memberB.PlayerId, name = "Investigator B", checkValues = stats, health = new { currentHp = 12, maxHp = 12, con = 60 } }
                }
            },
            app);
        Assert.Equal(HttpStatusCode.Created, initResponse.StatusCode);
        var initialized = Assert.IsType<GameSnapshot>(await initResponse.Content.ReadFromJsonAsync<GameSnapshot>());
        var charAId = initialized.Characters.Single(character => character.OwnerPlayerId == memberA.PlayerId).CharacterId;
        var charBId = initialized.Characters.Single(character => character.OwnerPlayerId == memberB.PlayerId).CharacterId;

        var checkResolvedEvents = new ConcurrentQueue<CheckResolvedEvent>();

        HubConnection BuildConnection(TaskCompletionSource<GameSnapshot> targetRev2)
        {
            var connection = new HubConnectionBuilder()
                .WithUrl(new Uri(app.Server.BaseAddress, "/hubs/room"), options =>
                {
                    options.Transports = HttpTransportType.LongPolling;
                    options.HttpMessageHandlerFactory = _ => app.Server.CreateHandler();
                })
                .Build();
            connections.Add(connection);
            connection.On<GameSnapshot>("GameSnapshot", snapshot =>
            {
                if (snapshot.Revision == 2)
                {
                    targetRev2.TrySetResult(snapshot);
                }
            });
            connection.On<CheckResolvedEvent>("CheckResolved", evt => checkResolvedEvents.Enqueue(evt));
            return connection;
        }

        var ownerLiveRev2 = NewCompletion<GameSnapshot>();
        var memberBLiveRev2 = NewCompletion<GameSnapshot>();
        var hostLiveRev2 = NewCompletion<GameSnapshot>();

        var ownerConn = BuildConnection(ownerLiveRev2);
        var memberBConn = BuildConnection(memberBLiveRev2);
        var hostConn = BuildConnection(hostLiveRev2);

        await ownerConn.StartAsync();
        await ownerConn.InvokeAsync<RoomSnapshot>("AttachSession", memberA.PlayerSessionToken);
        await memberBConn.StartAsync();
        await memberBConn.InvokeAsync<RoomSnapshot>("AttachSession", memberB.PlayerSessionToken);
        await hostConn.StartAsync();
        await hostConn.InvokeAsync<RoomSnapshot>("AttachSession", room.PlayerSessionToken);

        using var searchResponse = await PostAuthorizedAsync(
            $"/api/rooms/{room.RoomId}/game/investigation/search",
            memberA.PlayerSessionToken,
            new { expectedGameRevision = 1, characterId = charAId, actionId = "search-desk" },
            app);
        Assert.Equal(HttpStatusCode.OK, searchResponse.StatusCode);
        var httpOwnerSnapshot = Assert.IsType<GameSnapshot>(await searchResponse.Content.ReadFromJsonAsync<GameSnapshot>());

        var liveOwnerSnapshot = await ownerLiveRev2.Task.WaitAsync(EventTimeout);
        var liveMemberBSnapshot = await memberBLiveRev2.Task.WaitAsync(EventTimeout);
        var liveHostSnapshot = await hostLiveRev2.Task.WaitAsync(EventTimeout);

        // No CheckResolved semantic broadcast for private investigation!
        await Task.Delay(150);
        Assert.Empty(checkResolvedEvents);

        // Verify owner HTTP and live SignalR snapshots match and contain private clue.
        var webOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        Assert.Equal(2, httpOwnerSnapshot.Revision);
        Assert.Null(httpOwnerSnapshot.LastCheck);
        Assert.NotNull(httpOwnerSnapshot.Investigation);
        Assert.Empty(httpOwnerSnapshot.Investigation!.AvailableActions);
        var ownerClue = Assert.Single(httpOwnerSnapshot.Investigation.DiscoveredClues);
        Assert.Equal("shipping-note", ownerClue.ClueId);
        Assert.Equal(httpOwnerSnapshot.Investigation.LastAttempt!.CheckId, ownerClue.SourceCheckId);
        Assert.Equal(
            JsonSerializer.Serialize(httpOwnerSnapshot, webOptions),
            JsonSerializer.Serialize(liveOwnerSnapshot, webOptions));

        // Verify MemberB and non-owner Host stay isolated.
        Assert.NotNull(liveMemberBSnapshot.Investigation);
        var memberBAction = Assert.Single(liveMemberBSnapshot.Investigation!.AvailableActions);
        Assert.Equal(charBId, memberBAction.CharacterId);
        Assert.Null(liveMemberBSnapshot.Investigation.LastAttempt);
        Assert.Empty(liveMemberBSnapshot.Investigation.DiscoveredClues);
        var memberBJson = JsonSerializer.Serialize(liveMemberBSnapshot, webOptions);
        Assert.DoesNotContain("shipping-note", memberBJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("late-night delivery", memberBJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(System.Text.RegularExpressions.Regex.Unescape(System.Text.Json.JsonSerializer.Serialize("深夜送货").Trim('"')), System.Text.RegularExpressions.Regex.Unescape(memberBJson), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(ownerClue.SourceCheckId.ToString(), memberBJson, StringComparison.OrdinalIgnoreCase);

        Assert.Null(liveHostSnapshot.Investigation);
        var hostJson = JsonSerializer.Serialize(liveHostSnapshot, webOptions);
        Assert.DoesNotContain("shipping-note", hostJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("late-night delivery", hostJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(System.Text.RegularExpressions.Regex.Unescape(System.Text.Json.JsonSerializer.Serialize("深夜送货").Trim('"')), System.Text.RegularExpressions.Regex.Unescape(hostJson), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(ownerClue.SourceCheckId.ToString(), hostJson, StringComparison.OrdinalIgnoreCase);

        // Verify HTTP GET parity and reconnect AttachSession parity without extra dice or publications.
        var tracker = app.Services.GetRequiredService<CommitTrackingGameRealtimeNotifier>();
        var dice = (SequenceDiceRoller)app.Services.GetRequiredService<IDiceRoller>();
        var publicationsAfterSearch = tracker.GetPublishedRevisions().ToArray();
        Assert.Equal(1, dice.PercentileCalls);

        async Task<GameSnapshot> GetSnapshotAsync(string token)
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"/api/rooms/{room.RoomId}/game");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var res = await app.CreateClient().SendAsync(req);
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            return Assert.IsType<GameSnapshot>(await res.Content.ReadFromJsonAsync<GameSnapshot>());
        }

        var getOwner = await GetSnapshotAsync(memberA.PlayerSessionToken);
        var getMemberB = await GetSnapshotAsync(memberB.PlayerSessionToken);
        var getHost = await GetSnapshotAsync(room.PlayerSessionToken);
        Assert.Equal(JsonSerializer.Serialize(httpOwnerSnapshot, webOptions), JsonSerializer.Serialize(getOwner, webOptions));
        Assert.Equal(JsonSerializer.Serialize(liveMemberBSnapshot, webOptions), JsonSerializer.Serialize(getMemberB, webOptions));
        Assert.Equal(JsonSerializer.Serialize(liveHostSnapshot, webOptions), JsonSerializer.Serialize(getHost, webOptions));

        var ownerAttachRev2 = NewCompletion<GameSnapshot>();
        var hostAttachRev2 = NewCompletion<GameSnapshot>();
        var ownerReconnect = BuildConnection(ownerAttachRev2);
        var hostReconnect = BuildConnection(hostAttachRev2);
        await ownerReconnect.StartAsync();
        await ownerReconnect.InvokeAsync<RoomSnapshot>("AttachSession", memberA.PlayerSessionToken);
        await hostReconnect.StartAsync();
        await hostReconnect.InvokeAsync<RoomSnapshot>("AttachSession", room.PlayerSessionToken);
        var reattachedOwner = await ownerAttachRev2.Task.WaitAsync(EventTimeout);
        var reattachedHost = await hostAttachRev2.Task.WaitAsync(EventTimeout);
        Assert.Equal(JsonSerializer.Serialize(httpOwnerSnapshot, webOptions), JsonSerializer.Serialize(reattachedOwner, webOptions));
        Assert.Equal(JsonSerializer.Serialize(liveHostSnapshot, webOptions), JsonSerializer.Serialize(reattachedHost, webOptions));

        // Stale retry and current-revision duplicate retry cause zero extra dice or publications.
        using var staleRetry = await PostAuthorizedAsync(
            $"/api/rooms/{room.RoomId}/game/investigation/search",
            memberA.PlayerSessionToken,
            new { expectedGameRevision = 1, characterId = charAId, actionId = "search-desk" },
            app);
        Assert.Equal(HttpStatusCode.Conflict, staleRetry.StatusCode);
        using var dupRetry = await PostAuthorizedAsync(
            $"/api/rooms/{room.RoomId}/game/investigation/search",
            memberA.PlayerSessionToken,
            new { expectedGameRevision = 2, characterId = charAId, actionId = "search-desk" },
            app);
        Assert.Equal(HttpStatusCode.Conflict, dupRetry.StatusCode);

        Assert.Equal(1, dice.PercentileCalls);
        Assert.Equal(publicationsAfterSearch, tracker.GetPublishedRevisions());
        Assert.Empty(checkResolvedEvents);
    }

    [Fact]
    public async Task Investigation_CrossSceneTravelAndSecondSearch_ParityAcrossHttpLiveSignalRGetAndReconnectWithNoCheckResolvedOrExtraDice()
    {
        using var app = CreateDeterministicFactory([20, 15], []);
        var room = await CreateRoomAsync("Host", 4, app);
        var memberA = await JoinRoomAsync(room.InviteCode, "MemberA", app);
        var memberB = await JoinRoomAsync(room.InviteCode, "MemberB", app);
        var stats = new Dictionary<string, int>
        {
            ["spotHidden"] = 60,
            ["dex"] = 60,
            ["fighting_brawl"] = 50,
            ["dodge"] = 30,
            ["str"] = 55,
            ["siz"] = 55
        };
        using var initResponse = await PostAuthorizedAsync(
            $"/api/rooms/{room.RoomId}/game/initialize",
            room.PlayerSessionToken,
            new
            {
                characters = new[]
                {
                    new { playerId = memberA.PlayerId, name = "Investigator A", checkValues = stats, health = new { currentHp = 12, maxHp = 12, con = 60 } },
                    new { playerId = memberB.PlayerId, name = "Investigator B", checkValues = stats, health = new { currentHp = 12, maxHp = 12, con = 60 } }
                }
            },
            app);
        Assert.Equal(HttpStatusCode.Created, initResponse.StatusCode);
        var initialized = Assert.IsType<GameSnapshot>(await initResponse.Content.ReadFromJsonAsync<GameSnapshot>());
        var charAId = initialized.Characters.Single(character => character.OwnerPlayerId == memberA.PlayerId).CharacterId;
        var charBId = initialized.Characters.Single(character => character.OwnerPlayerId == memberB.PlayerId).CharacterId;

        var checkResolvedEvents = new ConcurrentQueue<CheckResolvedEvent>();
        var ownerByRev = new ConcurrentDictionary<long, TaskCompletionSource<GameSnapshot>>();
        var memberBByRev = new ConcurrentDictionary<long, TaskCompletionSource<GameSnapshot>>();
        var hostByRev = new ConcurrentDictionary<long, TaskCompletionSource<GameSnapshot>>();

        TaskCompletionSource<GameSnapshot> Waiter(ConcurrentDictionary<long, TaskCompletionSource<GameSnapshot>> map, long revision) =>
            map.GetOrAdd(revision, _ => NewCompletion<GameSnapshot>());

        HubConnection BuildTrackedConnection(ConcurrentDictionary<long, TaskCompletionSource<GameSnapshot>> map)
        {
            var connection = new HubConnectionBuilder()
                .WithUrl(new Uri(app.Server.BaseAddress, "/hubs/room"), options =>
                {
                    options.Transports = HttpTransportType.LongPolling;
                    options.HttpMessageHandlerFactory = _ => app.Server.CreateHandler();
                })
                .Build();
            connections.Add(connection);
            connection.On<GameSnapshot>("GameSnapshot", snapshot =>
            {
                Waiter(map, snapshot.Revision).TrySetResult(snapshot);
            });
            connection.On<CheckResolvedEvent>("CheckResolved", evt => checkResolvedEvents.Enqueue(evt));
            return connection;
        }

        var ownerConn = BuildTrackedConnection(ownerByRev);
        var memberBConn = BuildTrackedConnection(memberBByRev);
        var hostConn = BuildTrackedConnection(hostByRev);

        await ownerConn.StartAsync();
        await ownerConn.InvokeAsync<RoomSnapshot>("AttachSession", memberA.PlayerSessionToken);
        await memberBConn.StartAsync();
        await memberBConn.InvokeAsync<RoomSnapshot>("AttachSession", memberB.PlayerSessionToken);
        await hostConn.StartAsync();
        await hostConn.InvokeAsync<RoomSnapshot>("AttachSession", room.PlayerSessionToken);

        var webOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var tracker = app.Services.GetRequiredService<CommitTrackingGameRealtimeNotifier>();
        var dice = (SequenceDiceRoller)app.Services.GetRequiredService<IDiceRoller>();

        async Task<GameSnapshot> GetSnapshotAsync(string token)
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"/api/rooms/{room.RoomId}/game");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var res = await app.CreateClient().SendAsync(req);
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            return Assert.IsType<GameSnapshot>(await res.Content.ReadFromJsonAsync<GameSnapshot>());
        }

        async Task<GameSnapshot> ReattachSnapshotAsync(string token, long expectedRevision)
        {
            var tcs = NewCompletion<GameSnapshot>();
            var conn = new HubConnectionBuilder()
                .WithUrl(new Uri(app.Server.BaseAddress, "/hubs/room"), options =>
                {
                    options.Transports = HttpTransportType.LongPolling;
                    options.HttpMessageHandlerFactory = _ => app.Server.CreateHandler();
                })
                .Build();
            connections.Add(conn);
            conn.On<GameSnapshot>("GameSnapshot", snapshot =>
            {
                if (snapshot.Revision == expectedRevision)
                {
                    tcs.TrySetResult(snapshot);
                }
            });
            conn.On<CheckResolvedEvent>("CheckResolved", evt => checkResolvedEvents.Enqueue(evt));
            await conn.StartAsync();
            await conn.InvokeAsync<RoomSnapshot>("AttachSession", token);
            return await tcs.Task.WaitAsync(EventTimeout);
        }

        // Step 1: MemberA searches warehouse-office (rev 1 -> 2, 1 roll).
        using var search1Response = await PostAuthorizedAsync(
            $"/api/rooms/{room.RoomId}/game/investigation/search",
            memberA.PlayerSessionToken,
            new { expectedGameRevision = 1, characterId = charAId, actionId = "search-desk" },
            app);
        Assert.Equal(HttpStatusCode.OK, search1Response.StatusCode);
        var httpOwnerRev2 = Assert.IsType<GameSnapshot>(await search1Response.Content.ReadFromJsonAsync<GameSnapshot>());
        var clue1 = Assert.Single(httpOwnerRev2.Investigation!.DiscoveredClues);
        var check1Id = httpOwnerRev2.Investigation.LastAttempt!.CheckId;
        Assert.Equal(1, dice.PercentileCalls);

        await Waiter(ownerByRev, 2).Task.WaitAsync(EventTimeout);
        await Waiter(memberBByRev, 2).Task.WaitAsync(EventTimeout);
        await Waiter(hostByRev, 2).Task.WaitAsync(EventTimeout);

        // Step 2: MemberB moves party to loading-bay (rev 2 -> 3, zero travel RNG).
        using var travelResponse = await PostAuthorizedAsync(
            $"/api/rooms/{room.RoomId}/game/investigation/travel",
            memberB.PlayerSessionToken,
            new { expectedGameRevision = 2, characterId = charBId, exitId = "to-loading-bay" },
            app);
        Assert.Equal(HttpStatusCode.OK, travelResponse.StatusCode);
        var httpMemberBRev3 = Assert.IsType<GameSnapshot>(await travelResponse.Content.ReadFromJsonAsync<GameSnapshot>());
        Assert.Equal(1, dice.PercentileCalls);

        var liveOwnerRev3 = await Waiter(ownerByRev, 3).Task.WaitAsync(EventTimeout);
        var liveMemberBRev3 = await Waiter(memberBByRev, 3).Task.WaitAsync(EventTimeout);
        var liveHostRev3 = await Waiter(hostByRev, 3).Task.WaitAsync(EventTimeout);

        // Verify parity across POST/live/GET/reconnect after travel.
        Assert.Equal("loading-bay", liveOwnerRev3.Investigation!.SceneId);
        Assert.Empty(liveOwnerRev3.Investigation.AvailableExits!);
        Assert.Single(liveOwnerRev3.Investigation.AvailableActions, action => action.ActionId == "search-crates");
        Assert.Equal(clue1, Assert.Single(liveOwnerRev3.Investigation.DiscoveredClues));
        Assert.Equal("search-desk", liveOwnerRev3.Investigation.LastAttempt!.ActionId);

        Assert.Equal("loading-bay", httpMemberBRev3.Investigation!.SceneId);
        Assert.Empty(httpMemberBRev3.Investigation.AvailableExits!);
        Assert.Single(httpMemberBRev3.Investigation.AvailableActions, action => action.ActionId == "search-crates");
        Assert.Empty(httpMemberBRev3.Investigation.DiscoveredClues);
        Assert.Null(httpMemberBRev3.Investigation.LastAttempt);
        Assert.Equal(JsonSerializer.Serialize(httpMemberBRev3, webOptions), JsonSerializer.Serialize(liveMemberBRev3, webOptions));
        Assert.Null(liveHostRev3.Investigation);

        var getOwnerRev3 = await GetSnapshotAsync(memberA.PlayerSessionToken);
        var getMemberBRev3 = await GetSnapshotAsync(memberB.PlayerSessionToken);
        var getHostRev3 = await GetSnapshotAsync(room.PlayerSessionToken);
        Assert.Equal(JsonSerializer.Serialize(liveOwnerRev3, webOptions), JsonSerializer.Serialize(getOwnerRev3, webOptions));
        Assert.Equal(JsonSerializer.Serialize(liveMemberBRev3, webOptions), JsonSerializer.Serialize(getMemberBRev3, webOptions));
        Assert.Equal(JsonSerializer.Serialize(liveHostRev3, webOptions), JsonSerializer.Serialize(getHostRev3, webOptions));

        var attachOwnerRev3 = await ReattachSnapshotAsync(memberA.PlayerSessionToken, 3);
        var attachMemberBRev3 = await ReattachSnapshotAsync(memberB.PlayerSessionToken, 3);
        var attachHostRev3 = await ReattachSnapshotAsync(room.PlayerSessionToken, 3);
        Assert.Equal(JsonSerializer.Serialize(liveOwnerRev3, webOptions), JsonSerializer.Serialize(attachOwnerRev3, webOptions));
        Assert.Equal(JsonSerializer.Serialize(liveMemberBRev3, webOptions), JsonSerializer.Serialize(attachMemberBRev3, webOptions));
        Assert.Equal(JsonSerializer.Serialize(liveHostRev3, webOptions), JsonSerializer.Serialize(attachHostRev3, webOptions));
        Assert.Equal(1, dice.PercentileCalls);

        // Step 3: MemberA searches loading-bay crates (rev 3 -> 4, 2nd roll).
        using var search2Response = await PostAuthorizedAsync(
            $"/api/rooms/{room.RoomId}/game/investigation/search",
            memberA.PlayerSessionToken,
            new { expectedGameRevision = 3, characterId = charAId, actionId = "search-crates" },
            app);
        Assert.Equal(HttpStatusCode.OK, search2Response.StatusCode);
        var httpOwnerRev4 = Assert.IsType<GameSnapshot>(await search2Response.Content.ReadFromJsonAsync<GameSnapshot>());

        var liveOwnerRev4 = await Waiter(ownerByRev, 4).Task.WaitAsync(EventTimeout);
        var liveMemberBRev4 = await Waiter(memberBByRev, 4).Task.WaitAsync(EventTimeout);
        var liveHostRev4 = await Waiter(hostByRev, 4).Task.WaitAsync(EventTimeout);

        await Task.Delay(150);
        Assert.Empty(checkResolvedEvents);
        Assert.Equal(2, dice.PercentileCalls);

        Assert.Equal(4, httpOwnerRev4.Revision);
        Assert.Null(httpOwnerRev4.LastCheck);
        Assert.Equal("loading-bay", httpOwnerRev4.Investigation!.SceneId);
        Assert.Empty(httpOwnerRev4.Investigation.AvailableActions);
        Assert.Empty(httpOwnerRev4.Investigation.AvailableExits!);
        Assert.Equal("search-crates", httpOwnerRev4.Investigation.LastAttempt!.ActionId);
        var check2Id = httpOwnerRev4.Investigation.LastAttempt.CheckId;
        Assert.NotEqual(check1Id, check2Id);
        Assert.Equal(2, httpOwnerRev4.Investigation.DiscoveredClues.Count);
        Assert.Equal("shipping-note", httpOwnerRev4.Investigation.DiscoveredClues[0].ClueId);
        Assert.Equal(check1Id, httpOwnerRev4.Investigation.DiscoveredClues[0].SourceCheckId);
        Assert.Equal("crate-marking", httpOwnerRev4.Investigation.DiscoveredClues[1].ClueId);
        Assert.Equal(check2Id, httpOwnerRev4.Investigation.DiscoveredClues[1].SourceCheckId);
        Assert.Equal(JsonSerializer.Serialize(httpOwnerRev4, webOptions), JsonSerializer.Serialize(liveOwnerRev4, webOptions));

        // Isolation for MemberB and non-owner Host at rev 4.
        var memberBJson4 = JsonSerializer.Serialize(liveMemberBRev4, webOptions);
        Assert.DoesNotContain("shipping-note", memberBJson4, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("crate-marking", memberBJson4, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("chalk mark", memberBJson4, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(System.Text.RegularExpressions.Regex.Unescape(System.Text.Json.JsonSerializer.Serialize("粉笔标记").Trim('"')), System.Text.RegularExpressions.Regex.Unescape(memberBJson4), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(check1Id.ToString(), memberBJson4, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(check2Id.ToString(), memberBJson4, StringComparison.OrdinalIgnoreCase);
        Assert.Single(liveMemberBRev4.Investigation!.AvailableActions, action => action.ActionId == "search-crates");
        Assert.Null(liveHostRev4.Investigation);
        var hostJson4 = JsonSerializer.Serialize(liveHostRev4, webOptions);
        Assert.DoesNotContain("crate-marking", hostJson4, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("chalk mark", hostJson4, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(System.Text.RegularExpressions.Regex.Unescape(System.Text.Json.JsonSerializer.Serialize("粉笔标记").Trim('"')), System.Text.RegularExpressions.Regex.Unescape(hostJson4), StringComparison.OrdinalIgnoreCase);

        var publicationsAfterSearch2 = tracker.GetPublishedRevisions().ToArray();

        // Parity across HTTP GET and reconnect AttachSession at rev 4 without extra dice or publications.
        Assert.Equal(JsonSerializer.Serialize(httpOwnerRev4, webOptions), JsonSerializer.Serialize(await GetSnapshotAsync(memberA.PlayerSessionToken), webOptions));
        Assert.Equal(JsonSerializer.Serialize(liveMemberBRev4, webOptions), JsonSerializer.Serialize(await GetSnapshotAsync(memberB.PlayerSessionToken), webOptions));
        Assert.Equal(JsonSerializer.Serialize(liveHostRev4, webOptions), JsonSerializer.Serialize(await GetSnapshotAsync(room.PlayerSessionToken), webOptions));

        Assert.Equal(JsonSerializer.Serialize(httpOwnerRev4, webOptions), JsonSerializer.Serialize(await ReattachSnapshotAsync(memberA.PlayerSessionToken, 4), webOptions));
        Assert.Equal(JsonSerializer.Serialize(liveMemberBRev4, webOptions), JsonSerializer.Serialize(await ReattachSnapshotAsync(memberB.PlayerSessionToken, 4), webOptions));
        Assert.Equal(JsonSerializer.Serialize(liveHostRev4, webOptions), JsonSerializer.Serialize(await ReattachSnapshotAsync(room.PlayerSessionToken, 4), webOptions));

        // Stale and duplicate travel retries cause zero extra dice or publications.
        using var staleTravelRetry = await PostAuthorizedAsync(
            $"/api/rooms/{room.RoomId}/game/investigation/travel",
            memberB.PlayerSessionToken,
            new { expectedGameRevision = 2, characterId = charBId, exitId = "to-loading-bay" },
            app);
        Assert.Equal(HttpStatusCode.Conflict, staleTravelRetry.StatusCode);

        using var duplicateTravelRetry = await PostAuthorizedAsync(
            $"/api/rooms/{room.RoomId}/game/investigation/travel",
            memberB.PlayerSessionToken,
            new { expectedGameRevision = 4, characterId = charBId, exitId = "to-loading-bay" },
            app);
        Assert.Equal(HttpStatusCode.BadRequest, duplicateTravelRetry.StatusCode);

        Assert.Equal(2, dice.PercentileCalls);
        Assert.Equal(publicationsAfterSearch2, tracker.GetPublishedRevisions());
        Assert.Empty(checkResolvedEvents);
    }

    [Fact]
    public async Task NpcCombat_LostHttpSuccessThenOldRevisionRetryReplaysNeitherPassNorBegin()
    {
        using var app = CreateDeterministicFactory([], [], ObserveContinuation);
        var setup = await CreatePlayerCombatSetupAsync(app, includeSecondInvestigator: false);
        var request = new { expectedGameRevision = 2, actorCharacterId = setup.ActorCharacterId };
        var delivery = await ObserveCombatIntentAsync(app, setup, 2, "pass", setup.Room.PlayerSessionToken, request, 2);
        AssertDeliveryRevisions(delivery, [3L, 4L]);
        Assert.Equal(delivery.ExchangeId, delivery.Actor[^1].Snapshot.Combat!.ViewerActions!.PendingResponse!.ExchangeId);
        Assert.All(delivery.Defender, item => Assert.Null(item.Snapshot.Combat));
        var store = app.Services.GetRequiredService<IGameStateStore>();
        Assert.True(store.TryGet(setup.Room.RoomId, out var committed));
        var tracker = app.Services.GetRequiredService<CommitTrackingGameRealtimeNotifier>();
        var publications = tracker.GetPublishedRevisions().ToArray();

        // Model the client not receiving/remembering the successful response: resend the old intent unchanged.
        using var retry = await PostAuthorizedAsync($"/api/rooms/{setup.Room.RoomId}/game/combat/pass",
            setup.Room.PlayerSessionToken, request, app);

        Assert.Equal(HttpStatusCode.Conflict, retry.StatusCode);
        using var body = JsonDocument.Parse(await retry.Content.ReadAsStringAsync());
        Assert.Equal("stale_game_revision", body.RootElement.GetProperty("code").GetString());
        Assert.Equal(4, body.RootElement.GetProperty("currentGameRevision").GetInt64());
        Assert.True(store.TryGet(setup.Room.RoomId, out var retained));
        Assert.Same(committed, retained);
        Assert.Equal(delivery.ExchangeId, retained!.Combat!.PendingExchange!.ExchangeId);
        Assert.Equal(publications, tracker.GetPublishedRevisions());
        var continuation = (ObservedContinuation)app.Services.GetRequiredService<ICombatContinuationCoordinator>();
        Assert.Single(continuation.Entries);
        Assert.Single(continuation.Outcomes);
    }

    [Fact]
    public async Task CombatStart_NonParticipatingHostReceivesIdenticalObserverProjectionAcrossHttpSignalRAndReconnect()
    {
        var room = await CreateRoomAsync("Host", 4);
        var member = await JoinRoomAsync(room.InviteCode, "Member");
        var observer = await JoinRoomAsync(room.InviteCode, "Observer");
        var uiStats = new Dictionary<string, int>
        {
            ["spotHidden"] = 60,
            ["dex"] = 60,
            ["fighting_brawl"] = 50,
            ["dodge"] = 30,
            ["str"] = 55,
            ["siz"] = 55
        };
        using var initResponse = await PostAuthorizedAsync(
            $"/api/rooms/{room.RoomId}/game/initialize",
            room.PlayerSessionToken,
            new
            {
                characters = new[]
                {
                    new { playerId = room.PlayerId, name = "Host Character", checkValues = uiStats, health = new { currentHp = 12, maxHp = 12, con = 60 } },
                    new { playerId = member.PlayerId, name = "Member Character", checkValues = uiStats, health = new { currentHp = 12, maxHp = 12, con = 60 } }
                }
            });
        Assert.Equal(HttpStatusCode.Created, initResponse.StatusCode);
        var initialized = Assert.IsType<GameSnapshot>(await initResponse.Content.ReadFromJsonAsync<GameSnapshot>());
        var memberCharacterId = initialized.Characters.Single(character => character.OwnerPlayerId == member.PlayerId).CharacterId;

        var hostLiveConnection = new HubConnectionBuilder()
            .WithUrl(new Uri(factory.Server.BaseAddress, "/hubs/room"), options =>
            {
                options.Transports = HttpTransportType.LongPolling;
                options.HttpMessageHandlerFactory = _ => factory.Server.CreateHandler();
            })
            .Build();
        connections.Add(hostLiveConnection);
        var liveHostSnapshots = new ConcurrentQueue<GameSnapshot>();
        var liveRev3 = NewCompletion<GameSnapshot>();
        hostLiveConnection.On<GameSnapshot>("GameSnapshot", snapshot =>
        {
            liveHostSnapshots.Enqueue(snapshot);
            if (snapshot.Revision == 3)
            {
                liveRev3.TrySetResult(snapshot);
            }
        });
        await hostLiveConnection.StartAsync();
        await hostLiveConnection.InvokeAsync<RoomSnapshot>("AttachSession", room.PlayerSessionToken);

        var observerLiveConnection = new HubConnectionBuilder()
            .WithUrl(new Uri(factory.Server.BaseAddress, "/hubs/room"), options =>
            {
                options.Transports = HttpTransportType.LongPolling;
                options.HttpMessageHandlerFactory = _ => factory.Server.CreateHandler();
            })
            .Build();
        connections.Add(observerLiveConnection);
        var observerRev3 = NewCompletion<GameSnapshot>();
        observerLiveConnection.On<GameSnapshot>("GameSnapshot", snapshot =>
        {
            if (snapshot.Revision == 3)
            {
                observerRev3.TrySetResult(snapshot);
            }
        });
        await observerLiveConnection.StartAsync();
        await observerLiveConnection.InvokeAsync<RoomSnapshot>("AttachSession", observer.PlayerSessionToken);

        using var startResponse = await PostAuthorizedAsync(
            $"/api/rooms/{room.RoomId}/game/combat/start",
            room.PlayerSessionToken,
            new
            {
                expectedGameRevision = initialized.Revision,
                requestId = Guid.NewGuid(),
                encounterId = "warehouse-ambush",
                characterIds = new[] { memberCharacterId }
            });
        Assert.Equal(HttpStatusCode.OK, startResponse.StatusCode);
        var httpStartSnapshot = Assert.IsType<GameSnapshot>(await startResponse.Content.ReadFromJsonAsync<GameSnapshot>());

        var liveHostSnapshot = await liveRev3.Task.WaitAsync(EventTimeout);
        var liveObserverSnapshot = await observerRev3.Task.WaitAsync(EventTimeout);
        Assert.Null(liveObserverSnapshot.Combat);

        // HTTP GET Host snapshot
        using var getRequest = new HttpRequestMessage(HttpMethod.Get, $"/api/rooms/{room.RoomId}/game");
        getRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", room.PlayerSessionToken);
        using var getResponse = await factory.CreateClient().SendAsync(getRequest);
        Assert.Equal(HttpStatusCode.OK, getResponse.StatusCode);
        var httpGetSnapshot = Assert.IsType<GameSnapshot>(await getResponse.Content.ReadFromJsonAsync<GameSnapshot>());

        // Reconnect Host via fresh SignalR connection + AttachSession
        var hostReconnectConnection = new HubConnectionBuilder()
            .WithUrl(new Uri(factory.Server.BaseAddress, "/hubs/room"), options =>
            {
                options.Transports = HttpTransportType.LongPolling;
                options.HttpMessageHandlerFactory = _ => factory.Server.CreateHandler();
            })
            .Build();
        connections.Add(hostReconnectConnection);
        var reconnectHostSnapshotTask = NewCompletion<GameSnapshot>();
        hostReconnectConnection.On<GameSnapshot>("GameSnapshot", snapshot => reconnectHostSnapshotTask.TrySetResult(snapshot));
        await hostReconnectConnection.StartAsync();
        await hostReconnectConnection.InvokeAsync<RoomSnapshot>("AttachSession", room.PlayerSessionToken);
        var reconnectHostSnapshot = await reconnectHostSnapshotTask.Task.WaitAsync(EventTimeout);

        var expectedJson = JsonSerializer.Serialize(httpStartSnapshot);
        Assert.Equal(expectedJson, JsonSerializer.Serialize(httpGetSnapshot));
        Assert.Equal(expectedJson, JsonSerializer.Serialize(liveHostSnapshot));
        Assert.Equal(expectedJson, JsonSerializer.Serialize(reconnectHostSnapshot));

        Assert.Equal(3, httpStartSnapshot.Revision);
        Assert.Null(httpStartSnapshot.LastCheck);
        Assert.NotNull(httpStartSnapshot.Combat);
        Assert.Equal("warehouse-ambush", httpStartSnapshot.Combat!.EncounterId);
        Assert.NotNull(httpStartSnapshot.Combat.CombatId);
        Assert.Equal("observer", httpStartSnapshot.Combat.Pending!.Role);
        Assert.Null(httpStartSnapshot.Combat.ViewerActions);
        Assert.Null(httpStartSnapshot.Combat.LastExchange);
        Assert.Null(httpStartSnapshot.Combat.LastDamage);
        Assert.All(httpStartSnapshot.Combat.Participants, participant =>
        {
            Assert.False(participant.ViewerOwned);
            Assert.Null(participant.Stats);
        });
        Assert.Null(httpStartSnapshot.Characters.Single(character => character.CharacterId == memberCharacterId).Health);
        Assert.Empty(httpStartSnapshot.Characters.Single(character => character.CharacterId == memberCharacterId).CheckValues);
    }

    [Fact]
    public async Task NpcCombat_PartialPassThenBeginPreCommitFailureRetainsOnlyThePlayerPass()
    {
        var store = new FailingCombatStateStore { RejectNpcBegin = true };
        using var app = CreateDeterministicFactory([], [], services =>
        {
            services.RemoveAll<IGameStateStore>();
            services.AddSingleton<IGameStateStore>(store);
            ObserveContinuation(services);
        });
        var setup = await CreatePlayerCombatSetupAsync(app, includeSecondInvestigator: false);
        var tracker = app.Services.GetRequiredService<CommitTrackingGameRealtimeNotifier>();
        var baseline = tracker.GetPublishedRevisions().Count;
        var request = new { expectedGameRevision = 2, actorCharacterId = setup.ActorCharacterId };

        using var response = await PostAuthorizedAsync($"/api/rooms/{setup.Room.RoomId}/game/combat/pass",
            setup.Room.PlayerSessionToken, request, app);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal("{\"code\":\"combat_consistency_failure\"}", await response.Content.ReadAsStringAsync());
        Assert.True(store.TryGet(setup.Room.RoomId, out var retained));
        Assert.Equal(3, retained!.Revision);
        Assert.Same(tracker.GetCommittedState(3), retained);
        Assert.Null(retained.Combat!.PendingExchange);
        Assert.Equal("opponent:0", retained.Combat.Order[retained.Combat.TurnIndex].Value);
        Assert.Equal(1, retained.Combat.ActionCounts[$"character:{setup.ActorCharacterId}"]);
        Assert.Empty(retained.Combat.ResponseCounts);
        Assert.Empty(retained.Combat.History);
        Assert.Empty(retained.Combat.DamageDispositions);
        Assert.Equal(1, store.NpcBeginAttempts);
        Assert.Equal([3L], tracker.GetPublishedRevisions().Skip(baseline));
        var continuation = (ObservedContinuation)app.Services.GetRequiredService<ICombatContinuationCoordinator>();
        Assert.Same(retained, Assert.Single(continuation.Entries));
        Assert.Empty(continuation.Outcomes);

        using var retry = await PostAuthorizedAsync($"/api/rooms/{setup.Room.RoomId}/game/combat/pass",
            setup.Room.PlayerSessionToken, request, app);
        Assert.Equal(HttpStatusCode.Conflict, retry.StatusCode);
        Assert.True(store.TryGet(setup.Room.RoomId, out var afterRetry));
        Assert.Same(retained, afterRetry);
        Assert.Equal(1, store.NpcBeginAttempts);
        Assert.Single(continuation.Entries);
        Assert.Equal([3L], tracker.GetPublishedRevisions().Skip(baseline));
    }

    [Theory]
    [InlineData("application")]
    [InlineData("publish")]
    [InlineData("projection")]
    public async Task NpcCombat_PartialBeginCommitSurvivesLaterFailureWithoutReplay(string failureStage)
    {
        using var app = CreateDeterministicFactory([], [], services =>
        {
            services.RemoveAll<IGameCoordinator>();
            services.AddSingleton<IGameCoordinator>(provider =>
            {
                var proxy = DispatchProxy.Create<IGameCoordinator, FinalProjectionFailureProxy>();
                ((FinalProjectionFailureProxy)proxy).Inner = provider.GetRequiredService<GameCoordinator>();
                return proxy;
            });
            ObserveContinuation(services);
        });
        var setup = await CreatePlayerCombatSetupAsync(app, includeSecondInvestigator: false);
        var projection = (FinalProjectionFailureProxy)app.Services.GetRequiredService<IGameCoordinator>();
        var continuation = (ObservedContinuation)app.Services.GetRequiredService<ICombatContinuationCoordinator>();
        var tracker = app.Services.GetRequiredService<CommitTrackingGameRealtimeNotifier>();
        if (failureStage == "projection") projection.FailOnProjectionCall = projection.ProjectionCalls + 2;
        if (failureStage == "application") continuation.FailAfterOutcome = true;
        if (failureStage == "publish") tracker.FailAfterPublishedRevision = 4;
        var baseline = tracker.GetPublishedRevisions().Count;
        var request = new { expectedGameRevision = 2, actorCharacterId = setup.ActorCharacterId };

        using var response = await PostAuthorizedAsync($"/api/rooms/{setup.Room.RoomId}/game/combat/pass",
            setup.Room.PlayerSessionToken, request, app);

        Assert.Equal(failureStage == "projection" ? HttpStatusCode.NotFound : HttpStatusCode.InternalServerError, response.StatusCode);
        var store = app.Services.GetRequiredService<IGameStateStore>();
        Assert.True(store.TryGet(setup.Room.RoomId, out var retained));
        Assert.Same(tracker.GetCommittedState(4), retained);
        Assert.Equal(4, retained!.Revision);
        var pending = Assert.IsType<PendingCombatExchange>(retained.Combat!.PendingExchange);
        Assert.Equal("opponent:0", pending.AttackerParticipantId.Value);
        Assert.Equal($"character:{setup.ActorCharacterId}", pending.DefenderParticipantId.Value);
        Assert.Equal(3, pending.CreatedRevision);
        Assert.Equal([3L, 4L], tracker.GetPublishedRevisions().Skip(baseline));
        Assert.Equal(1, retained.Combat.ActionCounts[$"character:{setup.ActorCharacterId}"]);
        Assert.Empty(retained.Combat.ResponseCounts);
        Assert.Empty(retained.Combat.History);
        Assert.Empty(retained.Combat.DamageDispositions);
        Assert.Single(continuation.Entries);
        if (failureStage == "publish") Assert.Empty(continuation.Outcomes);
        else Assert.Same(retained, Assert.Single(continuation.Outcomes).State);

        using var retry = await PostAuthorizedAsync($"/api/rooms/{setup.Room.RoomId}/game/combat/pass",
            setup.Room.PlayerSessionToken, request, app);
        Assert.Equal(HttpStatusCode.Conflict, retry.StatusCode);
        Assert.True(store.TryGet(setup.Room.RoomId, out var afterRetry));
        Assert.Same(retained, afterRetry);
        Assert.Single(continuation.Entries);
        Assert.Equal([3L, 4L], tracker.GetPublishedRevisions().Skip(baseline));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NpcCombat_PartialHumanResolveThenDamageFailureKeepsPendingDispositionWithoutReroll(bool afterRng)
    {
        var store = new FailingCombatStateStore { RejectDamageConsumption = afterRng };
        using var app = CreateDeterministicFactory([30, 100], afterRng ? [2] : [], services =>
        {
            services.RemoveAll<IGameStateStore>();
            services.AddSingleton<IGameStateStore>(store);
            services.RemoveAll<IInternalCombatResolutionCoordinator>();
            services.AddSingleton<IInternalCombatResolutionCoordinator>(provider =>
            {
                var proxy = DispatchProxy.Create<IInternalCombatResolutionCoordinator, DamageFailureProxy>();
                var failure = (DamageFailureProxy)proxy;
                failure.Inner = provider.GetRequiredService<GameCoordinator>();
                failure.FailBeforeDamage = !afterRng;
                return proxy;
            });
            ObserveContinuation(services);
        });
        var setup = await CreatePlayerCombatSetupAsync(app, includeSecondInvestigator: false);
        var begin = await ObserveCombatIntentAsync(app, setup, 2, "pass", setup.Room.PlayerSessionToken,
            new { expectedGameRevision = 2, actorCharacterId = setup.ActorCharacterId }, 2);
        AssertDeliveryRevisions(begin, [3L, 4L]);
        var tracker = app.Services.GetRequiredService<CommitTrackingGameRealtimeNotifier>();
        var baseline = tracker.GetPublishedRevisions().Count;
        var request = new { expectedGameRevision = 4, exchangeId = begin.ExchangeId, response = "dodge" };

        using var response = await PostAuthorizedAsync($"/api/rooms/{setup.Room.RoomId}/game/combat/respond",
            setup.Room.PlayerSessionToken, request, app);

        Assert.Equal(afterRng ? HttpStatusCode.InternalServerError : HttpStatusCode.Conflict, response.StatusCode);
        if (afterRng)
        {
            Assert.Equal("{\"code\":\"combat_consistency_failure\"}", await response.Content.ReadAsStringAsync());
            Assert.Null(response.Headers.RetryAfter);
        }
        Assert.True(store.TryGet(setup.Room.RoomId, out var retained));
        Assert.Same(tracker.GetCommittedState(5), retained);
        Assert.Equal(5, retained!.Revision);
        Assert.Null(retained.Combat!.PendingExchange);
        Assert.Equal(begin.ExchangeId, retained.Combat.LastExchange!.ExchangeId);
        Assert.Equal(begin.ExchangeId, Assert.Single(retained.Combat.History).ExchangeId);
        Assert.Equal(2, retained.Combat.Round);
        Assert.Equal(0, retained.Combat.LastExchange.ResponseCountBefore);
        Assert.Equal(CombatResponse.Dodge, retained.Combat.LastExchange.Response);
        Assert.Empty(retained.Combat.ResponseCounts); // Resolve wrapped and reset per-round counters.
        var disposition = Assert.Single(retained.Combat.DamageDispositions);
        Assert.Equal(begin.ExchangeId, disposition.Key);
        Assert.Equal(DamageDispositionStatus.Pending, disposition.Value.Status);
        Assert.Null(disposition.Value.Result);
        Assert.Equal(12, retained.Characters.Single(character => character.CharacterId == setup.ActorCharacterId).Health.CurrentHp);
        Assert.Equal([5L], tracker.GetPublishedRevisions().Skip(baseline));
        var damage = (DamageFailureProxy)app.Services.GetRequiredService<IInternalCombatResolutionCoordinator>();
        var dice = (SequenceDiceRoller)app.Services.GetRequiredService<IDiceRoller>();
        Assert.Equal(1, damage.DamageCalls);
        Assert.Equal(afterRng ? 1 : 0, store.DamageConsumptionAttempts);
        Assert.Equal(2, dice.PercentileCalls);
        Assert.Equal(afterRng ? 1 : 0, dice.GenericCalls);
        var continuation = (ObservedContinuation)app.Services.GetRequiredService<ICombatContinuationCoordinator>();
        Assert.Single(continuation.Entries); // Only the earlier Player Pass continued.

        using var retry = await PostAuthorizedAsync($"/api/rooms/{setup.Room.RoomId}/game/combat/respond",
            setup.Room.PlayerSessionToken, request, app);
        Assert.Equal(HttpStatusCode.Conflict, retry.StatusCode);
        using var stale = JsonDocument.Parse(await retry.Content.ReadAsStringAsync());
        Assert.Equal("stale_game_revision", stale.RootElement.GetProperty("code").GetString());
        Assert.Equal(5, stale.RootElement.GetProperty("currentGameRevision").GetInt64());
        Assert.True(store.TryGet(setup.Room.RoomId, out var afterRetry));
        Assert.Same(retained, afterRetry);
        Assert.Equal(1, damage.DamageCalls);
        Assert.Equal(2, dice.PercentileCalls);
        Assert.Equal(afterRng ? 1 : 0, dice.GenericCalls);
        Assert.Single(continuation.Entries);
        Assert.Equal([5L], tracker.GetPublishedRevisions().Skip(baseline));
    }

    [Fact]
    public async Task InitializeAndCheck_DeliverViewerSafeSnapshotsAndSemanticEventToEveryAttachedPlayer()
    {
        var room = await CreateRoomAsync("Host", 3);
        var member = await JoinRoomAsync(room.InviteCode, "Member");
        var hostConnection = await AttachAsync(room.PlayerSessionToken);
        var memberConnection = await AttachAsync(member.PlayerSessionToken);
        var hostSnapshots = NewCompletion<GameSnapshot>();
        var memberSnapshots = NewCompletion<GameSnapshot>();
        var hostCheckSnapshots = NewCompletion<GameSnapshot>();
        var memberCheckSnapshots = NewCompletion<GameSnapshot>();
        var hostChecks = NewCompletion<CheckResolvedEvent>();
        var memberChecks = NewCompletion<CheckResolvedEvent>();
        hostConnection.On<GameSnapshot>("GameSnapshot", snapshot =>
        {
            if (snapshot.Revision == 1) hostSnapshots.TrySetResult(snapshot);
            if (snapshot.Revision == 2) hostCheckSnapshots.TrySetResult(snapshot);
        });
        memberConnection.On<GameSnapshot>("GameSnapshot", snapshot =>
        {
            if (snapshot.Revision == 1) memberSnapshots.TrySetResult(snapshot);
            if (snapshot.Revision == 2) memberCheckSnapshots.TrySetResult(snapshot);
        });
        hostConnection.On<CheckResolvedEvent>("CheckResolved", message => hostChecks.TrySetResult(message));
        memberConnection.On<CheckResolvedEvent>("CheckResolved", message => memberChecks.TrySetResult(message));

        using var initialize = await PostAuthorizedAsync(
            $"/api/rooms/{room.RoomId}/game/initialize",
            room.PlayerSessionToken,
            new
            {
                characters = new[]
                {
                    new { playerId = room.PlayerId, name = "Host Character", checkValues = new Dictionary<string, int> { ["spotHidden"] = 60 }, health = new { currentHp = 12, maxHp = 12, con = 60 } },
                    new { playerId = member.PlayerId, name = "Member Character", checkValues = new Dictionary<string, int> { ["spotHidden"] = 40 }, health = new { currentHp = 12, maxHp = 12, con = 60 } }
                }
            });

        Assert.Equal(HttpStatusCode.Created, initialize.StatusCode);
        var hostSnapshot = await hostSnapshots.Task.WaitAsync(EventTimeout);
        var memberSnapshot = await memberSnapshots.Task.WaitAsync(EventTimeout);
        var hostCharacter = Assert.Single(hostSnapshot.Characters, character => character.OwnerPlayerId == room.PlayerId);
        var memberCharacter = Assert.Single(hostSnapshot.Characters, character => character.OwnerPlayerId == member.PlayerId);
        Assert.Equal(1, hostSnapshot.Revision);
        Assert.Equal(1, memberSnapshot.Revision);
        Assert.Equal(60, hostSnapshot.Characters.Single(character => character.OwnerPlayerId == room.PlayerId).CheckValues["spotHidden"]);
        Assert.Empty(hostSnapshot.Characters.Single(character => character.OwnerPlayerId == member.PlayerId).CheckValues);
        Assert.Equal(40, memberSnapshot.Characters.Single(character => character.OwnerPlayerId == member.PlayerId).CheckValues["spotHidden"]);
        Assert.Empty(memberSnapshot.Characters.Single(character => character.OwnerPlayerId == room.PlayerId).CheckValues);

        using var check = await PostAuthorizedAsync(
            $"/api/rooms/{room.RoomId}/game/check",
            room.PlayerSessionToken,
            new { characterId = hostCharacter.CharacterId, checkKey = "spotHidden" });

        Assert.Equal(HttpStatusCode.OK, check.StatusCode);
        var resolvedHostEvent = await hostChecks.Task.WaitAsync(EventTimeout);
        var resolvedMemberEvent = await memberChecks.Task.WaitAsync(EventTimeout);
        var resolvedHostSnapshot = await hostCheckSnapshots.Task.WaitAsync(EventTimeout);
        var resolvedMemberSnapshot = await memberCheckSnapshots.Task.WaitAsync(EventTimeout);
        Assert.Equal(room.RoomId, resolvedHostEvent.RoomId);
        Assert.Equal(resolvedHostEvent.CheckId, resolvedMemberEvent.CheckId);
        Assert.Equal(hostCharacter.CharacterId, resolvedHostEvent.CharacterId);
        Assert.Equal("spotHidden", resolvedHostEvent.CheckKey);
        Assert.Equal(2, resolvedHostEvent.GameRevision);
        Assert.Equal(2, resolvedHostSnapshot.Revision);
        Assert.Equal(2, resolvedMemberSnapshot.Revision);
        Assert.NotNull(resolvedMemberSnapshot.LastCheck);
        Assert.Equal(resolvedHostEvent.CheckId, resolvedMemberSnapshot.LastCheck!.CheckId);
        Assert.DoesNotContain("target", JsonSerializer.Serialize(resolvedHostEvent), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("roll", JsonSerializer.Serialize(resolvedHostEvent), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("PlayerSessionToken", JsonSerializer.Serialize(resolvedHostSnapshot), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("PlayerSessionToken", JsonSerializer.Serialize(resolvedMemberSnapshot), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task AttachAfterGameInitialization_RecoversGameSnapshotForOnlyThatPlayer()
    {
        var room = await CreateRoomAsync("Host", 2);
        using var initialize = await PostAuthorizedAsync(
            $"/api/rooms/{room.RoomId}/game/initialize",
            room.PlayerSessionToken,
            new
            {
                characters = new[]
                {
                    new { playerId = room.PlayerId, name = "Investigator", checkValues = new Dictionary<string, int> { ["spotHidden"] = 60 }, health = new { currentHp = 12, maxHp = 12, con = 60 } }
                }
            });
        Assert.Equal(HttpStatusCode.Created, initialize.StatusCode);

        var gameSnapshot = NewCompletion<GameSnapshot>();
        var connection = CreateHubConnection();
        connection.On<GameSnapshot>("GameSnapshot", snapshot => gameSnapshot.TrySetResult(snapshot));
        await connection.StartAsync();
        var roomSnapshot = await connection.InvokeAsync<RoomSnapshot>("AttachSession", room.PlayerSessionToken);
        var recovered = await gameSnapshot.Task.WaitAsync(EventTimeout);

        Assert.Equal(room.RoomId, roomSnapshot.RoomId);
        Assert.Equal(room.RoomId, recovered.RoomId);
        Assert.Equal(1, recovered.Revision);
        Assert.Equal("Investigator", Assert.Single(recovered.Characters).Name);
    }

    [Fact]
    public async Task InternalDamage_CommitsBeforePublishingViewerSafeSnapshotsAndReconnectRecoversHp()
    {
        var room = await CreateRoomAsync("Host", 2);
        var member = await JoinRoomAsync(room.InviteCode, "Member");
        var hostConnection = await AttachAsync(room.PlayerSessionToken);
        var memberConnection = await AttachAsync(member.PlayerSessionToken);
        using var initialize = await PostAuthorizedAsync(
            $"/api/rooms/{room.RoomId}/game/initialize",
            room.PlayerSessionToken,
            new
            {
                characters = new[]
                {
                    new { playerId = room.PlayerId, name = "Host", checkValues = new Dictionary<string, int> { ["spotHidden"] = 60 }, health = new { currentHp = 12, maxHp = 12, con = 60 } },
                    new { playerId = member.PlayerId, name = "Member", checkValues = new Dictionary<string, int> { ["spotHidden"] = 40 }, health = new { currentHp = 12, maxHp = 12, con = 60 } }
                }
            });
        Assert.Equal(HttpStatusCode.Created, initialize.StatusCode);
        var initialized = Assert.IsType<GameSnapshot>(await initialize.Content.ReadFromJsonAsync<GameSnapshot>());
        var hostUpdate = NewCompletion<GameSnapshot>();
        var memberUpdate = NewCompletion<GameSnapshot>();
        hostConnection.On<GameSnapshot>("GameSnapshot", snapshot => { if (snapshot.Revision == 2) hostUpdate.TrySetResult(snapshot); });
        memberConnection.On<GameSnapshot>("GameSnapshot", snapshot => { if (snapshot.Revision == 2) memberUpdate.TrySetResult(snapshot); });
        var hostCharacter = initialized.Characters.Single(character => character.OwnerPlayerId == room.PlayerId);

        var result = await factory.Services.GetRequiredService<IGameCoordinator>().ApplyDamageAsync(
            new ApplyDamageCommand(room.RoomId, hostCharacter.CharacterId, "trusted-test", 5));
        Assert.True(result.IsSuccess);
        Assert.Equal(2, result.Value!.Snapshot.Revision);
        var hostSnapshot = await hostUpdate.Task.WaitAsync(EventTimeout);
        var memberSnapshot = await memberUpdate.Task.WaitAsync(EventTimeout);
        Assert.Equal(7, hostSnapshot.Characters.Single(character => character.OwnerPlayerId == room.PlayerId).Health!.CurrentHp);
        Assert.Null(memberSnapshot.Characters.Single(character => character.OwnerPlayerId == room.PlayerId).Health);

        await hostConnection.StopAsync();
        var reattachedSnapshot = NewCompletion<GameSnapshot>();
        var reattached = CreateHubConnection();
        reattached.On<GameSnapshot>("GameSnapshot", snapshot => reattachedSnapshot.TrySetResult(snapshot));
        await reattached.StartAsync();
        await reattached.InvokeAsync<RoomSnapshot>("AttachSession", room.PlayerSessionToken);
        var recovered = await reattachedSnapshot.Task.WaitAsync(EventTimeout);
        Assert.Equal(2, recovered.Revision);
        Assert.Equal(7, recovered.Characters.Single(character => character.OwnerPlayerId == room.PlayerId).Health!.CurrentHp);
    }

    [Fact]
    public async Task InternalStabilization_DeliversOwnerStatusOnlyAfterCommitAndReconnectRecoversIt()
    {
        var room = await CreateRoomAsync("Host", 2);
        var member = await JoinRoomAsync(room.InviteCode, "Member");
        var hostConnection = await AttachAsync(room.PlayerSessionToken);
        var memberConnection = await AttachAsync(member.PlayerSessionToken);
        using var initialize = await PostAuthorizedAsync(
            $"/api/rooms/{room.RoomId}/game/initialize",
            room.PlayerSessionToken,
            new
            {
                characters = new[]
                {
                    new { playerId = room.PlayerId, name = "Host", checkValues = new Dictionary<string, int> { ["spotHidden"] = 60 }, health = new { currentHp = 6, maxHp = 12, con = 60 } },
                    new { playerId = member.PlayerId, name = "Member", checkValues = new Dictionary<string, int> { ["spotHidden"] = 40 }, health = new { currentHp = 12, maxHp = 12, con = 60 } }
                }
            });
        Assert.Equal(HttpStatusCode.Created, initialize.StatusCode);
        var initialized = Assert.IsType<GameSnapshot>(await initialize.Content.ReadFromJsonAsync<GameSnapshot>());
        var hostCharacter = initialized.Characters.Single(character => character.OwnerPlayerId == room.PlayerId);
        var hostUpdate = NewCompletion<GameSnapshot>();
        var memberUpdate = NewCompletion<GameSnapshot>();
        hostConnection.On<GameSnapshot>("GameSnapshot", snapshot => { if (snapshot.Revision == 3) hostUpdate.TrySetResult(snapshot); });
        memberConnection.On<GameSnapshot>("GameSnapshot", snapshot => { if (snapshot.Revision == 3) memberUpdate.TrySetResult(snapshot); });

        var coordinator = factory.Services.GetRequiredService<IGameCoordinator>();
        var damage = await coordinator.ApplyDamageAsync(new ApplyDamageCommand(
            room.RoomId,
            hostCharacter.CharacterId,
            "stabilization-damage",
            6,
            1));
        Assert.True(damage.IsSuccess);
        var stabilization = await coordinator.ResolveFirstAidAsync(new ResolveFirstAidCommand(
            room.RoomId,
            hostCharacter.CharacterId,
            100,
            true,
            "stabilization-aid"));
        Assert.True(stabilization.IsSuccess);
        Assert.Equal(3, stabilization.Value!.Snapshot.Revision);

        var hostSnapshot = await hostUpdate.Task.WaitAsync(EventTimeout);
        var memberSnapshot = await memberUpdate.Task.WaitAsync(EventTimeout);
        var hostHealth = hostSnapshot.Characters.Single(character => character.OwnerPlayerId == room.PlayerId).Health;
        var memberViewOfHost = memberSnapshot.Characters.Single(character => character.OwnerPlayerId == room.PlayerId).Health;
        Assert.Equal(3, hostSnapshot.Revision);
        Assert.Equal(1, hostHealth!.CurrentHp);
        Assert.True(hostHealth.Stabilized);
        Assert.False(hostHealth.Dying);
        Assert.False(hostHealth.Dead);
        Assert.False(hostHealth.Unconscious);
        Assert.Null(memberViewOfHost);
        Assert.Equal(3, factory.Services.GetRequiredService<IGameStateStore>().TryGet(room.RoomId, out var committedState) ? committedState!.Revision : 0);

        var serializedHost = JsonSerializer.Serialize(hostSnapshot);
        Assert.DoesNotContain("DyingCheck", serializedHost, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Treatment", serializedHost, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("SourceId", serializedHost, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Reason", serializedHost, StringComparison.OrdinalIgnoreCase);

        await hostConnection.StopAsync();
        var reattachedSnapshot = NewCompletion<GameSnapshot>();
        var reattached = CreateHubConnection();
        reattached.On<GameSnapshot>("GameSnapshot", snapshot => reattachedSnapshot.TrySetResult(snapshot));
        await reattached.StartAsync();
        await reattached.InvokeAsync<RoomSnapshot>("AttachSession", room.PlayerSessionToken);
        var recovered = await reattachedSnapshot.Task.WaitAsync(EventTimeout);
        Assert.Equal(3, recovered.Revision);
        Assert.True(recovered.Characters.Single(character => character.OwnerPlayerId == room.PlayerId).Health!.Stabilized);
    }

    [Fact]
    public async Task InternalStabilization_DoesNotPublishAcrossRooms()
    {
        var first = await CreateRoomAsync("First Host", 1);
        var second = await CreateRoomAsync("Second Host", 1);
        var firstConnection = await AttachAsync(first.PlayerSessionToken);
        var secondConnection = await AttachAsync(second.PlayerSessionToken);
        using var firstInitialize = await PostAuthorizedAsync(
            $"/api/rooms/{first.RoomId}/game/initialize",
            first.PlayerSessionToken,
            new
            {
                characters = new[]
                {
                    new { playerId = first.PlayerId, name = "First", checkValues = new Dictionary<string, int> { ["spotHidden"] = 60 }, health = new { currentHp = 6, maxHp = 12, con = 60 } }
                }
            });
        using var secondInitialize = await PostAuthorizedAsync(
            $"/api/rooms/{second.RoomId}/game/initialize",
            second.PlayerSessionToken,
            new
            {
                characters = new[]
                {
                    new { playerId = second.PlayerId, name = "Second", checkValues = new Dictionary<string, int> { ["spotHidden"] = 60 }, health = new { currentHp = 6, maxHp = 12, con = 60 } }
                }
            });
        var firstGame = Assert.IsType<GameSnapshot>(await firstInitialize.Content.ReadFromJsonAsync<GameSnapshot>());
        var firstCharacter = firstGame.Characters.Single().CharacterId;
        var secondLeak = NewCompletion<GameSnapshot>();
        secondConnection.On<GameSnapshot>("GameSnapshot", snapshot => { if (snapshot.Revision > 1) secondLeak.TrySetResult(snapshot); });

        var coordinator = factory.Services.GetRequiredService<IGameCoordinator>();
        Assert.True((await coordinator.ApplyDamageAsync(new ApplyDamageCommand(first.RoomId, firstCharacter, "room-one-damage", 6, 1))).IsSuccess);
        Assert.True((await coordinator.ResolveFirstAidAsync(new ResolveFirstAidCommand(first.RoomId, firstCharacter, 100, true, "room-one-aid"))).IsSuccess);

        await AssertNoEventWithinAsync(secondLeak.Task);
        Assert.True(factory.Services.GetRequiredService<IGameStateStore>().TryGet(second.RoomId, out var secondState));
        Assert.Equal(1, secondState!.Revision);
        _ = firstConnection;
    }

    [Fact]
    public async Task GameDelivery_IsolatedAcrossRooms_AndReattachKeepsCanonicalGameState()
    {
        var first = await CreateRoomAsync("First Host", 2);
        var second = await CreateRoomAsync("Second Host", 2);
        var firstConnection = await AttachAsync(first.PlayerSessionToken);
        var secondConnection = await AttachAsync(second.PlayerSessionToken);
        var firstGameSnapshot = NewCompletion<GameSnapshot>();
        var secondRoomLeak = NewCompletion<GameSnapshot>();
        firstConnection.On<GameSnapshot>("GameSnapshot", snapshot => firstGameSnapshot.TrySetResult(snapshot));
        secondConnection.On<GameSnapshot>("GameSnapshot", snapshot => secondRoomLeak.TrySetResult(snapshot));

        using var initialize = await PostAuthorizedAsync(
            $"/api/rooms/{first.RoomId}/game/initialize",
            first.PlayerSessionToken,
            new
            {
                characters = new[]
                {
                    new { playerId = first.PlayerId, name = "First Character", checkValues = new Dictionary<string, int> { ["spotHidden"] = 60 }, health = new { currentHp = 12, maxHp = 12, con = 60 } }
                }
            });
        Assert.Equal(HttpStatusCode.Created, initialize.StatusCode);
        Assert.Equal(first.RoomId, (await firstGameSnapshot.Task.WaitAsync(EventTimeout)).RoomId);
        await AssertNoEventWithinAsync(secondRoomLeak.Task);

        await firstConnection.StopAsync();
        var reattachedSnapshot = NewCompletion<GameSnapshot>();
        var reattached = CreateHubConnection();
        reattached.On<GameSnapshot>("GameSnapshot", snapshot => reattachedSnapshot.TrySetResult(snapshot));
        await reattached.StartAsync();
        await reattached.InvokeAsync<RoomSnapshot>("AttachSession", first.PlayerSessionToken);
        var recovered = await reattachedSnapshot.Task.WaitAsync(EventTimeout);

        Assert.Equal(first.RoomId, recovered.RoomId);
        Assert.Equal(1, recovered.Revision);
        Assert.True(factory.Services.GetRequiredService<IGameStateStore>().Exists(first.RoomId));
    }

    [Fact]
    public async Task InternalCombat_PublishesSafeSnapshotsAndAttachRecoversPendingWithoutMutation()
    {
        var room = await CreateRoomAsync("Host", 2);
        var member = await JoinRoomAsync(room.InviteCode, "Member");
        var hostConnection = await AttachAsync(room.PlayerSessionToken);
        var memberConnection = await AttachAsync(member.PlayerSessionToken);
        using var initialize = await PostAuthorizedAsync(
            $"/api/rooms/{room.RoomId}/game/initialize", room.PlayerSessionToken, new
            {
                characters = new[]
                {
                    new { playerId = room.PlayerId, name = "Host", checkValues = new Dictionary<string, int> { ["dex"] = 80, ["fighting_brawl"] = 55, ["dodge"] = 45, ["str"] = 60, ["siz"] = 50 }, health = new { currentHp = 12, maxHp = 12, con = 60 } },
                    new { playerId = member.PlayerId, name = "Member", checkValues = new Dictionary<string, int> { ["dex"] = 70, ["fighting_brawl"] = 50, ["dodge"] = 40, ["str"] = 60, ["siz"] = 50 }, health = new { currentHp = 12, maxHp = 12, con = 60 } }
                }
            });
        var initialized = Assert.IsType<GameSnapshot>(await initialize.Content.ReadFromJsonAsync<GameSnapshot>());
        var hostUpdate = NewCompletion<GameSnapshot>();
        var memberUpdate = NewCompletion<GameSnapshot>();
        hostConnection.On<GameSnapshot>("GameSnapshot", snapshot => { if (snapshot.Revision == 3) hostUpdate.TrySetResult(snapshot); });
        memberConnection.On<GameSnapshot>("GameSnapshot", snapshot => { if (snapshot.Revision == 3) memberUpdate.TrySetResult(snapshot); });

        var coordinator = Assert.IsType<GameCoordinator>(factory.Services.GetRequiredService<IGameCoordinator>());
        await InvokeInternalCombatAsync(coordinator, "StartCombatAsync", room.RoomId, room.PlayerId, 1L,
            new[] { initialized.Characters.Single(character => character.OwnerPlayerId == room.PlayerId).CharacterId }, CreateOpponentDefinitions(coordinator));
        await InvokeInternalCombatAsync(coordinator, "BeginOpposedExchangeAsync", room.RoomId, room.PlayerId, 2L,
            "character:" + initialized.Characters.Single(character => character.OwnerPlayerId == room.PlayerId).CharacterId, "opponent:0");

        var hostSnapshot = await hostUpdate.Task.WaitAsync(EventTimeout);
        var memberSnapshot = await memberUpdate.Task.WaitAsync(EventTimeout);
        Assert.True(factory.Services.GetRequiredService<IGameStateStore>().TryGet(room.RoomId, out var committed));
        var committedCombat = Assert.IsType<CombatSession>(committed!.Combat);
        var pendingExchangeId = committedCombat.PendingExchange!.ExchangeId;
        var currentActor = committedCombat.Order[committedCombat.TurnIndex].Value;
        var actionCounts = committedCombat.ActionCounts.ToDictionary(pair => pair.Key, pair => pair.Value);
        var responseCounts = committedCombat.ResponseCounts.ToDictionary(pair => pair.Key, pair => pair.Value);
        Assert.Equal(3, committed.Revision);
        Assert.Equal(committed.Revision, hostSnapshot.Revision);
        Assert.NotNull(hostSnapshot.Combat);
        Assert.NotNull(hostSnapshot.Combat!.Pending);
        Assert.Null(memberSnapshot.Combat);
        Assert.Null(hostSnapshot.Combat.Participants.Single(participant => participant.CharacterId is null).Stats);
        var serializedSnapshot = JsonSerializer.Serialize(hostSnapshot);
        foreach (var internalTerm in new[] { "PendingDamageDispositions", "DyingSchedule", "AttackerCheck", "DefenderCheck", "Roll", "Target", "ResponsePolicy", "ResponseAllowance", "History", "SourceId", "Provenance" })
        {
            Assert.DoesNotContain(internalTerm, serializedSnapshot, StringComparison.OrdinalIgnoreCase);
        }

        await hostConnection.StopAsync();
        var recoveredEvent = NewCompletion<GameSnapshot>();
        var reattached = CreateHubConnection();
        reattached.On<GameSnapshot>("GameSnapshot", snapshot => recoveredEvent.TrySetResult(snapshot));
        await reattached.StartAsync();
        await reattached.InvokeAsync<RoomSnapshot>("AttachSession", room.PlayerSessionToken);
        var recovered = await recoveredEvent.Task.WaitAsync(EventTimeout);
        Assert.Equal(3, recovered.Revision);
        Assert.NotNull(recovered.Combat?.Pending);
        Assert.True(factory.Services.GetRequiredService<IGameStateStore>().TryGet(room.RoomId, out var canonical));
        Assert.Equal(3, canonical!.Revision);
        var canonicalCombat = Assert.IsType<CombatSession>(canonical.Combat);
        Assert.Equal(1, canonicalCombat.Round);
        Assert.Equal(currentActor, canonicalCombat.Order[canonicalCombat.TurnIndex].Value);
        Assert.Equal(pendingExchangeId, canonicalCombat.PendingExchange!.ExchangeId);
        Assert.Null(canonicalCombat.LastExchange);
        Assert.Equal(actionCounts, canonicalCombat.ActionCounts);
        Assert.Equal(responseCounts, canonicalCombat.ResponseCounts);
        Assert.Equal(JsonSerializer.Serialize(GameProjection.Build(canonical, room.PlayerId)), JsonSerializer.Serialize(recovered));
        await reattached.StopAsync();
    }

    [Fact]
    public async Task InternalCombatDamage_CommitsBeforeOneViewerSnapshot_ReplayAndCrossRoomStaySilent_AndReconnectRecovers()
    {
        var room = await CreateRoomAsync("Host", 4);
        var member = await JoinRoomAsync(room.InviteCode, "Member");
        var observer = await JoinRoomAsync(room.InviteCode, "Observer");
        var otherRoom = await CreateRoomAsync("Other Host", 1);
        using var initialize = await PostAuthorizedAsync(
            $"/api/rooms/{room.RoomId}/game/initialize", room.PlayerSessionToken, new
            {
                characters = new[]
                {
                    new { playerId = room.PlayerId, name = "Host", checkValues = new Dictionary<string, int> { ["dex"] = 80, ["fighting_brawl"] = 55, ["dodge"] = 45, ["str"] = 60, ["siz"] = 50 }, health = new { currentHp = 12, maxHp = 12, con = 60 } },
                    new { playerId = member.PlayerId, name = "Member", checkValues = new Dictionary<string, int> { ["dex"] = 75, ["fighting_brawl"] = 50, ["dodge"] = 40, ["str"] = 60, ["siz"] = 50 }, health = new { currentHp = 12, maxHp = 12, con = 60 } },
                    new { playerId = observer.PlayerId, name = "Observer", checkValues = new Dictionary<string, int> { ["dex"] = 65, ["fighting_brawl"] = 45, ["dodge"] = 35, ["str"] = 60, ["siz"] = 50 }, health = new { currentHp = 12, maxHp = 12, con = 60 } }
                }
            });
        Assert.Equal(HttpStatusCode.Created, initialize.StatusCode);
        var initialized = Assert.IsType<GameSnapshot>(await initialize.Content.ReadFromJsonAsync<GameSnapshot>());
        var hostCharacterId = initialized.Characters.Single(character => character.OwnerPlayerId == room.PlayerId).CharacterId;
        var memberCharacterId = initialized.Characters.Single(character => character.OwnerPlayerId == member.PlayerId).CharacterId;
        var coordinator = Assert.IsType<GameCoordinator>(factory.Services.GetRequiredService<IGameCoordinator>());
        await InvokeInternalCombatAsync(
            coordinator,
            "StartCombatAsync",
            room.RoomId,
            room.PlayerId,
            1L,
            new[] { hostCharacterId, memberCharacterId },
            CreateOpponentDefinitions(coordinator));
        var stateStore = factory.Services.GetRequiredService<IGameStateStore>();
        var seeded = SeedPendingDamageDisposition(
            stateStore,
            room.RoomId,
            "opponent:0",
            "character:" + hostCharacterId);
        var expectedRevision = seeded.State.Revision + 1;

        var disconnectedHost = await AttachAsync(room.PlayerSessionToken);
        await disconnectedHost.StopAsync();
        var memberConnection = await AttachAsync(member.PlayerSessionToken);
        var observerConnection = await AttachAsync(observer.PlayerSessionToken);
        var otherRoomConnection = await AttachAsync(otherRoom.PlayerSessionToken);
        var memberUpdate = NewCompletion<(GameSnapshot Snapshot, bool Committed)>();
        var observerUpdate = NewCompletion<(GameSnapshot Snapshot, bool Committed)>();
        var duplicateDelivery = NewCompletion<GameSnapshot>();
        var crossRoomLeak = NewCompletion<GameSnapshot>();
        var memberDeliveryCount = 0;
        var observerDeliveryCount = 0;
        memberConnection.On<GameSnapshot>("GameSnapshot", snapshot =>
        {
            if (snapshot.Revision != expectedRevision)
            {
                return;
            }

            var deliveryNumber = Interlocked.Increment(ref memberDeliveryCount);
            var committed = stateStore.TryGet(room.RoomId, out var state)
                && state?.Revision == snapshot.Revision
                && state.Combat!.DamageDispositions[seeded.ExchangeId].Status == DamageDispositionStatus.Consumed;
            if (deliveryNumber == 1)
            {
                memberUpdate.TrySetResult((snapshot, committed));
            }
            else
            {
                duplicateDelivery.TrySetResult(snapshot);
            }
        });
        observerConnection.On<GameSnapshot>("GameSnapshot", snapshot =>
        {
            if (snapshot.Revision != expectedRevision)
            {
                return;
            }

            var deliveryNumber = Interlocked.Increment(ref observerDeliveryCount);
            var committed = stateStore.TryGet(room.RoomId, out var state)
                && state?.Revision == snapshot.Revision
                && state.Combat!.DamageDispositions[seeded.ExchangeId].Status == DamageDispositionStatus.Consumed;
            if (deliveryNumber == 1)
            {
                observerUpdate.TrySetResult((snapshot, committed));
            }
            else
            {
                duplicateDelivery.TrySetResult(snapshot);
            }
        });
        otherRoomConnection.On<GameSnapshot>("GameSnapshot", snapshot => crossRoomLeak.TrySetResult(snapshot));

        var consumed = await InvokeInternalCombatAsync(
            coordinator,
            "ResolveCombatDamageAsync",
            room.RoomId,
            seeded.State.Revision,
            seeded.ExchangeId);
        Assert.True(ReadBooleanProperty(consumed, "Changed"));
        var memberObserved = await memberUpdate.Task.WaitAsync(EventTimeout);
        var observerObserved = await observerUpdate.Task.WaitAsync(EventTimeout);
        Assert.True(memberObserved.Committed);
        Assert.True(observerObserved.Committed);
        Assert.Equal(1, Volatile.Read(ref memberDeliveryCount));
        Assert.Equal(1, Volatile.Read(ref observerDeliveryCount));
        Assert.Null(memberObserved.Snapshot.Characters.Single(character => character.CharacterId == hostCharacterId).Health);
        Assert.Equal(12, memberObserved.Snapshot.Characters.Single(character => character.CharacterId == memberCharacterId).Health!.CurrentHp);
        Assert.False(memberObserved.Snapshot.Combat!.LastExchange!.DispositionPending);
        Assert.Equal(seeded.ExchangeId, memberObserved.Snapshot.Combat.LastDamage!.ExchangeId);
        Assert.True(memberObserved.Snapshot.Combat!.LastDamage!.TargetDefeated);
        Assert.Equal("character:" + memberCharacterId, memberObserved.Snapshot.Combat.CurrentActorParticipantId);
        Assert.Null(observerObserved.Snapshot.Combat);

        var replay = await InvokeInternalCombatAsync(
            coordinator,
            "ResolveCombatDamageAsync",
            room.RoomId,
            seeded.State.Revision,
            seeded.ExchangeId);
        Assert.False(ReadBooleanProperty(replay, "Changed"));
        await AssertNoEventWithinAsync(duplicateDelivery.Task);
        await AssertNoEventWithinAsync(crossRoomLeak.Task);

        Assert.True(stateStore.TryGet(room.RoomId, out var beforeAttach));
        var retainedResult = beforeAttach!.Combat!.DamageDispositions[seeded.ExchangeId].Result;
        var reattachedEvent = NewCompletion<GameSnapshot>();
        var reattached = CreateHubConnection();
        reattached.On<GameSnapshot>("GameSnapshot", snapshot => reattachedEvent.TrySetResult(snapshot));
        await reattached.StartAsync();
        await reattached.InvokeAsync<RoomSnapshot>("AttachSession", room.PlayerSessionToken);
        var recovered = await reattachedEvent.Task.WaitAsync(EventTimeout);
        Assert.True(stateStore.TryGet(room.RoomId, out var afterAttach));
        Assert.Same(beforeAttach, afterAttach);
        Assert.Same(retainedResult, afterAttach!.Combat!.DamageDispositions[seeded.ExchangeId].Result);
        Assert.Equal(expectedRevision, recovered.Revision);
        var recoveredHealth = recovered.Characters.Single(character => character.CharacterId == hostCharacterId).Health;
        Assert.Equal(0, recoveredHealth!.CurrentHp);
        Assert.True(recoveredHealth.Dead);
        Assert.True(recovered.Combat!.LastDamage!.TargetDefeated);
        Assert.Equal(seeded.ExchangeId, recovered.Combat.LastDamage.ExchangeId);
        Assert.Equal("character:" + memberCharacterId, recovered.Combat.CurrentActorParticipantId);
        Assert.Equal(afterAttach.Combat.Order.Select(participant => participant.Value), recovered.Combat.Participants.Select(participant => participant.ParticipantId));
        var recoveredJson = JsonSerializer.Serialize(recovered);
        Assert.DoesNotContain("WeaponResult", recoveredJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("DamageBonusResult", recoveredJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("EventKey", recoveredJson, StringComparison.OrdinalIgnoreCase);
        await reattached.StopAsync();
    }

    [Fact]
    public async Task PlayerCombatContinuation_MeleeNpcDamage_PublishesBeginResolveDamageAndContinuationInRevisionOrder()
    {
        var delivery = await RunNpcMeleeAttackAsync([1, 100], [2]);

        AssertDeliveryRevisions(delivery, [3L, 4L, 5L, 6L]);
        AssertMeleeThenNpcBegin(delivery, damage: true);
    }

    [Fact]
    public async Task PlayerPassThenNpcBegin_PublishesNPlusOneThenNPlusTwoExactlyOnce()
    {
        using var isolatedFactory = CreateDeterministicFactory([], []);
        var setup = await CreatePlayerCombatSetupAsync(isolatedFactory, includeSecondInvestigator: false);
        var notifier = isolatedFactory.Services.GetRequiredService<CommitTrackingGameRealtimeNotifier>();
        var publicationBaseline = notifier.GetPublishedRevisions().Count;
        var actorConnection = await AttachAsync(setup.Room.PlayerSessionToken, isolatedFactory);
        var observerConnection = await AttachAsync(setup.Observer.PlayerSessionToken, isolatedFactory);
        var actorSnapshots = new ConcurrentQueue<GameSnapshot>();
        var observerSnapshots = new ConcurrentQueue<GameSnapshot>();
        var actorComplete = NewCompletion();
        var observerComplete = NewCompletion();

        Register(actorConnection, actorSnapshots, actorComplete);
        Register(observerConnection, observerSnapshots, observerComplete);

        using var response = await PostAuthorizedAsync(
            $"/api/rooms/{setup.Room.RoomId}/game/combat/pass",
            setup.Room.PlayerSessionToken,
            new
            {
                expectedGameRevision = 2,
                actorCharacterId = setup.ActorCharacterId
            },
            isolatedFactory);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var httpSnapshot = Assert.IsType<GameSnapshot>(await response.Content.ReadFromJsonAsync<GameSnapshot>());

        await Task.WhenAll(
            actorComplete.Task.WaitAsync(EventTimeout),
            observerComplete.Task.WaitAsync(EventTimeout));

        Assert.Equal(4, httpSnapshot.Revision);
        Assert.Equal([3L, 4L], actorSnapshots.Select(snapshot => snapshot.Revision));
        Assert.Equal([3L, 4L], observerSnapshots.Select(snapshot => snapshot.Revision));
        Assert.All(actorSnapshots, snapshot => Assert.NotNull(snapshot.Combat));
        Assert.All(observerSnapshots, snapshot => Assert.Null(snapshot.Combat));

        var publishedRevisions = notifier.GetPublishedRevisions().Skip(publicationBaseline).ToArray();
        Assert.Equal([3L, 4L], publishedRevisions);
        Assert.Equal(2, publishedRevisions.Length);

        foreach (var snapshot in actorSnapshots.Concat(observerSnapshots))
        {
            var json = JsonSerializer.Serialize(snapshot);
            foreach (var forbidden in new[]
            {
                "NpcResponsePolicy", "ResponseAllowance", "AttackerCheck", "DefenderCheck",
                "RawRolls", "DamageDispositions", "DyingSchedule", "History", "SourceId", "Provenance"
            })
            {
                Assert.DoesNotContain(forbidden, json, StringComparison.OrdinalIgnoreCase);
            }
        }

        void Register(
            HubConnection connection,
            ConcurrentQueue<GameSnapshot> snapshots,
            TaskCompletionSource completion)
        {
            connection.On<GameSnapshot>("GameSnapshot", snapshot =>
            {
                if (snapshot.Revision < 3)
                {
                    return;
                }

                snapshots.Enqueue(snapshot);
                if (snapshots.Count >= 2)
                {
                    completion.TrySetResult();
                }
            });
        }
    }

    [Fact]
    public async Task PlayerCombatContinuation_MeleeNpcNoDamage_PublishesBeginResolveAndContinuationExactlyOnce()
    {
        var delivery = await RunNpcMeleeAttackAsync([100, 1], []);

        AssertDeliveryRevisions(delivery, [3L, 4L, 5L]);
        AssertMeleeThenNpcBegin(delivery, damage: false);
    }

    [Fact]
    public async Task PlayerCombatContinuation_HumanBeginPublishesThePendingExchangeToAllViewersOnce()
    {
        using var app = CreateDeterministicFactory([], [], ObserveContinuation);
        var setup = await CreatePlayerCombatSetupAsync(app, includeSecondInvestigator: true);
        var delivery = await BeginNpcAttackAgainstDefenderAsync(app, setup);

        AssertDeliveryRevisions(delivery, [4L, 5L]);
        Assert.Equal(delivery.ExchangeId, delivery.Defender[^1].Snapshot.Combat!.ViewerActions!.PendingResponse!.ExchangeId);
        Assert.Null(delivery.Actor[^1].Snapshot.Combat!.ViewerActions);
        Assert.Null(delivery.Nonparticipant[^1].Snapshot.Combat);
        var continuation = Assert.IsType<ObservedContinuation>(app.Services.GetRequiredService<ICombatContinuationCoordinator>());
        Assert.Equal(2, continuation.Entries.Count);
        var entry = continuation.Entries[^1];
        Assert.Same(app.Services.GetRequiredService<CommitTrackingGameRealtimeNotifier>().GetCommittedState(4), entry);
        var outcome = continuation.Outcomes[^1];
        Assert.Same(app.Services.GetRequiredService<CommitTrackingGameRealtimeNotifier>().GetCommittedState(5), outcome.State);
        Assert.Equal(CombatContinuationStatus.WaitingForPlayerResponse, outcome.Status);
        Assert.Equal(1, outcome.AutomaticActions);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PlayerCombatContinuation_RespondToHumanPublishesResolveAndOptionalDamage(bool damage)
    {
        using var app = CreateDeterministicFactory(damage ? [1, 100] : [100, 1], damage ? [2] : []);
        var setup = await CreatePlayerCombatSetupAsync(app, includeSecondInvestigator: true);
        var begin = await BeginNpcAttackAgainstDefenderAsync(app, setup);
        AssertDeliveryRevisions(begin, [4L, 5L]);

        var delivery = await ObserveCombatIntentAsync(app, setup, 5, "respond",
            setup.Defender.PlayerSessionToken,
            new { expectedGameRevision = 5, exchangeId = begin.ExchangeId, response = "dodge" },
            damage ? 2 : 1);

        AssertDeliveryRevisions(delivery, damage ? [6L, 7L] : [6L], defenderRequested: true);
        Assert.All(delivery.Defender, item => Assert.Null(item.Snapshot.Combat!.Pending));
        Assert.Equal(damage, delivery.Defender[0].Snapshot.Combat!.LastExchange!.DispositionPending);
        Assert.False(delivery.HttpSnapshot.Combat!.LastExchange!.DispositionPending);
        Assert.Equal(
            damage ? $"character:{setup.ActorCharacterId}" : $"character:{setup.DefenderCharacterId}",
            delivery.HttpSnapshot.Combat.CurrentActorParticipantId);
        Assert.Equal(!damage, delivery.HttpSnapshot.Combat.ViewerActions is not null);
        if (damage)
        {
            Assert.Equal($"character:{setup.DefenderCharacterId}", delivery.HttpSnapshot.Combat.LastDamage!.TargetParticipantId);
            var defender = Assert.Single(delivery.HttpSnapshot.Characters, character =>
                character.CharacterId == setup.DefenderCharacterId);
            Assert.True(defender.Health!.CurrentHp < 12);
        }
        else
        {
            Assert.Null(delivery.HttpSnapshot.Combat.LastDamage);
        }
    }

    [Fact]
    public async Task PlayerCombatContinuation_RespondFightBackDefeatsNpcAndWrapsOnce()
    {
        using var app = CreateDeterministicFactory([100, 1], [3]);
        var setup = await CreatePlayerCombatSetupAsync(app, includeSecondInvestigator: true, npcDex: 60, npcHp: 2);
        var npcBegin = await BeginNpcAttackAgainstDefenderAsync(app, setup);
        AssertDeliveryRevisions(npcBegin, [4L, 5L]);
        Assert.Equal("opponent:0", npcBegin.Actor[^1].Snapshot.Combat!.CurrentActorParticipantId);
        Assert.Null(npcBegin.Actor[^1].Snapshot.Combat!.ViewerActions);
        Assert.Equal(npcBegin.ExchangeId, npcBegin.Defender[^1].Snapshot.Combat!.ViewerActions!.PendingResponse!.ExchangeId);

        var delivery = await ObserveCombatIntentAsync(app, setup, 5, "respond", setup.Defender.PlayerSessionToken,
            new { expectedGameRevision = 5, exchangeId = npcBegin.ExchangeId, response = "fight_back" }, 2);

        AssertDeliveryRevisions(delivery, [6L, 7L], defenderRequested: true);
        Assert.Null(npcBegin.Defender[^1].Snapshot.Combat!.EndReason);
        Assert.Null(delivery.Defender[0].Snapshot.Combat!.EndReason);
        Assert.False(delivery.HttpSnapshot.Combat!.Active);
        Assert.Equal("opposition_defeated", delivery.HttpSnapshot.Combat.EndReason);
        Assert.Null(delivery.HttpSnapshot.Combat.CurrentActorParticipantId);
        Assert.All(delivery.HttpSnapshot.Combat.Participants, participant => Assert.False(participant.Current));
        Assert.Null(delivery.HttpSnapshot.Combat.ViewerActions);
        Assert.Equal("opposition_defeated", delivery.Defender[^1].Snapshot.Combat!.EndReason);
        Assert.Null(delivery.Defender[^1].Snapshot.Combat!.CurrentActorParticipantId);
        Assert.All(delivery.Defender[^1].Snapshot.Combat!.Participants, participant => Assert.False(participant.Current));
        Assert.Null(delivery.Defender[^1].Snapshot.Combat!.ViewerActions);
        Assert.Equal("opposition_defeated", delivery.Actor[^1].Snapshot.Combat!.EndReason);
        Assert.Null(delivery.Actor[^1].Snapshot.Combat!.CurrentActorParticipantId);
        Assert.All(delivery.Actor[^1].Snapshot.Combat!.Participants, participant => Assert.False(participant.Current));
        Assert.Null(delivery.Actor[^1].Snapshot.Combat!.ViewerActions);
        Assert.True(app.Services.GetRequiredService<IGameStateStore>().TryGet(setup.Room.RoomId, out var endedState));
        Assert.Equal("opposition_defeated", endedState!.Combat!.EndReason);
        Assert.True(delivery.HttpSnapshot.Combat.LastDamage!.TargetDefeated);
        Assert.Equal("opponent:0", delivery.HttpSnapshot.Combat.LastDamage.TargetParticipantId);
        Assert.Equal(npcBegin.ExchangeId, delivery.HttpSnapshot.Combat.LastDamage.ExchangeId);
        Assert.Null(delivery.HttpSnapshot.Combat.Pending);

        var dice = Assert.IsType<SequenceDiceRoller>(app.Services.GetRequiredService<IDiceRoller>());
        var percentileBeforeRead = dice.PercentileCalls;
        var genericBeforeRead = dice.GenericCalls;
        var tracker = app.Services.GetRequiredService<CommitTrackingGameRealtimeNotifier>();
        var publicationsBeforeRead = tracker.GetPublishedRevisions().ToArray();

        using var getRequest = new HttpRequestMessage(HttpMethod.Get, $"/api/rooms/{setup.Room.RoomId}/game");
        getRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", setup.Defender.PlayerSessionToken);
        using var getResponse = await app.CreateClient().SendAsync(getRequest);
        Assert.Equal(HttpStatusCode.OK, getResponse.StatusCode);
        var httpGetSnapshot = Assert.IsType<GameSnapshot>(await getResponse.Content.ReadFromJsonAsync<GameSnapshot>());

        var reconnectConnection = CreateHubConnection(app);
        var reconnectSnapshotTask = NewCompletion<GameSnapshot>();
        reconnectConnection.On<GameSnapshot>("GameSnapshot", snapshot => reconnectSnapshotTask.TrySetResult(snapshot));
        await reconnectConnection.StartAsync();
        await reconnectConnection.InvokeAsync<RoomSnapshot>("AttachSession", setup.Defender.PlayerSessionToken);
        var reconnectSnapshot = await reconnectSnapshotTask.Task.WaitAsync(EventTimeout);

        var expectedOwnerJson = JsonSerializer.Serialize(delivery.HttpSnapshot);
        Assert.Equal(expectedOwnerJson, JsonSerializer.Serialize(delivery.Defender[^1].Snapshot));
        Assert.Equal(expectedOwnerJson, JsonSerializer.Serialize(httpGetSnapshot));
        Assert.Equal(expectedOwnerJson, JsonSerializer.Serialize(reconnectSnapshot));
        Assert.True(app.Services.GetRequiredService<IGameStateStore>().TryGet(setup.Room.RoomId, out var stateAfterRead));
        Assert.Same(endedState, stateAfterRead);
        Assert.Equal(publicationsBeforeRead, tracker.GetPublishedRevisions());
        Assert.Equal(percentileBeforeRead, dice.PercentileCalls);
        Assert.Equal(genericBeforeRead, dice.GenericCalls);
    }

    [Theory]
    [InlineData(null, 12)]
    [InlineData(CombatDamageOutcome.TargetAlreadyIneligible, 12)]
    [InlineData(CombatDamageOutcome.Applied, 12)]
    [InlineData(CombatDamageOutcome.Applied, 2)]
    public async Task PlayerCombatContinuation_LastInvestigatorDiesAtRoundWrap(
        CombatDamageOutcome? damageOutcome,
        int npcHp)
    {
        var fightBack = damageOutcome == CombatDamageOutcome.Applied;
        using var app = CreateDeterministicFactory(
            damageOutcome == CombatDamageOutcome.TargetAlreadyIneligible ? [100, 1, 1, 100, 100] : [100, 1, 100, 1, 100],
            fightBack ? [2] : [],
            ObserveContinuation);
        var setup = await CreatePlayerCombatSetupAsync(app, includeSecondInvestigator: false, npcHp: npcHp, actorStartsDying: true);
        var tracker = app.Services.GetRequiredService<CommitTrackingGameRealtimeNotifier>();
        var baseline = tracker.GetPublishedRevisions().Count;
        var combatPath = $"/api/rooms/{setup.Room.RoomId}/game/combat";
        string token = setup.Room.PlayerSessionToken;

        var firstBegin = await PassAsync(3, 5);
        using var firstResponse = await PostAuthorizedAsync($"{combatPath}/respond", token,
            new { expectedGameRevision = 5, exchangeId = firstBegin.ExchangeId, response = "dodge" }, app);
        Assert.Equal(HttpStatusCode.OK, firstResponse.StatusCode);
        var firstWrap = Assert.IsType<MultiplayerGameState>(tracker.GetCommittedState(6));
        Assert.Equal(2, firstWrap.Combat!.Round);
        Assert.True(firstWrap.Combat.Active);
        Assert.True(firstWrap.Characters.Single(character => character.CharacterId == setup.ActorCharacterId).Health.Dying);

        var secondBegin = await PassAsync(6, 8);
        var finalRevision = damageOutcome is null ? 9L : 10L;
        var ownerLiveConnection = CreateHubConnection(app);
        var livePreFinalSnapshotTask = damageOutcome is not null ? NewCompletion<GameSnapshot>() : null;
        var liveFinalSnapshotTask = NewCompletion<GameSnapshot>();
        ownerLiveConnection.On<GameSnapshot>("GameSnapshot", live =>
        {
            if (livePreFinalSnapshotTask is not null && live.Revision == 9)
            {
                livePreFinalSnapshotTask.TrySetResult(live);
            }

            if (live.Revision == finalRevision)
            {
                liveFinalSnapshotTask.TrySetResult(live);
            }
        });
        await ownerLiveConnection.StartAsync();
        await ownerLiveConnection.InvokeAsync<RoomSnapshot>("AttachSession", token);

        var observerLiveConnection = CreateHubConnection(app);
        var observerFinalSnapshotTask = NewCompletion<GameSnapshot>();
        observerLiveConnection.On<GameSnapshot>("GameSnapshot", live =>
        {
            if (live.Revision == finalRevision)
            {
                observerFinalSnapshotTask.TrySetResult(live);
            }
        });
        await observerLiveConnection.StartAsync();
        await observerLiveConnection.InvokeAsync<RoomSnapshot>("AttachSession", setup.Observer.PlayerSessionToken);

        using var secondResponse = await PostAuthorizedAsync($"{combatPath}/respond", token,
            new { expectedGameRevision = 8, exchangeId = secondBegin.ExchangeId, response = fightBack ? "fight_back" : "dodge" }, app);

        var resolved = Assert.IsType<MultiplayerGameState>(tracker.GetCommittedState(9));
        var resolvedCombat = Assert.IsType<CombatSession>(resolved.Combat);
        Assert.Equal(3, resolvedCombat.Round);
        Assert.Null(resolvedCombat.PendingExchange);
        Assert.True(resolved.Characters.Single(character => character.CharacterId == setup.ActorCharacterId).Health.Dead);
        Assert.DoesNotContain(resolvedCombat.Participants, participant => participant.Side == "investigator" && participant.Active);
        Assert.DoesNotContain(setup.ActorCharacterId, resolvedCombat.DyingSchedule.Keys);
        if (damageOutcome is not null)
        {
            Assert.True(resolvedCombat.Active);
            Assert.Equal(DamageDispositionStatus.Pending, Assert.Single(resolvedCombat.DamageDispositions).Value.Status);
        }
        else
        {
            Assert.Empty(resolvedCombat.DamageDispositions);
        }

        var final = Assert.IsType<MultiplayerGameState>(tracker.GetCommittedState(finalRevision));
        var finalCombat = Assert.IsType<CombatSession>(final.Combat);
        Assert.True(secondResponse.StatusCode == HttpStatusCode.OK,
            $"Respond returned {(int)secondResponse.StatusCode}: {await secondResponse.Content.ReadAsStringAsync()}. " +
            $"Revision {finalRevision}, round {finalCombat.Round}, Combat.Active={finalCombat.Active}.");
        Assert.False(finalCombat.Active);
        Assert.Equal("investigators_defeated", finalCombat.EndReason);
        Assert.NotNull(finalCombat.EndedAt);
        Assert.Equal(3, finalCombat.Round);
        Assert.Null(finalCombat.PendingExchange);

        if (damageOutcome is not null)
        {
            var consumed = Assert.Single(finalCombat.DamageDispositions);
            Assert.Equal(secondBegin.ExchangeId, consumed.Key);
            Assert.Equal(DamageDispositionStatus.Consumed, consumed.Value.Status);
            Assert.Equal(damageOutcome.Value, consumed.Value.Result!.Outcome);
            Assert.Equal(fightBack ? 2 : 0, consumed.Value.Result.NetDamage);
            if (fightBack)
            {
                var npc = Assert.Single(finalCombat.Participants, participant => participant.ParticipantId.Value == "opponent:0");
                Assert.Equal(npcHp - 2, npc.OpponentVitality!.CurrentHp);
                Assert.Equal(npcHp > 2, npc.Active);
                Assert.Equal(npcHp == 2, consumed.Value.Result.TargetDefeated);
            }

            var replay = await app.Services.GetRequiredService<IInternalCombatResolutionCoordinator>()
                .ResolveCombatDamageAsync(new ResolveCombatDamageCommand(setup.Room.RoomId, 9, secondBegin.ExchangeId));
            Assert.True(replay.IsSuccess);
            Assert.False(replay.Changed);
            Assert.Same(final, replay.Value!.State);
            Assert.Same(consumed.Value.Result, replay.Value.Damage);
        }

        var snapshot = Assert.IsType<GameSnapshot>(await secondResponse.Content.ReadFromJsonAsync<GameSnapshot>());
        Assert.Equal(finalRevision, snapshot.Revision);
        Assert.False(snapshot.Combat!.Active);
        Assert.Equal("investigators_defeated", snapshot.Combat.EndReason);
        Assert.Null(snapshot.Combat.CurrentActorParticipantId);
        Assert.All(snapshot.Combat.Participants, participant => Assert.False(participant.Current));
        Assert.Null(snapshot.Combat.ViewerActions);
        Assert.Null(snapshot.Combat.Pending);

        if (livePreFinalSnapshotTask is not null)
        {
            var livePreFinalSnapshot = await livePreFinalSnapshotTask.Task.WaitAsync(EventTimeout);
            Assert.True(livePreFinalSnapshot.Combat!.Active);
            Assert.Null(livePreFinalSnapshot.Combat.EndReason);
        }

        var liveFinalSnapshot = await liveFinalSnapshotTask.Task.WaitAsync(EventTimeout);
        var observerFinalSnapshot = await observerFinalSnapshotTask.Task.WaitAsync(EventTimeout);
        Assert.Null(observerFinalSnapshot.Combat);

        using var getRequest = new HttpRequestMessage(HttpMethod.Get, $"/api/rooms/{setup.Room.RoomId}/game");
        getRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var getResponse = await app.CreateClient().SendAsync(getRequest);
        Assert.Equal(HttpStatusCode.OK, getResponse.StatusCode);
        var httpGetSnapshot = Assert.IsType<GameSnapshot>(await getResponse.Content.ReadFromJsonAsync<GameSnapshot>());

        var reconnectConnection = CreateHubConnection(app);
        var reconnectSnapshotTask = NewCompletion<GameSnapshot>();
        reconnectConnection.On<GameSnapshot>("GameSnapshot", reconnect => reconnectSnapshotTask.TrySetResult(reconnect));
        await reconnectConnection.StartAsync();
        await reconnectConnection.InvokeAsync<RoomSnapshot>("AttachSession", token);
        var reconnectSnapshot = await reconnectSnapshotTask.Task.WaitAsync(EventTimeout);

        var expectedOwnerJson = JsonSerializer.Serialize(snapshot);
        Assert.Equal(expectedOwnerJson, JsonSerializer.Serialize(liveFinalSnapshot));
        Assert.Equal(expectedOwnerJson, JsonSerializer.Serialize(httpGetSnapshot));
        Assert.Equal(expectedOwnerJson, JsonSerializer.Serialize(reconnectSnapshot));
        Assert.True(app.Services.GetRequiredService<IGameStateStore>().TryGet(setup.Room.RoomId, out var stateAfterReads));
        Assert.Same(final, stateAfterReads);

        Assert.Equal(damageOutcome is null ? [4L, 5L, 6L, 7L, 8L, 9L] : new[] { 4L, 5L, 6L, 7L, 8L, 9L, 10L },
            tracker.GetPublishedRevisions().Skip(baseline));
        var continuation = Assert.IsType<ObservedContinuation>(app.Services.GetRequiredService<ICombatContinuationCoordinator>());
        Assert.Same(final, continuation.Entries[^1]);
        var outcome = continuation.Outcomes[^1];
        Assert.Equal(CombatContinuationStatus.CombatEnded, outcome.Status);
        Assert.Equal(0, outcome.AutomaticActions);
        Assert.Same(final, outcome.State);
        var dice = Assert.IsType<SequenceDiceRoller>(app.Services.GetRequiredService<IDiceRoller>());
        Assert.Equal(5, dice.PercentileCalls);
        Assert.Equal(fightBack ? 1 : 0, dice.GenericCalls);

        async Task<PendingCombatExchange> PassAsync(long expectedRevision, long beginRevision)
        {
            using var response = await PostAuthorizedAsync($"{combatPath}/pass", token,
                new { expectedGameRevision = expectedRevision, actorCharacterId = setup.ActorCharacterId }, app);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var begin = Assert.IsType<MultiplayerGameState>(tracker.GetCommittedState(beginRevision));
            return Assert.IsType<PendingCombatExchange>(begin.Combat!.PendingExchange);
        }
    }

    [Fact]
    public async Task CombatTermination_NonParticipatingHostReceivesIdenticalTerminalObserverProjectionAcrossSignalRHttpAndReconnect()
    {
        using var app = CreateDeterministicFactory([45, 90], [3]);
        var room = await CreateRoomAsync("Host", 4, app);
        var member = await JoinRoomAsync(room.InviteCode, "Member", app);
        var observer = await JoinRoomAsync(room.InviteCode, "Observer", app);
        using var initResponse = await PostAuthorizedAsync(
            $"/api/rooms/{room.RoomId}/game/initialize",
            room.PlayerSessionToken,
            new
            {
                characters = new[]
                {
                    new
                    {
                        playerId = member.PlayerId,
                        name = "Member Investigator",
                        checkValues = new Dictionary<string, int>
                        {
                            ["spotHidden"] = 60,
                            ["dex"] = 80,
                            ["fighting_brawl"] = 80,
                            ["dodge"] = 40,
                            ["str"] = 55,
                            ["siz"] = 55
                        },
                        health = new { currentHp = 12, maxHp = 12, con = 60 }
                    }
                }
            },
            app);
        Assert.Equal(HttpStatusCode.Created, initResponse.StatusCode);
        var initialized = Assert.IsType<GameSnapshot>(await initResponse.Content.ReadFromJsonAsync<GameSnapshot>());
        var memberCharacterId = initialized.Characters.Single(character => character.OwnerPlayerId == member.PlayerId).CharacterId;

        var coordinator = app.Services.GetRequiredService<GameCoordinator>();
        var opponent = Assert.Single((OpponentDefinition[])CreateOpponentDefinitions(coordinator));
        var started = await coordinator.StartCombatAsync(new StartCombatCommand(
            room.RoomId,
            room.PlayerId,
            initialized.Revision,
            [memberCharacterId],
            [opponent with { Dex = 50, CurrentHp = 2, MaxHp = 2 }])
        {
            EncounterId = "warehouse-ambush"
        });
        Assert.True(started.IsSuccess, started.Error?.ToString());

        var hostLiveConnection = CreateHubConnection(app);
        var hostTerminalTask = NewCompletion<GameSnapshot>();
        hostLiveConnection.On<GameSnapshot>("GameSnapshot", live =>
        {
            if (live.Revision == 5)
            {
                hostTerminalTask.TrySetResult(live);
            }
        });
        await hostLiveConnection.StartAsync();
        await hostLiveConnection.InvokeAsync<RoomSnapshot>("AttachSession", room.PlayerSessionToken);

        var observerLiveConnection = CreateHubConnection(app);
        var observerTerminalTask = NewCompletion<GameSnapshot>();
        observerLiveConnection.On<GameSnapshot>("GameSnapshot", live =>
        {
            if (live.Revision == 5)
            {
                observerTerminalTask.TrySetResult(live);
            }
        });
        await observerLiveConnection.StartAsync();
        await observerLiveConnection.InvokeAsync<RoomSnapshot>("AttachSession", observer.PlayerSessionToken);

        using var attackResponse = await PostAuthorizedAsync(
            $"/api/rooms/{room.RoomId}/game/combat/melee-attack",
            member.PlayerSessionToken,
            new
            {
                expectedGameRevision = started.Value!.State.Revision,
                actorCharacterId = memberCharacterId,
                targetParticipantId = "opponent:0"
            },
            app);
        Assert.Equal(HttpStatusCode.OK, attackResponse.StatusCode);
        var memberHttpSnapshot = Assert.IsType<GameSnapshot>(await attackResponse.Content.ReadFromJsonAsync<GameSnapshot>());
        Assert.Equal(5, memberHttpSnapshot.Revision);
        Assert.False(memberHttpSnapshot.Combat!.Active);
        Assert.Equal("opposition_defeated", memberHttpSnapshot.Combat.EndReason);
        Assert.Null(memberHttpSnapshot.Combat.CurrentActorParticipantId);
        Assert.All(memberHttpSnapshot.Combat.Participants, participant => Assert.False(participant.Current));
        Assert.Null(memberHttpSnapshot.Combat.ViewerActions);

        var liveHostSnapshot = await hostTerminalTask.Task.WaitAsync(EventTimeout);
        var liveObserverSnapshot = await observerTerminalTask.Task.WaitAsync(EventTimeout);
        Assert.Null(liveObserverSnapshot.Combat);

        Assert.True(app.Services.GetRequiredService<IGameStateStore>().TryGet(room.RoomId, out var committedEnded));
        var dice = Assert.IsType<SequenceDiceRoller>(app.Services.GetRequiredService<IDiceRoller>());
        Assert.Equal(2, dice.PercentileCalls);
        Assert.Equal(1, dice.GenericCalls);

        using var getRequest = new HttpRequestMessage(HttpMethod.Get, $"/api/rooms/{room.RoomId}/game");
        getRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", room.PlayerSessionToken);
        using var getResponse = await app.CreateClient().SendAsync(getRequest);
        Assert.Equal(HttpStatusCode.OK, getResponse.StatusCode);
        var httpGetHostSnapshot = Assert.IsType<GameSnapshot>(await getResponse.Content.ReadFromJsonAsync<GameSnapshot>());

        var hostReconnectConnection = CreateHubConnection(app);
        var hostReconnectTask = NewCompletion<GameSnapshot>();
        hostReconnectConnection.On<GameSnapshot>("GameSnapshot", reconnect => hostReconnectTask.TrySetResult(reconnect));
        await hostReconnectConnection.StartAsync();
        await hostReconnectConnection.InvokeAsync<RoomSnapshot>("AttachSession", room.PlayerSessionToken);
        var reconnectHostSnapshot = await hostReconnectTask.Task.WaitAsync(EventTimeout);

        var expectedHostJson = JsonSerializer.Serialize(liveHostSnapshot);
        Assert.Equal(expectedHostJson, JsonSerializer.Serialize(httpGetHostSnapshot));
        Assert.Equal(expectedHostJson, JsonSerializer.Serialize(reconnectHostSnapshot));
        Assert.Null(liveHostSnapshot.LastCheck);
        Assert.NotNull(liveHostSnapshot.Combat);
        Assert.False(liveHostSnapshot.Combat!.Active);
        Assert.Equal("opposition_defeated", liveHostSnapshot.Combat.EndReason);
        Assert.Null(liveHostSnapshot.Combat.CurrentActorParticipantId);
        Assert.Null(liveHostSnapshot.Combat.ViewerActions);
        Assert.Null(liveHostSnapshot.Combat.Pending);
        Assert.Null(liveHostSnapshot.Combat.LastExchange);
        Assert.Null(liveHostSnapshot.Combat.LastDamage);
        Assert.All(liveHostSnapshot.Combat.Participants, participant =>
        {
            Assert.False(participant.Current);
            Assert.False(participant.ViewerOwned);
            Assert.Null(participant.Stats);
        });
        Assert.True(app.Services.GetRequiredService<IGameStateStore>().TryGet(room.RoomId, out var afterReadState));
        Assert.Same(committedEnded, afterReadState);
        Assert.Equal(2, dice.PercentileCalls);
        Assert.Equal(1, dice.GenericCalls);
    }

    [Fact]
    public async Task PlayerCombatContinuation_RespondPublishesNpcBeginAfterCommittedDamage()
    {
        using var app = CreateDeterministicFactory([1, 100], [2]);
        var setup = await CreatePlayerCombatSetupAsync(
            app, includeSecondInvestigator: true, npcDex: 75, includeSecondOpponent: true);
        var begin = await BeginNpcAttackAgainstDefenderAsync(app, setup);
        AssertDeliveryRevisions(begin, [4L, 5L]);

        var delivery = await ObserveCombatIntentAsync(app, setup, 5, "respond",
            setup.Defender.PlayerSessionToken,
            new { expectedGameRevision = 5, exchangeId = begin.ExchangeId, response = "dodge" }, 3);

        AssertDeliveryRevisions(delivery, [6L, 7L, 8L], defenderRequested: true);
        Assert.True(delivery.Defender[0].Snapshot.Combat!.LastExchange!.DispositionPending);
        Assert.Null(delivery.Defender[1].Snapshot.Combat!.Pending);
        Assert.Equal(begin.ExchangeId, delivery.Defender[1].Snapshot.Combat!.LastDamage!.ExchangeId);
        Assert.Equal("opponent:1", delivery.HttpSnapshot.Combat!.CurrentActorParticipantId);
        Assert.Equal("observer", delivery.HttpSnapshot.Combat.Pending!.Role);
        Assert.Null(delivery.HttpSnapshot.Combat.ViewerActions);
        Assert.NotEqual(begin.ExchangeId, delivery.ExchangeId);
        Assert.Equal(delivery.ExchangeId, delivery.Actor[^1].Snapshot.Combat!.ViewerActions!.PendingResponse!.ExchangeId);
    }

    [Fact]
    public async Task PlayerCombatContinuation_FinalProjectionFailureRetainsNpcBeginWithoutReplay()
    {
        using var app = CreateDeterministicFactory([1, 100], [2], services =>
        {
            services.RemoveAll<IGameCoordinator>();
            services.AddSingleton<IGameCoordinator>(provider =>
            {
                var proxy = DispatchProxy.Create<IGameCoordinator, FinalProjectionFailureProxy>();
                ((FinalProjectionFailureProxy)proxy).Inner = provider.GetRequiredService<GameCoordinator>();
                return proxy;
            });
            ObserveContinuation(services);
        });
        var setup = await CreatePlayerCombatSetupAsync(app, includeSecondInvestigator: false);
        var projection = (FinalProjectionFailureProxy)app.Services.GetRequiredService<IGameCoordinator>();
        var projectionBaseline = projection.ProjectionCalls;
        projection.FailOnProjectionCall = projectionBaseline + 2;
        var notifier = app.Services.GetRequiredService<CommitTrackingGameRealtimeNotifier>();
        var baseline = notifier.GetPublishedRevisions().Count;
        using var response = await PostAuthorizedAsync(
            $"/api/rooms/{setup.Room.RoomId}/game/combat/melee-attack", setup.Room.PlayerSessionToken,
            new { expectedGameRevision = 2, actorCharacterId = setup.ActorCharacterId, targetParticipantId = setup.TargetParticipantId },
            app);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(projectionBaseline + 2, projection.ProjectionCalls);
        Assert.Equal([3L, 4L, 5L, 6L], notifier.GetPublishedRevisions().Skip(baseline));
        var continuation = Assert.IsType<ObservedContinuation>(app.Services.GetRequiredService<ICombatContinuationCoordinator>());
        Assert.Same(notifier.GetCommittedState(5), Assert.Single(continuation.Entries));
        var outcome = Assert.Single(continuation.Outcomes);
        Assert.Equal(CombatContinuationStatus.WaitingForPlayerResponse, outcome.Status);
        Assert.Equal(1, outcome.AutomaticActions);
        var stateAtPublish = Assert.IsType<MultiplayerGameState>(notifier.GetCommittedState(6));
        Assert.Same(stateAtPublish, outcome.State);
        var store = app.Services.GetRequiredService<IGameStateStore>();
        Assert.True(store.TryGet(setup.Room.RoomId, out var retained));
        Assert.Same(stateAtPublish, retained);
        var combat = retained!.Combat!;
        var pending = Assert.IsType<PendingCombatExchange>(combat.PendingExchange);
        Assert.Equal("opponent:0", pending.AttackerParticipantId.Value);
        Assert.Equal($"character:{setup.ActorCharacterId}", pending.DefenderParticipantId.Value);
        Assert.Equal(5, pending.CreatedRevision);
        var playerBegin = notifier.GetCommittedState(3)!.Combat!.PendingExchange!;
        Assert.Equal(playerBegin.ExchangeId, Assert.Single(combat.History).ExchangeId);
        Assert.Equal(DamageDispositionStatus.Consumed, Assert.Single(combat.DamageDispositions).Value.Status);
        Assert.NotEqual(playerBegin.ExchangeId, pending.ExchangeId);
    }

    [Fact]
    public async Task NpcAttack_HumanInvestigator_PublishesOwnerOnlyPendingResponse()
    {
        var delivery = await RunNpcAttackAgainstHumanInvestigatorAsync();

        var actor = delivery.Actor[^1];
        var defender = delivery.Defender[^1];
        var observer = delivery.Nonparticipant[^1];
        Assert.True(actor.Committed);
        Assert.True(defender.Committed);
        Assert.True(observer.Committed);
        Assert.Equal(5, actor.Snapshot.Revision);
        Assert.Null(actor.Snapshot.Combat!.ViewerActions);
        var pendingResponse = Assert.IsType<CombatPendingResponseSnapshot>(
            defender.Snapshot.Combat!.ViewerActions!.PendingResponse);
        Assert.Equal(delivery.ExchangeId, pendingResponse.ExchangeId);
        Assert.Equal(["dodge", "fight_back"], pendingResponse.AvailableResponses);
        Assert.Null(observer.Snapshot.Combat);
        Assert.Equal(5, delivery.HttpSnapshot.Revision);
        AssertViewerSafeParticipantStats(actor.Snapshot);
        AssertViewerSafeParticipantStats(defender.Snapshot);
    }

    [Fact]
    public async Task PlayerCombatIntent_NonparticipantReceivesNullCombatAtEveryPublishedRevision()
    {
        var delivery = await RunNpcMeleeAttackAsync([1, 100], [2]);

        Assert.Equal([3L, 4L, 5L, 6L], delivery.Nonparticipant.Select(item => item.Snapshot.Revision));
        Assert.All(delivery.Nonparticipant, item => Assert.Null(item.Snapshot.Combat));
    }

    [Fact]
    public async Task PlayerCombatIntent_RealtimeJsonNeverContainsPolicyAllowanceRollsStatsRegistryScheduleHistorySourceOrProvenance()
    {
        var npcDelivery = await RunNpcMeleeAttackAsync([1, 100], [2]);
        var humanDelivery = await RunNpcAttackAgainstHumanInvestigatorAsync();
        var snapshots = npcDelivery.Actor.Select(item => item.Snapshot)
            .Concat(npcDelivery.Defender.Select(item => item.Snapshot))
            .Concat(npcDelivery.Nonparticipant.Select(item => item.Snapshot))
            .Concat(humanDelivery.Actor.Select(item => item.Snapshot))
            .Concat(humanDelivery.Defender.Select(item => item.Snapshot))
            .Concat(humanDelivery.Nonparticipant.Select(item => item.Snapshot));

        foreach (var snapshot in snapshots)
        {
            AssertViewerSafeParticipantStats(snapshot);
            var json = JsonSerializer.Serialize(snapshot);
            foreach (var forbidden in new[]
            {
                "NpcResponsePolicy", "ResponseAllowance", "AttackerCheck", "DefenderCheck",
                "RawRolls", "DamageDispositions", "DyingSchedule", "History", "SourceId", "Provenance"
            })
            {
                Assert.DoesNotContain(forbidden, json, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    [Fact]
    public async Task PlayerCombatIntent_ApplicationCoordinatorAddsNoDuplicatePublish()
    {
        var delivery = await RunNpcMeleeAttackAsync([1, 100], [2]);

        AssertDeliveryRevisions(delivery, [3L, 4L, 5L, 6L]);
    }

    private static void AssertMeleeThenNpcBegin(CombatDelivery delivery, bool damage)
    {
        var begin = delivery.Actor[0].Snapshot.Combat!;
        Assert.NotNull(begin.Pending);
        Assert.Null(begin.LastExchange);
        var resolve = delivery.Actor[1].Snapshot.Combat!;
        Assert.Null(resolve.Pending);
        Assert.Equal(damage, resolve.LastExchange!.DispositionPending);
        Assert.Null(resolve.LastDamage);
        if (damage)
        {
            var applied = delivery.Actor[2].Snapshot.Combat!;
            Assert.Null(applied.Pending);
            Assert.False(applied.LastExchange!.DispositionPending);
            Assert.NotNull(applied.LastDamage);
        }

        var npcBegin = delivery.Actor[^1].Snapshot.Combat!;
        Assert.Equal("opponent:0", npcBegin.CurrentActorParticipantId);
        Assert.Equal("defender", npcBegin.Pending!.Role);
        Assert.Equal(delivery.ExchangeId, npcBegin.ViewerActions!.PendingResponse!.ExchangeId);
        Assert.Equal(damage, npcBegin.LastDamage is not null);
        Assert.All(delivery.Defender, item => Assert.Null(item.Snapshot.Combat));
    }

    private static void AssertDeliveryRevisions(CombatDelivery delivery, long[] revisions, bool defenderRequested = false)
    {
        Assert.Equal(delivery.RequestRevision + 1, revisions[0]);
        Assert.Equal(revisions, delivery.PublishedRevisions);
        foreach (var viewerSnapshots in new[] { delivery.Actor, delivery.Defender, delivery.Nonparticipant })
        {
            Assert.Equal(revisions, viewerSnapshots.Select(item => item.Snapshot.Revision));
            foreach (var item in viewerSnapshots)
            {
                Assert.True(item.Committed);
                var json = JsonSerializer.Serialize(item.Snapshot);
                Assert.Equal(JsonSerializer.Serialize(item.ExpectedProjection), json);
                AssertViewerSafeParticipantStats(item.Snapshot);
                foreach (var field in new[]
                {
                    "NpcResponsePolicy", "ResponseAllowance", "AttackerCheck", "DefenderCheck",
                    "RawRolls", "DamageDispositions", "DyingSchedule", "History", "SourceId", "Provenance"
                })
                {
                    Assert.DoesNotContain(field, json, StringComparison.OrdinalIgnoreCase);
                }
            }
        }

        Assert.All(delivery.Nonparticipant, item => Assert.Null(item.Snapshot.Combat));
        var requesterSnapshots = defenderRequested ? delivery.Defender : delivery.Actor;
        Assert.Equal(JsonSerializer.Serialize(requesterSnapshots[^1].Snapshot), JsonSerializer.Serialize(delivery.HttpSnapshot));
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        foreach (var connection in connections)
        {
            await connection.DisposeAsync();
        }
    }

    private HubConnection CreateHubConnection(WebApplicationFactory<Program>? app = null)
    {
        var server = (app ?? factory).Server;
        var connection = new HubConnectionBuilder()
            .WithUrl(new Uri(server.BaseAddress, "/hubs/room"), options =>
            {
                options.HttpMessageHandlerFactory = _ => server.CreateHandler();
                options.Transports = HttpTransportType.LongPolling;
            })
            .Build();
        connections.Add(connection);
        return connection;
    }

    private async Task<HubConnection> AttachAsync(string token, WebApplicationFactory<Program>? app = null)
    {
        var connection = CreateHubConnection(app);
        await connection.StartAsync();
        await connection.InvokeAsync<RoomSnapshot>("AttachSession", token);
        return connection;
    }

    private async Task<CombatDelivery> RunNpcMeleeAttackAsync(
        IReadOnlyList<int> percentileRolls,
        IReadOnlyList<int> genericRolls)
    {
        using var isolatedFactory = CreateDeterministicFactory(percentileRolls, genericRolls);
        var setup = await CreatePlayerCombatSetupAsync(isolatedFactory, includeSecondInvestigator: false);
        return await ExecuteMeleeAttackAsync(isolatedFactory, setup, expectedPublishedCount: genericRolls.Count > 0 ? 4 : 3);
    }

    private async Task<CombatDelivery> RunNpcAttackAgainstHumanInvestigatorAsync()
    {
        using var isolatedFactory = CreateDeterministicFactory([], []);
        var setup = await CreatePlayerCombatSetupAsync(isolatedFactory, includeSecondInvestigator: true);
        return await BeginNpcAttackAgainstDefenderAsync(isolatedFactory, setup);
    }

    private async Task<CombatDelivery> BeginNpcAttackAgainstDefenderAsync(
        WebApplicationFactory<Program> app,
        PlayerCombatSetup setup)
    {
        var defenderPass = await ObserveCombatIntentAsync(app, setup, 2, "pass",
            setup.Defender.PlayerSessionToken,
            new { expectedGameRevision = 2, actorCharacterId = setup.DefenderCharacterId }, 1);
        AssertDeliveryRevisions(defenderPass, [3L], defenderRequested: true);
        return await ObserveCombatIntentAsync(app, setup, 3, "pass", setup.Room.PlayerSessionToken,
            new { expectedGameRevision = 3, actorCharacterId = setup.ActorCharacterId }, 2);
    }

    private WebApplicationFactory<Program> CreateDeterministicFactory(
        IReadOnlyList<int> percentileRolls,
        IReadOnlyList<int> genericRolls,
        Action<IServiceCollection>? configure = null) => factory.WithWebHostBuilder(builder =>
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IDiceRoller>();
            services.AddSingleton<IDiceRoller>(new SequenceDiceRoller(percentileRolls, genericRolls));
            services.RemoveAll<IGameRealtimeNotifier>();
            services.AddSingleton<CommitTrackingGameRealtimeNotifier>();
            services.AddSingleton<IGameRealtimeNotifier>(provider =>
                provider.GetRequiredService<CommitTrackingGameRealtimeNotifier>());
            configure?.Invoke(services);
        }));

    private static void ObserveContinuation(IServiceCollection services)
    {
        services.RemoveAll<ICombatContinuationCoordinator>();
        services.AddSingleton<ICombatContinuationCoordinator>(provider => new ObservedContinuation(
            new CombatContinuationCoordinator(
                provider.GetRequiredService<IInternalNpcCombatTurnExecutor>(),
                provider.GetRequiredService<NpcCombatTurnDriver>())));
    }

    private async Task<PlayerCombatSetup> CreatePlayerCombatSetupAsync(
        WebApplicationFactory<Program> app,
        bool includeSecondInvestigator,
        int npcDex = 70,
        int npcHp = 12,
        bool actorStartsDying = false,
        bool includeSecondOpponent = false)
    {
        var room = await CreateRoomAsync("Actor", 4, app);
        var defender = await JoinRoomAsync(room.InviteCode, "Defender", app);
        var observer = await JoinRoomAsync(room.InviteCode, "Observer", app);
        using var initialize = await PostAuthorizedAsync(
            $"/api/rooms/{room.RoomId}/game/initialize",
            room.PlayerSessionToken,
            new
            {
                characters = new[]
                {
                    new { playerId = room.PlayerId, name = "Actor", checkValues = new Dictionary<string, int> { ["dex"] = 80, ["fighting_brawl"] = 80, ["dodge"] = 40, ["str"] = 60, ["siz"] = 50 }, health = new { currentHp = actorStartsDying ? 6 : 12, maxHp = 12, con = 60 } },
                    new { playerId = defender.PlayerId, name = "Defender", checkValues = new Dictionary<string, int> { ["dex"] = includeSecondInvestigator ? 90 : 70, ["fighting_brawl"] = 50, ["dodge"] = 60, ["str"] = 50, ["siz"] = 50 }, health = new { currentHp = 12, maxHp = 12, con = 60 } }
                }
            },
            app);
        Assert.Equal(HttpStatusCode.Created, initialize.StatusCode);
        var initialized = Assert.IsType<GameSnapshot>(await initialize.Content.ReadFromJsonAsync<GameSnapshot>());
        var actorCharacterId = initialized.Characters.Single(character => character.OwnerPlayerId == room.PlayerId).CharacterId;
        var defenderCharacterId = initialized.Characters.Single(character => character.OwnerPlayerId == defender.PlayerId).CharacterId;
        var coordinator = app.Services.GetRequiredService<GameCoordinator>();
        var opponent = Assert.Single((OpponentDefinition[])CreateOpponentDefinitions(coordinator));
        if (actorStartsDying)
        {
            var damage = await coordinator.ApplyDamageAsync(new ApplyDamageCommand(
                room.RoomId, actorCharacterId, "test-start-dying", 6, 1));
            Assert.True(damage.IsSuccess, damage.Error?.ToString());
        }
        var started = await coordinator.StartCombatAsync(new StartCombatCommand(
            room.RoomId,
            room.PlayerId,
            actorStartsDying ? 2 : 1,
            includeSecondInvestigator ? [actorCharacterId, defenderCharacterId] : [actorCharacterId],
            includeSecondOpponent
                ? [opponent with { Dex = npcDex, CurrentHp = npcHp, MaxHp = npcHp }, opponent with { Dex = npcDex - 5, CurrentHp = npcHp, MaxHp = npcHp }]
                : [opponent with { Dex = npcDex, CurrentHp = npcHp, MaxHp = npcHp }]));
        Assert.True(started.IsSuccess, started.Error?.ToString());
        var targetId = "opponent:0";
        var projection = GameProjection.Build(started.Value!.State,
            includeSecondInvestigator ? defender.PlayerId : room.PlayerId);
        Assert.Contains(targetId, projection.Combat!.ViewerActions!.EligibleTargetParticipantIds);

        return new PlayerCombatSetup(room, defender, observer, actorCharacterId, defenderCharacterId, targetId);
    }

    private async Task<CombatDelivery> ExecuteMeleeAttackAsync(
        WebApplicationFactory<Program> app,
        PlayerCombatSetup setup,
        int expectedPublishedCount) =>
        await ObserveCombatIntentAsync(app, setup, 2, "melee-attack", setup.Room.PlayerSessionToken,
            new
            {
                expectedGameRevision = 2,
                actorCharacterId = setup.ActorCharacterId,
                targetParticipantId = setup.TargetParticipantId
            },
            expectedPublishedCount);

    private async Task<CombatDelivery> ObserveCombatIntentAsync(
        WebApplicationFactory<Program> app,
        PlayerCombatSetup setup,
        long requestRevision,
        string intent,
        string token,
        object request,
        int expectedPublishedCount)
    {
        var store = app.Services.GetRequiredService<IGameStateStore>();
        var publicationTracker = app.Services.GetRequiredService<CommitTrackingGameRealtimeNotifier>();
        var publicationBaseline = publicationTracker.GetPublishedRevisions().Count;
        var actorConnection = await AttachAsync(setup.Room.PlayerSessionToken, app);
        var defenderConnection = await AttachAsync(setup.Defender.PlayerSessionToken, app);
        var observerConnection = await AttachAsync(setup.Observer.PlayerSessionToken, app);
        var actor = new ConcurrentQueue<ObservedSnapshot>();
        var defender = new ConcurrentQueue<ObservedSnapshot>();
        var nonparticipant = new ConcurrentQueue<ObservedSnapshot>();
        var actorComplete = NewCompletion();
        var defenderComplete = NewCompletion();
        var observerComplete = NewCompletion();

        Register(actorConnection, setup.Room.PlayerId, actor, actorComplete);
        Register(defenderConnection, setup.Defender.PlayerId, defender, defenderComplete);
        Register(observerConnection, setup.Observer.PlayerId, nonparticipant, observerComplete);

        using var response = await PostAuthorizedAsync(
            $"/api/rooms/{setup.Room.RoomId}/game/combat/{intent}", token, request, app);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var httpSnapshot = Assert.IsType<GameSnapshot>(await response.Content.ReadFromJsonAsync<GameSnapshot>());
        await Task.WhenAll(
            actorComplete.Task.WaitAsync(EventTimeout),
            defenderComplete.Task.WaitAsync(EventTimeout),
            observerComplete.Task.WaitAsync(EventTimeout));

        return new CombatDelivery(
            requestRevision,
            actor.ToArray(),
            defender.ToArray(),
            nonparticipant.ToArray(),
            httpSnapshot,
            store.TryGet(setup.Room.RoomId, out var state)
                ? state!.Combat!.PendingExchange?.ExchangeId
                : null,
            publicationTracker.GetPublishedRevisions().Skip(publicationBaseline).ToArray());

        void Register(
            HubConnection connection,
            Guid viewer,
            ConcurrentQueue<ObservedSnapshot> snapshots,
            TaskCompletionSource completion)
        {
            connection.On<GameSnapshot>("GameSnapshot", snapshot =>
            {
                var committed = publicationTracker.GetCommittedState(snapshot.Revision);
                snapshots.Enqueue(new ObservedSnapshot(
                    snapshot, committed is not null, committed is null ? null : GameProjection.Build(committed, viewer)));
                if (snapshots.Count >= expectedPublishedCount)
                {
                    completion.TrySetResult();
                }
            });
        }
    }

    private async Task<RoomCreatedResponse> CreateRoomAsync(
        string nickname,
        int maxPlayers,
        WebApplicationFactory<Program>? app = null)
    {
        using var response = await (app ?? factory).CreateClient().PostAsJsonAsync(
            "/api/rooms",
            new { nickname, maxPlayers });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return Assert.IsType<RoomCreatedResponse>(await response.Content.ReadFromJsonAsync<RoomCreatedResponse>());
    }

    private async Task<RoomJoinedResponse> JoinRoomAsync(
        string inviteCode,
        string nickname,
        WebApplicationFactory<Program>? app = null)
    {
        using var response = await (app ?? factory).CreateClient().PostAsJsonAsync(
            "/api/rooms/join",
            new { inviteCode, nickname });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return Assert.IsType<RoomJoinedResponse>(await response.Content.ReadFromJsonAsync<RoomJoinedResponse>());
    }

    private async Task<HttpResponseMessage> PostAuthorizedAsync(
        string path,
        string token,
        object body,
        WebApplicationFactory<Program>? app = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = JsonContent.Create(body)
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await (app ?? factory).CreateClient().SendAsync(request);
    }

    private static TaskCompletionSource<T> NewCompletion<T>() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static TaskCompletionSource NewCompletion() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static T? GetProperty<T>(object instance, string propertyName) =>
        (T?)instance.GetType().GetProperty(propertyName)!.GetValue(instance);

    private static void AssertViewerSafeParticipantStats(GameSnapshot snapshot)
    {
        if (snapshot.Combat is null)
        {
            return;
        }

        Assert.Single(snapshot.Combat.Participants, participant => participant.ViewerOwned && participant.Stats is not null);
        Assert.All(
            snapshot.Combat.Participants.Where(participant => !participant.ViewerOwned),
            participant => Assert.Null(participant.Stats));

        using var document = JsonDocument.Parse(JsonSerializer.Serialize(snapshot));
        var participants = document.RootElement.GetProperty("Combat").GetProperty("Participants");
        foreach (var participant in participants.EnumerateArray())
        {
            var viewerOwned = participant.GetProperty("ViewerOwned").GetBoolean();
            var stats = participant.GetProperty("Stats");
            if (!viewerOwned)
            {
                Assert.Equal(JsonValueKind.Null, stats.ValueKind);
                continue;
            }

            Assert.Equal(JsonValueKind.Object, stats.ValueKind);
            Assert.Equal(
                ["Dex", "Dodge", "Fighting"],
                stats.EnumerateObject().Select(property => property.Name).Order().ToArray());
        }
    }

    private static Array CreateOpponentDefinitions(GameCoordinator coordinator)
    {
        var type = typeof(GameCoordinator).Assembly.GetType("Trpg.Multiplayer.Api.Gameplay.OpponentDefinition")!;
        var definitions = Array.CreateInstance(type, 1);
        definitions.SetValue(
            Activator.CreateInstance(
                type,
                "Cultist",
                70,
                55,
                40,
                new[] { CombatResponse.Dodge, CombatResponse.FightBack },
                1,
                CombatResponse.Dodge,
                90,
                90,
                12,
                12,
                0,
                new CombatWeaponProfile(
                    "trusted-maul",
                    "重击",
                    new DiceExpression("1d12", 1, 12, 0),
                    false,
                    "melee_non_impaling")),
            0);
        return definitions;
    }

    private static (string ExchangeId, MultiplayerGameState State) SeedPendingDamageDisposition(
        IGameStateStore stateStore,
        Guid roomId,
        string ownerParticipantId,
        string targetParticipantId)
    {
        Assert.True(stateStore.TryGet(roomId, out var state));
        var exchangeId = "task9-damage";
        var disposition = new DamageDispositionState(
            new DamageDispositionData(
                exchangeId,
                new CombatParticipantId(ownerParticipantId),
                new CombatParticipantId(targetParticipantId),
                CombatDamageMode.InitiatorExtremeEligible,
                state!.Revision),
            DamageDispositionStatus.Pending,
            null);
        var historicalExchange = new CombatExchange(
            exchangeId,
            state.Combat!.Round,
            state.Combat.TurnIndex,
            new CombatParticipantId(ownerParticipantId),
            new CombatParticipantId(targetParticipantId),
            CombatResponse.Dodge,
            new CheckResolutionResult(1, 99, "regular", 99, "success", true, false, false),
            new CheckResolutionResult(100, 99, "regular", 99, "failure", false, false, false),
            0,
            0,
            1,
            "attacker_hits",
            new CombatParticipantId(ownerParticipantId),
            disposition,
            DateTimeOffset.UtcNow);
        var replacement = new MultiplayerGameState(
            state.RoomId,
            state.Revision,
            state.Status,
            state.CreatedAt,
            state.Characters,
            state.LastCheck,
            state.Combat! with
            {
                LastExchange = historicalExchange,
                History = state.Combat.History.Append(historicalExchange).ToArray(),
                DamageDispositions = new Dictionary<string, DamageDispositionState>(StringComparer.Ordinal)
                {
                    [exchangeId] = disposition
                }
            });
        Assert.True(stateStore.TryReplace(state, replacement));
        return (exchangeId, replacement);
    }

    private static bool ReadBooleanProperty(object value, string propertyName) =>
        Assert.IsType<bool>(value.GetType().GetProperty(propertyName)!.GetValue(value));

    private static async Task<object> InvokeInternalCombatAsync(GameCoordinator coordinator, string methodName, params object?[] arguments)
    {
        var method = typeof(GameCoordinator).GetMethod(methodName, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var command = Activator.CreateInstance(method.GetParameters().Single().ParameterType, arguments)!;
        var task = Assert.IsAssignableFrom<Task>(method.Invoke(coordinator, [command]));
        await task;
        var result = task.GetType().GetProperty("Result")!.GetValue(task)!;
        var isSuccess = Assert.IsType<bool>(result.GetType().GetProperty("IsSuccess")!.GetValue(result));
        var error = result.GetType().GetProperty("Error")!.GetValue(result);
        var errorCode = error?.GetType().GetProperty("Code")?.GetValue(error);
        Assert.True(isSuccess, $"{methodName} failed with {errorCode}.");
        return result;
    }

    private static async Task AssertNoEventWithinAsync<T>(Task<T> task)
    {
        try
        {
            await task.WaitAsync(IsolationTimeout);
            throw new Xunit.Sdk.XunitException("Unexpected cross-room game event was delivered.");
        }
        catch (TimeoutException)
        {
        }
    }

    private sealed record RoomCreatedResponse(
        Guid RoomId,
        string InviteCode,
        Guid PlayerId,
        string PlayerSessionToken);

    private sealed record RoomJoinedResponse(Guid PlayerId, string PlayerSessionToken);

    private sealed record PlayerCombatSetup(
        RoomCreatedResponse Room,
        RoomJoinedResponse Defender,
        RoomJoinedResponse Observer,
        Guid ActorCharacterId,
        Guid DefenderCharacterId,
        string TargetParticipantId);

    private sealed record ObservedSnapshot(GameSnapshot Snapshot, bool Committed, GameSnapshot? ExpectedProjection);

    private sealed record CombatDelivery(
        long RequestRevision,
        IReadOnlyList<ObservedSnapshot> Actor,
        IReadOnlyList<ObservedSnapshot> Defender,
        IReadOnlyList<ObservedSnapshot> Nonparticipant,
        GameSnapshot HttpSnapshot,
        string? ExchangeId,
        IReadOnlyList<long> PublishedRevisions);

    public class FinalProjectionFailureProxy : DispatchProxy
    {
        internal GameCoordinator Inner { get; set; } = null!;
        internal int ProjectionCalls { get; private set; }
        internal int FailOnProjectionCall { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod!.Name == nameof(IGameCoordinator.GetProjectionAsync)
                && ++ProjectionCalls == FailOnProjectionCall)
            {
                return Task.FromResult(GameResult<GameSnapshot>.Failure(GameErrorCode.GameNotFound));
            }

            return targetMethod.Invoke(Inner, args);
        }
    }

    public class DamageFailureProxy : DispatchProxy
    {
        internal GameCoordinator Inner { get; set; } = null!;
        internal bool FailBeforeDamage { get; set; }
        internal int DamageCalls { get; private set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod!.Name == nameof(IInternalCombatResolutionCoordinator.ResolveCombatDamageAsync))
            {
                DamageCalls++;
                if (FailBeforeDamage)
                    return Task.FromResult(GameResult<ResolveCombatDamageResult>.Failure(GameErrorCode.StateConflict));
            }
            return targetMethod.Invoke(Inner, args);
        }
    }

    private sealed class FailingCombatStateStore : IGameStateStore
    {
        private readonly InMemoryGameStateStore inner = new();
        internal bool RejectNpcBegin { get; init; }
        internal bool RejectDamageConsumption { get; init; }
        internal int NpcBeginAttempts { get; private set; }
        internal int DamageConsumptionAttempts { get; private set; }
        public bool TryAdd(MultiplayerGameState state) => inner.TryAdd(state);
        public bool TryGet(Guid roomId, out MultiplayerGameState? state) => inner.TryGet(roomId, out state);
        public bool TryRemove(Guid roomId, out MultiplayerGameState? state) => inner.TryRemove(roomId, out state);
        public bool Exists(Guid roomId) => inner.Exists(roomId);

        public bool TryReplace(MultiplayerGameState expectedState, MultiplayerGameState replacementState)
        {
            if (expectedState.Combat is { PendingExchange: null }
                && replacementState.Combat?.PendingExchange is { } pending
                && pending.AttackerParticipantId.Value == "opponent:0")
            {
                NpcBeginAttempts++;
                if (RejectNpcBegin) return false;
            }
            if (expectedState.Combat?.DamageDispositions.Any(pair =>
                    pair.Value.Status == DamageDispositionStatus.Pending
                    && replacementState.Combat!.DamageDispositions[pair.Key].Status == DamageDispositionStatus.Consumed) is true)
            {
                DamageConsumptionAttempts++;
                if (RejectDamageConsumption) return false;
            }
            return inner.TryReplace(expectedState, replacementState);
        }
    }

    private sealed class ObservedContinuation(ICombatContinuationCoordinator inner) : ICombatContinuationCoordinator
    {
        internal bool FailAfterOutcome { get; set; }
        internal List<MultiplayerGameState> Entries { get; } = [];
        internal List<CombatContinuationOutcome> Outcomes { get; } = [];

        public async Task<CombatContinuationOutcome> ContinueAsync(MultiplayerGameState entryState)
        {
            Entries.Add(entryState);
            var outcome = await inner.ContinueAsync(entryState);
            Outcomes.Add(outcome);
            if (FailAfterOutcome)
                throw new NpcCombatContinuationInvariantException("Injected application failure after committed NPC Begin.");
            return outcome;
        }
    }

    private sealed class CommitTrackingGameRealtimeNotifier(
        IHubContext<RoomHub, IRoomClient> hubContext,
        IGameStateStore states,
        IPlayerConnectionRegistry connections,
        IRoomStore rooms) : IGameRealtimeNotifier
    {
        private readonly SignalRGameRealtimeNotifier inner = new(hubContext, states, connections, rooms);
        private readonly ConcurrentDictionary<long, MultiplayerGameState> committedBeforePublish = new();
        private readonly ConcurrentQueue<long> publishedRevisions = new();
        internal long? FailAfterPublishedRevision { get; set; }

        public async Task PublishGameSnapshotAsync(Guid roomId)
        {
            if (states.TryGet(roomId, out var state) && state is not null)
            {
                committedBeforePublish.TryAdd(state.Revision, state);
                publishedRevisions.Enqueue(state.Revision);
            }

            await inner.PublishGameSnapshotAsync(roomId);
            if (FailAfterPublishedRevision is long failureRevision && state?.Revision == failureRevision)
                throw new InvalidOperationException("Injected delivery failure after committed NPC Begin.");
        }

        public Task PublishCheckResolvedAsync(Guid roomId, CheckResolvedEvent message) =>
            inner.PublishCheckResolvedAsync(roomId, message);

        public Task SendGameSnapshotAsync(string connectionId, Guid roomId, Guid playerId) =>
            inner.SendGameSnapshotAsync(connectionId, roomId, playerId);

        public MultiplayerGameState? GetCommittedState(long revision) => committedBeforePublish.GetValueOrDefault(revision);

        public IReadOnlyList<long> GetPublishedRevisions() => publishedRevisions.ToArray();
    }

    private sealed class SequenceDiceRoller(
        IEnumerable<int> percentileRolls,
        IEnumerable<int> genericRolls) : IDiceRoller
    {
        private readonly Queue<int> percentileRolls = new(percentileRolls);
        private readonly Queue<int> genericRolls = new(genericRolls);
        internal int PercentileCalls { get; private set; }
        internal int GenericCalls { get; private set; }

        public PercentileDiceRoll RollPercentile(int bonusDice, int penaltyDice)
        {
            PercentileCalls++;
            Assert.True(percentileRolls.TryDequeue(out var roll), "No deterministic percentile roll remains.");
            return new PercentileDiceRoll(roll, [roll]);
        }

        public GenericDiceRoll RollDice(DiceRollRequest request)
        {
            GenericCalls++;
            var rolls = new int[request.Count];
            for (var index = 0; index < rolls.Length; index++)
            {
                Assert.True(genericRolls.TryDequeue(out rolls[index]), "No deterministic generic roll remains.");
            }

            return new GenericDiceRoll(request.Count, request.Faces, rolls, rolls.Sum());
        }
    }
}
