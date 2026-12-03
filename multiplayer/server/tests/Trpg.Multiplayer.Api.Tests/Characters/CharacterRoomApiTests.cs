using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Trpg.Multiplayer.Api.Characters;
using Xunit;

namespace Trpg.Multiplayer.Api.Tests.Characters;

public sealed class CharacterRoomApiTests(WebApplicationFactory<Program> factory)
    : IClassFixture<WebApplicationFactory<Program>>
{
    [Fact]
    public async Task RoomSheets_Authenticate_IsolateAndInitializeCanonicalCharacters()
    {
        using var client = factory.CreateClient();
        var host = await CreateRoom(client, "Host");
        var member = await Join(client, host, "Member");
        var outsider = await CreateRoom(client, "Other");
        var path = $"/api/rooms/{host.RoomId}/game/characters";
        var init = $"/api/rooms/{host.RoomId}/game/initialize-from-sheets";
        var draft = Coc7CharacterValidationTests.BuildValidPrivateInvestigatorPointBuyDraft();
        using var unauthenticated = await Send(client, HttpMethod.Get, path, null);
        Assert.Equal(HttpStatusCode.Unauthorized, unauthenticated.StatusCode);
        using var crossRoom = await Send(client, HttpMethod.Post, path + "/roll-coc5", outsider.PlayerSessionToken);
        Assert.Equal(HttpStatusCode.Forbidden, crossRoom.StatusCode);
        using var notHost = await Send(client, HttpMethod.Post, init, member.PlayerSessionToken);
        Assert.Equal(HttpStatusCode.Forbidden, notHost.StatusCode);
        using var missing = await Send(client, HttpMethod.Post, init, host.PlayerSessionToken);
        Assert.Equal(HttpStatusCode.Conflict, missing.StatusCode);
        using var submitted = await Send(client, HttpMethod.Post, path + "/submit", member.PlayerSessionToken, JsonContent.Create(draft));
        Assert.Equal(HttpStatusCode.OK, submitted.StatusCode);
        var sheet = await submitted.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(sheet.GetProperty("ok").GetBoolean());
        Assert.Equal(member.PlayerId, sheet.GetProperty("sheet").GetProperty("ownerPlayerId").GetGuid());
        using var otherView = await Send(client, HttpMethod.Get, path, host.PlayerSessionToken);
        var otherJson = await otherView.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(JsonValueKind.Null, otherJson.GetProperty("ownSheet").ValueKind);
        Assert.Equal(member.PlayerId, otherJson.GetProperty("preparedPlayerIds")[0].GetGuid());
        Assert.DoesNotContain(draft.Profile.Background, otherJson.GetRawText(), StringComparison.Ordinal);
        using var legacy = await Send(client, HttpMethod.Post, $"/api/rooms/{host.RoomId}/game/initialize", host.PlayerSessionToken,
            JsonContent.Create(new { characters = new[] { new { playerId = host.PlayerId, name = "legacy", checkValues = new { spotHidden = 60 }, health = new { currentHp = 12, maxHp = 12, con = 60 } } } }));
        Assert.Equal(HttpStatusCode.Conflict, legacy.StatusCode);
        using var second = await Send(client, HttpMethod.Post, path + "/submit", host.PlayerSessionToken,
            JsonContent.Create(draft with { Profile = draft.Profile with { Name = "房主调查员" } }));
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        using var initialized = await Send(client, HttpMethod.Post, init, host.PlayerSessionToken);
        Assert.Equal(HttpStatusCode.Created, initialized.StatusCode);
        using var game = await Send(client, HttpMethod.Get, $"/api/rooms/{host.RoomId}/game", member.PlayerSessionToken);
        Assert.Equal(HttpStatusCode.OK, game.StatusCode);
        var state = await game.Content.ReadFromJsonAsync<JsonElement>();
        var own = state.GetProperty("characters").EnumerateArray().Single(c => c.GetProperty("ownerPlayerId").GetGuid() == member.PlayerId);
        Assert.Equal(draft.Profile.Name, own.GetProperty("name").GetString());
        Assert.NotEqual(member.PlayerId, own.GetProperty("characterId").GetGuid());
        using var after = await Send(client, HttpMethod.Post, path + "/submit", member.PlayerSessionToken, JsonContent.Create(draft));
        Assert.Equal(HttpStatusCode.Conflict, after.StatusCode);
        using var afterRoll = await Send(client, HttpMethod.Post, path + "/roll-luck", member.PlayerSessionToken);
        Assert.Equal(HttpStatusCode.Conflict, afterRoll.StatusCode);
    }

    [Fact]
    public async Task RoomSheets_StrictBodyAndLuckTicketOwnership()
    {
        using var client = factory.CreateClient();
        var host = await CreateRoom(client, "Host");
        var member = await Join(client, host, "Member");
        var path = $"/api/rooms/{host.RoomId}/game/characters";
        var draft = Coc7CharacterValidationTests.BuildValidPrivateInvestigatorPointBuyDraft();
        var json = JsonSerializer.Serialize(draft, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        foreach (var invalid in new[]
        {
            json.Insert(1, "\"ownerPlayerId\":\"" + host.PlayerId + "\","),
            json.Insert(1, "\"schemaVersion\":1,"),
            json.Replace("\"luck\":55", "\"luck\":\"55\""),
            new string(' ', 65537)
        })
        {
            using var rejected = await Send(client, HttpMethod.Post, path + "/submit", member.PlayerSessionToken,
                new StringContent(invalid, Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        }

        using var roll = await Send(client, HttpMethod.Post, path + "/roll-luck", host.PlayerSessionToken);
        Assert.Equal(HttpStatusCode.OK, roll.StatusCode);
        var ticket = await roll.Content.ReadFromJsonAsync<JsonElement>();
        var rolled = draft with { Luck = ticket.GetProperty("luck").GetInt32(), LuckTicketId = ticket.GetProperty("ticketId").GetGuid() };
        using var stolen = await Send(client, HttpMethod.Post, path + "/submit", member.PlayerSessionToken, JsonContent.Create(rolled));
        Assert.Equal(HttpStatusCode.BadRequest, stolen.StatusCode);
        using var accepted = await Send(client, HttpMethod.Post, path + "/submit", host.PlayerSessionToken, JsonContent.Create(rolled));
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        using var replayed = await Send(client, HttpMethod.Post, path + "/submit", host.PlayerSessionToken, JsonContent.Create(rolled));
        Assert.Equal(HttpStatusCode.BadRequest, replayed.StatusCode);
        using var view = await Send(client, HttpMethod.Get, path, member.PlayerSessionToken);
        var result = await view.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(JsonValueKind.Null, result.GetProperty("ownSheet").ValueKind);
    }

    private static async Task<Created> CreateRoom(HttpClient client, string nickname)
    {
        using var response = await client.PostAsJsonAsync("/api/rooms", new { nickname, maxPlayers = 3 });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return Assert.IsType<Created>(await response.Content.ReadFromJsonAsync<Created>());
    }

    private static async Task<Joined> Join(HttpClient client, Created host, string nickname)
    {
        using var response = await client.PostAsJsonAsync("/api/rooms/join", new { inviteCode = host.InviteCode, nickname });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return Assert.IsType<Joined>(await response.Content.ReadFromJsonAsync<Joined>());
    }

    private static async Task<HttpResponseMessage> Send(HttpClient client, HttpMethod method, string path, string? token, HttpContent? content = null)
    {
        using var request = new HttpRequestMessage(method, path) { Content = content };
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return await client.SendAsync(request);
    }

    private sealed record Created(Guid RoomId, Guid PlayerId, string InviteCode, string PlayerSessionToken);
    private sealed record Joined(Guid PlayerId, string PlayerSessionToken);
}
