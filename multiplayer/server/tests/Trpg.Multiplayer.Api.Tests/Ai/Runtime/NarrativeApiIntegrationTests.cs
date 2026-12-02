using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Trpg.Multiplayer.Api.Ai.Gateway;
using Trpg.Multiplayer.Api.Gameplay;
using Trpg.Multiplayer.Api.Rooms;
using Xunit;

namespace Trpg.Multiplayer.Api.Tests.Ai.Runtime;

public sealed class NarrativeApiIntegrationTests(WebApplicationFactory<Program> factory)
    : IClassFixture<WebApplicationFactory<Program>>
{
    private const string TestSecret = "TEST-ONLY-NARRATIVE-KEY-123456";
    private static readonly TimeSpan EventTimeout = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task Narrative_HttpSignalRAndReconnect_CombinesTwoPlayersAndPreservesCanonicalGame()
    {
        var gateway = new PausingGateway();
        using var app = CreateFactory(gateway);
        using var client = app.CreateClient();
        var setup = await SetupAsync(client);
        var states = app.Services.GetRequiredService<IGameStateStore>();
        Assert.True(states.TryGet(setup.RoomId, out var original));
        var changes = Channel.CreateUnbounded<JsonElement>();
        await using var hub = BuildHub(app);
        hub.On<JsonElement>("NarrativeChanged", message => { changes.Writer.TryWrite(message.Clone()); });
        var checkEvents = 0;
        hub.On<JsonElement>("CheckResolved", _ => Interlocked.Increment(ref checkEvents));
        await hub.StartAsync();
        await hub.InvokeAsync<RoomSnapshot>("AttachSession", setup.MemberToken);

        using var idle = await SendAsync(client, HttpMethod.Get, setup.Path, setup.HostToken);
        Assert.Equal(HttpStatusCode.OK, idle.StatusCode);
        var idleView = await JsonAsync(idle);
        Assert.Equal(1, idleView.GetProperty("batch").GetProperty("baseRevision").GetInt64());

        using var declaredA = await SendAsync(client, HttpMethod.Post, setup.Path + "/declare", setup.HostToken,
            new { expectedGameRevision = 1, characterId = setup.HostCharacter, actionText = "I examine the desk." });
        Assert.Equal(HttpStatusCode.OK, declaredA.StatusCode);
        await ReadChangeAsync(changes.Reader, setup.RoomId);
        Assert.Equal(0, gateway.Calls);
        using var declaredB = await SendAsync(client, HttpMethod.Post, setup.Path + "/declare", setup.MemberToken,
            new { expectedGameRevision = 1, characterId = setup.MemberCharacter, actionText = "I listen at the door." });
        Assert.Equal(HttpStatusCode.OK, declaredB.StatusCode);
        await ReadChangeAsync(changes.Reader, setup.RoomId);
        using var memberViewResponse = await SendAsync(client, HttpMethod.Get, setup.Path, setup.MemberToken);
        var memberView = await JsonAsync(memberViewResponse);
        Assert.Equal(2, memberView.GetProperty("batch").GetProperty("declarationCount").GetInt32());
        Assert.True(memberView.GetProperty("batch").GetProperty("hasSubmitted").GetBoolean());
        Assert.False(memberView.GetProperty("batch").GetProperty("canGenerate").GetBoolean());
        Assert.DoesNotContain("I examine the desk", memberView.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain(TestSecret, memberView.GetRawText(), StringComparison.Ordinal);
        using var unauthorizedGenerate = await SendAsync(client, HttpMethod.Post, setup.Path + "/generate", setup.MemberToken,
            new { expectedGameRevision = 1 });
        Assert.Equal(HttpStatusCode.Forbidden, unauthorizedGenerate.StatusCode);

        var generating = SendAsync(client, HttpMethod.Post, setup.Path + "/generate", setup.HostToken,
            new { expectedGameRevision = 1 });
        var request = await gateway.Request.Task.WaitAsync(EventTimeout);
        await ReadChangeAsync(changes.Reader, setup.RoomId);
        var user = Assert.Single(request.Messages, message => message.Role == AiCompletionMessageRole.User);
        Assert.Contains("I examine the desk", user.Content, StringComparison.Ordinal);
        Assert.Contains("I listen at the door", user.Content, StringComparison.Ordinal);
        Assert.DoesNotContain(TestSecret, user.Content, StringComparison.Ordinal);
        using var duplicate = await SendAsync(client, HttpMethod.Post, setup.Path + "/generate", setup.HostToken,
            new { expectedGameRevision = 1 });
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        gateway.Complete(request, "The corridor falls silent.");
        using var generated = await generating.WaitAsync(EventTimeout);
        Assert.Equal(HttpStatusCode.OK, generated.StatusCode);
        await ReadChangeAsync(changes.Reader, setup.RoomId);
        var hostView = await JsonAsync(generated);
        Assert.Equal(1, hostView.GetProperty("history").GetProperty("sequence").GetInt64());
        var entry = Assert.Single(hostView.GetProperty("history").GetProperty("entries").EnumerateArray());
        Assert.Equal("The corridor falls silent.", entry.GetProperty("narrative").GetString());
        Assert.Equal(1, hostView.GetProperty("gameRevision").GetInt64());
        Assert.Equal(1, gateway.Calls);
        Assert.True(states.TryGet(setup.RoomId, out var after));
        Assert.Same(original, after);
        Assert.Equal(0, Volatile.Read(ref checkEvents));

        await hub.StopAsync();
        await using var reconnect = BuildHub(app);
        await reconnect.StartAsync();
        await reconnect.InvokeAsync<RoomSnapshot>("AttachSession", setup.MemberToken);
        using var reloaded = await SendAsync(client, HttpMethod.Get, setup.Path, setup.MemberToken);
        Assert.Equal(HttpStatusCode.OK, reloaded.StatusCode);
        var reloadedView = await JsonAsync(reloaded);
        Assert.Equal(hostView.GetProperty("history").GetRawText(), reloadedView.GetProperty("history").GetRawText());
    }

    [Fact]
    public async Task Narrative_StrictBodyAndAuthorization_RejectBeforeProviderCall()
    {
        var gateway = new PausingGateway();
        using var app = CreateFactory(gateway);
        using var client = app.CreateClient();
        var setup = await SetupAsync(client);
        using var missing = await client.GetAsync(setup.Path);
        Assert.Equal(HttpStatusCode.Unauthorized, missing.StatusCode);
        var other = await CreateRoomAsync(client, "Other");
        using var cross = await SendAsync(client, HttpMethod.Get, setup.Path, other.PlayerSessionToken);
        Assert.Equal(HttpStatusCode.Forbidden, cross.StatusCode);
        foreach (var raw in new[] { "{\"expectedGameRevision\":1,\"expectedGameRevision\":1}",
            "{\"expectedGameRevision\":1,\"unknown\":true}", "{\"expectedGameRevision\":\"1\"}", "{}",
            "{\"expectedGameRevision\":0}", "{\"expectedGameRevision\":1}" + new string(' ', 16384) })
        {
            using var message = new HttpRequestMessage(HttpMethod.Post, setup.Path + "/generate");
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", setup.HostToken);
            message.Content = new StringContent(raw, Encoding.UTF8, "application/json");
            using var response = await client.SendAsync(message);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }

        using var wrongOwner = await SendAsync(client, HttpMethod.Post, setup.Path + "/declare", setup.MemberToken,
            new { expectedGameRevision = 1, characterId = setup.HostCharacter, actionText = "Not my character." });
        Assert.Equal(HttpStatusCode.Forbidden, wrongOwner.StatusCode);
        using var stale = await SendAsync(client, HttpMethod.Post, setup.Path + "/declare", setup.MemberToken,
            new { expectedGameRevision = 2, characterId = setup.MemberCharacter, actionText = "An action." });
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal("narrative_stale_revision", (await JsonAsync(stale)).GetProperty("code").GetString());
        Assert.Equal(0, gateway.Calls);
    }

    [Fact]
    public async Task Narrative_CredentialChangedWhilePaused_DiscardsCompletion()
    {
        var gateway = new PausingGateway();
        using var app = CreateFactory(gateway);
        using var client = app.CreateClient();
        var setup = await SetupAsync(client);
        using var declaration = await SendAsync(client, HttpMethod.Post, setup.Path + "/declare", setup.HostToken,
            new { expectedGameRevision = 1, characterId = setup.HostCharacter, actionText = "I look around." });
        Assert.Equal(HttpStatusCode.OK, declaration.StatusCode);
        var pending = SendAsync(client, HttpMethod.Post, setup.Path + "/generate", setup.HostToken,
            new { expectedGameRevision = 1 });
        var request = await gateway.Request.Task.WaitAsync(EventTimeout);
        app.Services.GetRequiredService<IRoomCredentialStore>().Set(setup.RoomId, "TEST-ONLY-REPLACEMENT-KEY");
        gateway.Complete(request, "This must be discarded.");
        using var result = await pending.WaitAsync(EventTimeout);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, result.StatusCode);
        using var get = await SendAsync(client, HttpMethod.Get, setup.Path, setup.HostToken);
        Assert.Equal(0, (await JsonAsync(get)).GetProperty("history").GetProperty("sequence").GetInt64());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Narrative_RevisionAdvanceOrHostClose_CancelsInFlightRequest(bool closeRoom)
    {
        var gateway = new PausingGateway();
        using var app = CreateFactory(gateway);
        using var client = app.CreateClient();
        var setup = await SetupAsync(client);
        using var declaration = await SendAsync(client, HttpMethod.Post, setup.Path + "/declare", setup.HostToken,
            new { expectedGameRevision = 1, characterId = setup.HostCharacter, actionText = "I look around." });
        Assert.Equal(HttpStatusCode.OK, declaration.StatusCode);
        var pending = SendAsync(client, HttpMethod.Post, setup.Path + "/generate", setup.HostToken,
            new { expectedGameRevision = 1 });
        await gateway.Request.Task.WaitAsync(EventTimeout);
        if (closeRoom)
        {
            using var close = await SendAsync(client, HttpMethod.Post, $"/api/rooms/{setup.RoomId}/leave", setup.HostToken);
            Assert.Equal(HttpStatusCode.OK, close.StatusCode);
        }
        else
        {
            using var travel = await SendAsync(client, HttpMethod.Post,
                $"/api/rooms/{setup.RoomId}/game/investigation/travel", setup.HostToken,
                new { expectedGameRevision = 1, characterId = setup.HostCharacter, exitId = "to-loading-bay" });
            Assert.Equal(HttpStatusCode.OK, travel.StatusCode);
        }

        using var result = await pending.WaitAsync(EventTimeout);
        Assert.Equal(closeRoom ? HttpStatusCode.NotFound : HttpStatusCode.Conflict, result.StatusCode);
        if (!closeRoom)
        {
            using var get = await SendAsync(client, HttpMethod.Get, setup.Path, setup.HostToken);
            var view = await JsonAsync(get);
            Assert.Equal(2, view.GetProperty("gameRevision").GetInt64());
            Assert.Equal(0, view.GetProperty("history").GetProperty("sequence").GetInt64());
        }
    }

    private WebApplicationFactory<Program> CreateFactory(PausingGateway gateway) => factory.WithWebHostBuilder(builder =>
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IAiCompletionGateway>();
            services.AddSingleton<IAiCompletionGateway>(gateway);
        }));

    private static HubConnection BuildHub(WebApplicationFactory<Program> app) => new HubConnectionBuilder()
        .WithUrl(new Uri(app.Server.BaseAddress, "/hubs/room"), options =>
        {
            options.Transports = HttpTransportType.LongPolling;
            options.HttpMessageHandlerFactory = _ => app.Server.CreateHandler();
        }).Build();

    private static async Task ReadChangeAsync(ChannelReader<JsonElement> reader, Guid roomId)
    {
        using var timeout = new CancellationTokenSource(EventTimeout);
        var message = await reader.ReadAsync(timeout.Token);
        Assert.Equal(roomId, message.GetProperty("roomId").GetGuid());
        Assert.Single(message.EnumerateObject());
    }

    private static async Task<Setup> SetupAsync(HttpClient client)
    {
        var host = await CreateRoomAsync(client, "Host");
        using var joined = await client.PostAsJsonAsync("/api/rooms/join", new { inviteCode = host.InviteCode, nickname = "Member" });
        Assert.Equal(HttpStatusCode.OK, joined.StatusCode);
        var member = Assert.IsType<Joined>(await joined.Content.ReadFromJsonAsync<Joined>());
        using var config = await SendAsync(client, HttpMethod.Put, $"/api/rooms/{host.RoomId}/ai-config", host.PlayerSessionToken,
            new { provider = "deepseek", model = "deepseek-chat", apiKey = TestSecret });
        Assert.Equal(HttpStatusCode.OK, config.StatusCode);
        var stats = new Dictionary<string, int> { ["spotHidden"] = 60 };
        using var initialized = await SendAsync(client, HttpMethod.Post, $"/api/rooms/{host.RoomId}/game/initialize", host.PlayerSessionToken,
            new
            {
                characters = new[] {
                new { playerId = host.PlayerId, name = "Host investigator", checkValues = stats, health = new { currentHp = 12, maxHp = 12, con = 60 } },
                new { playerId = member.PlayerId, name = "Member investigator", checkValues = stats, health = new { currentHp = 12, maxHp = 12, con = 60 } }
            }
            });
        Assert.Equal(HttpStatusCode.Created, initialized.StatusCode);
        var game = Assert.IsType<GameSnapshot>(await initialized.Content.ReadFromJsonAsync<GameSnapshot>());
        return new Setup(host.RoomId, host.PlayerSessionToken, member.PlayerSessionToken,
            game.Characters.Single(character => character.OwnerPlayerId == host.PlayerId).CharacterId,
            game.Characters.Single(character => character.OwnerPlayerId == member.PlayerId).CharacterId);
    }

    private static async Task<Created> CreateRoomAsync(HttpClient client, string nickname)
    {
        using var response = await client.PostAsJsonAsync("/api/rooms", new { nickname, maxPlayers = 3 });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return Assert.IsType<Created>(await response.Content.ReadFromJsonAsync<Created>());
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string path, string token, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null) request.Content = JsonContent.Create(body);
        return await client.SendAsync(request);
    }

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.Clone();
    }

    private sealed record Created(Guid RoomId, Guid PlayerId, string InviteCode, string PlayerSessionToken);
    private sealed record Joined(Guid PlayerId, string PlayerSessionToken);
    private sealed record Setup(Guid RoomId, string HostToken, string MemberToken, Guid HostCharacter, Guid MemberCharacter)
    {
        public string Path => $"/api/rooms/{RoomId}/game/narrative";
    }

    private sealed class PausingGateway : IAiCompletionGateway
    {
        private int calls;
        private readonly TaskCompletionSource<AiCompletionResult> response = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource<AiCompletionRequest> Request { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int Calls => Volatile.Read(ref calls);

        public Task<AiCompletionResult> CompleteAsync(RoomAiConfiguration configuration, string credential,
            AiCompletionRequest request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref calls);
            Request.TrySetResult(request);
            return response.Task.WaitAsync(cancellationToken);
        }

        internal void Complete(AiCompletionRequest request, string narrative)
        {
            using var context = JsonDocument.Parse(request.Messages.Single(message => message.Role == AiCompletionMessageRole.User).Content);
            var json = JsonSerializer.Serialize(new
            {
                requestId = context.RootElement.GetProperty("requestId").GetString(),
                baseRevision = context.RootElement.GetProperty("baseRevision").GetInt64(),
                narrative
            });
            response.TrySetResult(AiCompletionResult.Succeeded(json));
        }
    }
}
