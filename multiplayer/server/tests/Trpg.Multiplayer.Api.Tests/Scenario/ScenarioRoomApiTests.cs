using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Trpg.Multiplayer.Api.Gameplay;
using Trpg.Multiplayer.Api.Scenario;
using Trpg.Multiplayer.Api.Tests.Characters;
using Xunit;

namespace Trpg.Multiplayer.Api.Tests.Scenario;

public sealed class ScenarioRoomApiTests(WebApplicationFactory<Program> factory)
    : IClassFixture<WebApplicationFactory<Program>>
{
    [Fact]
    public async Task CatalogAndPin_RequireRoomMembershipAndHostAuthority()
    {
        using var client = factory.CreateClient();
        var host = await CreateRoom(client, "Host");
        var member = await Join(client, host, "Member");
        var outsider = await CreateRoom(client, "Outsider");
        var path = ScenarioPath(host);
        var builtIn = BuiltInExampleScenario.LoadValidatedPackage().Ref;
        using var noSession = await Send(client, HttpMethod.Get, path, null);
        Assert.Equal(HttpStatusCode.Unauthorized, noSession.StatusCode);
        using var crossRoom = await Send(client, HttpMethod.Get, path, outsider.PlayerSessionToken);
        Assert.Equal(HttpStatusCode.Forbidden, crossRoom.StatusCode);
        foreach (var operation in new[] { "/preview", "/import", "/pin" })
        {
            using var denied = await Send(client, HttpMethod.Post, path + operation, member.PlayerSessionToken);
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        }

        using var response = await Send(client, HttpMethod.Get, path, member.PlayerSessionToken);
        var view = await ReadOk(response);
        Assert.Equal(builtIn.ScenarioId, view.GetProperty("catalog")[0].GetProperty("ref").GetProperty("scenarioId").GetString());
        Assert.Equal(JsonValueKind.Null, view.GetProperty("pinned").ValueKind);
    }

    [Fact]
    public async Task ImportedScenario_ThreePreparedCharactersProgressWithoutSharingPrivateClues()
    {
        var dice = new ScenarioDice();
        using var configured = factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services => services.AddSingleton<IDiceRoller>(dice)));
        using var client = configured.CreateClient();
        var definition = BuiltInExampleScenario.LoadValidatedPackage().Definition;
        var host = await CreateRoom(client, "Host");
        var second = await Join(client, host, "Second");
        var third = await Join(client, host, "Third");
        var outsider = await CreateRoom(client, "Other");
        var path = ScenarioPath(host);
        var raw = BuiltInExampleScenario.RawJson.Replace(BuiltInExampleScenario.ScenarioId, "private-room-example", StringComparison.Ordinal);
        var v2 = raw.Replace("\"version\": 1", "\"version\": 2", StringComparison.Ordinal);

        using var invalid = await Send(client, HttpMethod.Post, path + "/preview", host.PlayerSessionToken,
            Raw(raw.Insert(1, "\"schemaVersion\":1,")));
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);

        using var preview = await Send(client, HttpMethod.Post, path + "/preview", host.PlayerSessionToken, Raw(raw));
        var previewView = await ReadOk(preview);
        AssertSecretsAbsent(previewView, definition);
        Assert.False(previewView.GetProperty("wasAlreadyPresent").GetBoolean());
        using var beforeImport = await Send(client, HttpMethod.Get, path, second.PlayerSessionToken);
        Assert.Single((await ReadOk(beforeImport)).GetProperty("catalog").EnumerateArray());

        using var imported = await Send(client, HttpMethod.Post, path + "/import", host.PlayerSessionToken, Raw(raw));
        var importedView = await ReadOk(imported);
        AssertSecretsAbsent(importedView, definition);
        var exactRef = importedView.GetProperty("ref").Deserialize<ScenarioRef>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        Assert.Equal(previewView.GetProperty("ref").GetRawText(), importedView.GetProperty("ref").GetRawText());

        using var outsiderView = await Send(client, HttpMethod.Get, ScenarioPath(outsider), outsider.PlayerSessionToken);
        Assert.Single((await ReadOk(outsiderView)).GetProperty("catalog").EnumerateArray());
        using var outsiderPin = await Send(client, HttpMethod.Post, ScenarioPath(outsider) + "/pin", outsider.PlayerSessionToken,
            JsonContent.Create(exactRef));
        Assert.Equal(HttpStatusCode.NotFound, outsiderPin.StatusCode);
        var wrongHash = exactRef with { ContentSha256 = new string('0', 64) };
        using var wrongPin = await Send(client, HttpMethod.Post, path + "/pin", host.PlayerSessionToken, JsonContent.Create(wrongHash));
        Assert.Equal(HttpStatusCode.Conflict, wrongPin.StatusCode);
        using var pin = await Send(client, HttpMethod.Post, path + "/pin", host.PlayerSessionToken, JsonContent.Create(exactRef));
        Assert.Equal(HttpStatusCode.OK, pin.StatusCode);
        using var identicalPin = await Send(client, HttpMethod.Post, path + "/pin", host.PlayerSessionToken, JsonContent.Create(exactRef));
        Assert.Equal(HttpStatusCode.OK, identicalPin.StatusCode);
        using var versionTwo = await Send(client, HttpMethod.Post, path + "/import", host.PlayerSessionToken, Raw(v2));
        var v2View = await ReadOk(versionTwo);
        Assert.Equal(2, v2View.GetProperty("ref").GetProperty("version").GetInt32());
        using var repin = await Send(client, HttpMethod.Post, path + "/pin", host.PlayerSessionToken, JsonContent.Create(v2View.GetProperty("ref")));
        Assert.Equal(HttpStatusCode.Conflict, repin.StatusCode);
        using var memberPinned = await Send(client, HttpMethod.Get, path, third.PlayerSessionToken);
        var pinnedView = await ReadOk(memberPinned);
        AssertSecretsAbsent(pinnedView, definition);
        Assert.Equal(importedView.GetProperty("ref").GetRawText(),
            pinnedView.GetProperty("pinned").GetProperty("ref").GetRawText());

        var gamePath = $"/api/rooms/{host.RoomId}/game";
        var players = new[] { (host.PlayerId, host.PlayerSessionToken), (second.PlayerId, second.PlayerSessionToken), (third.PlayerId, third.PlayerSessionToken) };
        var draft = Coc7CharacterValidationTests.BuildValidPrivateInvestigatorPointBuyDraft();
        foreach (var (playerId, token) in players)
        {
            using var submit = await Send(client, HttpMethod.Post, gamePath + "/characters/submit", token,
                JsonContent.Create(draft with { Profile = draft.Profile with { Name = playerId.ToString() } }));
            Assert.Equal(HttpStatusCode.OK, submit.StatusCode);
        }

        using var initialized = await Send(client, HttpMethod.Post, gamePath + "/initialize-from-sheets", host.PlayerSessionToken);
        Assert.Equal(HttpStatusCode.Created, initialized.StatusCode);
        foreach (var (playerId, token) in players)
        {
            using var game = await Send(client, HttpMethod.Get, gamePath, token);
            var state = await ReadOk(game);
            Assert.Equal(1, state.GetProperty("revision").GetInt64());
            Assert.Equal(3, state.GetProperty("characters").GetArrayLength());
            Assert.Equal(JsonValueKind.Null, state.GetProperty("investigation").ValueKind);
            AssertSecretsAbsent(state, definition);
            var scenario = state.GetProperty("scenario");
            Assert.Equal(importedView.GetProperty("ref").GetRawText(), scenario.GetProperty("scenarioRef").GetRawText());
            Assert.Equal("tower-foyer", scenario.GetProperty("currentScene").GetProperty("sceneId").GetString());
            Assert.Empty(scenario.GetProperty("viewerDiscoveredClues").EnumerateArray());
            Assert.DoesNotContain("keeperGuide", state.GetRawText(), StringComparison.Ordinal);
            Assert.DoesNotContain("clue-torn-log", state.GetRawText(), StringComparison.Ordinal);
            Assert.Contains(state.GetProperty("characters").EnumerateArray(),
                character => character.GetProperty("ownerPlayerId").GetGuid() == playerId);
        }

        var hostCharacter = await GetCharacterId(client, gamePath, host.PlayerSessionToken, host.PlayerId);
        var memberCharacter = await GetCharacterId(client, gamePath, second.PlayerSessionToken, second.PlayerId);
        var thirdCharacter = await GetCharacterId(client, gamePath, third.PlayerSessionToken, third.PlayerId);
        var search = gamePath + "/investigation/search";
        var travel = gamePath + "/investigation/travel";
        using var stolen = await Send(client, HttpMethod.Post, search, host.PlayerSessionToken,
            JsonContent.Create(new { expectedGameRevision = 1, characterId = memberCharacter, actionId = "inspect-logbook" }));
        Assert.Equal(HttpStatusCode.Forbidden, stolen.StatusCode);
        using var invalidAction = await Send(client, HttpMethod.Post, search, second.PlayerSessionToken,
            JsonContent.Create(new { expectedGameRevision = 1, characterId = memberCharacter, actionId = "search-desk" }));
        Assert.Equal(HttpStatusCode.BadRequest, invalidAction.StatusCode);
        Assert.Equal(0, dice.PercentileCalls);

        using var success = await Send(client, HttpMethod.Post, search, second.PlayerSessionToken,
            JsonContent.Create(new { expectedGameRevision = 1, characterId = memberCharacter, actionId = "inspect-logbook" }));
        var successState = await ReadOk(success);
        var awardedClue = successState.GetProperty("scenario").GetProperty("viewerDiscoveredClues")[0];
        var expectedClue = definition.Scenes.Single(scene => scene.SceneId == "tower-foyer")
            .Actions.Single(action => action.ActionId == "inspect-logbook").PrivateClueReward!;
        Assert.Equal(expectedClue.Text, awardedClue.GetProperty("text").GetString());
        foreach (var token in new[] { host.PlayerSessionToken, third.PlayerSessionToken })
        {
            using var other = await Send(client, HttpMethod.Get, gamePath, token);
            var otherState = await ReadOk(other);
            AssertSecretsAbsent(otherState, definition);
            Assert.Empty(otherState.GetProperty("scenario").GetProperty("viewerDiscoveredClues").EnumerateArray());
        }

        using var stale = await Send(client, HttpMethod.Post, search, second.PlayerSessionToken,
            JsonContent.Create(new { expectedGameRevision = 1, characterId = memberCharacter, actionId = "inspect-logbook" }));
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal("stale_game_revision", (await stale.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        using var duplicate = await Send(client, HttpMethod.Post, search, second.PlayerSessionToken,
            JsonContent.Create(new { expectedGameRevision = 2, characterId = memberCharacter, actionId = "inspect-logbook" }));
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        Assert.Equal("investigation_already_attempted", (await duplicate.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        Assert.Equal(1, dice.PercentileCalls);

        using var failed = await Send(client, HttpMethod.Post, search, third.PlayerSessionToken,
            JsonContent.Create(new { expectedGameRevision = 2, characterId = thirdCharacter, actionId = "question-lin" }));
        var failedProjection = (await ReadOk(failed)).GetProperty("scenario");
        Assert.False(failedProjection.GetProperty("viewerLastAttempt").GetProperty("passed").GetBoolean());
        AssertSecretsAbsent(failedProjection, definition);

        using var moved = await Send(client, HttpMethod.Post, travel, third.PlayerSessionToken,
            JsonContent.Create(new { expectedGameRevision = 3, characterId = thirdCharacter, exitId = "foyer-to-stairwell" }));
        var movedView = (await ReadOk(moved)).GetProperty("scenario");
        Assert.Equal("clock-stairwell", movedView.GetProperty("currentScene").GetProperty("sceneId").GetString());
        Assert.DoesNotContain(movedView.GetProperty("availableExits").EnumerateArray(),
            exit => exit.GetProperty("exitId").GetString() == "stairwell-to-gears");

        using var stolenTravel = await Send(client, HttpMethod.Post, travel, host.PlayerSessionToken,
            JsonContent.Create(new { expectedGameRevision = 4, characterId = thirdCharacter, exitId = "stairwell-to-failure-ending" }));
        Assert.Equal(HttpStatusCode.Forbidden, stolenTravel.StatusCode);
        using var staleTravel = await Send(client, HttpMethod.Post, travel, host.PlayerSessionToken,
            JsonContent.Create(new { expectedGameRevision = 3, characterId = hostCharacter, exitId = "stairwell-to-failure-ending" }));
        Assert.Equal(HttpStatusCode.Conflict, staleTravel.StatusCode);
        using var locked = await Send(client, HttpMethod.Post, travel, host.PlayerSessionToken,
            JsonContent.Create(new { expectedGameRevision = 4, characterId = hostCharacter, exitId = "stairwell-to-gears" }));
        Assert.Equal(HttpStatusCode.BadRequest, locked.StatusCode);

        using var ending = await Send(client, HttpMethod.Post, travel, host.PlayerSessionToken,
            JsonContent.Create(new { expectedGameRevision = 4, characterId = hostCharacter, exitId = "stairwell-to-failure-ending" }));
        var endingState = await ReadOk(ending);
        Assert.Equal(5, endingState.GetProperty("revision").GetInt64());
        Assert.Equal("failure", endingState.GetProperty("scenario").GetProperty("currentScene").GetProperty("endingOutcome").GetString());
        AssertSecretsAbsent(endingState, definition);
        Assert.Equal(2, dice.PercentileCalls);

        using var closed = await Send(client, HttpMethod.Post, $"/api/rooms/{host.RoomId}/leave", host.PlayerSessionToken);
        Assert.Equal(HttpStatusCode.OK, closed.StatusCode);
        Assert.Null(configured.Services.GetRequiredService<RoomScenarioCatalog>().GetPinned(host.RoomId));
    }

    private static async Task<Guid> GetCharacterId(HttpClient client, string path, string token, Guid playerId)
    {
        using var response = await Send(client, HttpMethod.Get, path, token);
        return (await ReadOk(response)).GetProperty("characters").EnumerateArray()
            .Single(character => character.GetProperty("ownerPlayerId").GetGuid() == playerId)
            .GetProperty("characterId").GetGuid();
    }

    private static void AssertSecretsAbsent(JsonElement view, ScenarioDefinition definition)
    {
        var json = JsonSerializer.Serialize(view, new JsonSerializerOptions
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        });
        var secrets = definition.Scenes.SelectMany(scene => scene.Actions.Select(action => action.PrivateClueReward?.Text)
            .Concat(scene.Npcs.Select(npc => npc.KeeperNotes)).Append(scene.KeeperNotes)).Append(definition.KeeperGuide);
        foreach (var secret in secrets.OfType<string>())
        {
            Assert.DoesNotContain(secret, json, StringComparison.Ordinal);
        }
    }

    private sealed class ScenarioDice : IDiceRoller
    {
        public int PercentileCalls { get; private set; }

        public PercentileDiceRoll RollPercentile(int bonusDice, int penaltyDice)
        {
            var roll = ++PercentileCalls == 1 ? 1 : 100;
            return new PercentileDiceRoll(roll, [roll]);
        }

        public GenericDiceRoll RollDice(DiceRollRequest request) => throw new InvalidOperationException("Unexpected generic roll.");
    }

    private static string ScenarioPath(Created host) => $"/api/rooms/{host.RoomId}/scenarios";

    private static StringContent Raw(string value) => new(value, Encoding.UTF8, "application/json");

    private static async Task<JsonElement> ReadOk(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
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
