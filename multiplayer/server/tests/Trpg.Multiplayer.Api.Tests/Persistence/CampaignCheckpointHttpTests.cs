using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Trpg.Multiplayer.Api.Gameplay;
using Trpg.Multiplayer.Api.Persistence;
using Trpg.Multiplayer.Api.Scenario;
using Trpg.Multiplayer.Api.Tests.Characters;
using Xunit;

namespace Trpg.Multiplayer.Api.Tests.Persistence;

public sealed class CampaignCheckpointHttpTests
{
    [Fact]
    public async Task Save_UsesExactScenarioAndOwnerKnowledge_AndReopensSqliteWithoutResurrectingSessions()
    {
        using var db = new TempSqliteDatabaseScope();
        Guid campaignId;
        Session host;
        Session member;
        ScenarioRef pinned;
        using (var app = Start(db))
        using (var client = app.CreateClient())
        {
            host = await CreateAsync(client, "Host");
            member = await JoinAsync(client, host);
            var outsider = await CreateAsync(client, "Outsider");
            var checkpoint = PathFor(host) + "/checkpoint";
            using var noSession = await SendAsync(client, HttpMethod.Get, checkpoint);
            Assert.Equal(HttpStatusCode.Unauthorized, noSession.StatusCode);
            using var crossRoom = await SendAsync(client, HttpMethod.Post, checkpoint + "?expectedCheckpointRevision=0", outsider);
            Assert.Equal(HttpStatusCode.Forbidden, crossRoom.StatusCode);
            using var nonHost = await SendAsync(client, HttpMethod.Post, checkpoint + "?expectedCheckpointRevision=0", member);
            Assert.Equal(HttpStatusCode.Forbidden, nonHost.StatusCode);

            var scenarioJson = BuiltInExampleScenario.RawJson.Replace(BuiltInExampleScenario.ScenarioId, "durable-exact-pin", StringComparison.Ordinal);
            using var imported = await SendAsync(client, HttpMethod.Post, PathFor(host) + "/scenarios/import", host,
                new StringContent(scenarioJson, Encoding.UTF8, "application/json"));
            var importedBody = await ReadAsync(imported, HttpStatusCode.OK);
            pinned = importedBody.GetProperty("ref").Deserialize<ScenarioRef>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
            using var pinResponse = await SendAsync(client, HttpMethod.Post, PathFor(host) + "/scenarios/pin", host, JsonContent.Create(pinned));
            Assert.Equal(HttpStatusCode.OK, pinResponse.StatusCode);
            using var versionTwo = await SendAsync(client, HttpMethod.Post, PathFor(host) + "/scenarios/import", host,
                new StringContent(scenarioJson.Replace("\"version\": 1", "\"version\": 2", StringComparison.Ordinal),
                    Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.OK, versionTwo.StatusCode);

            var game = PathFor(host) + "/game";
            var draft = Coc7CharacterValidationTests.BuildValidPrivateInvestigatorPointBuyDraft();
            foreach (var participant in new[] { host, member })
            {
                using var submit = await SendAsync(client, HttpMethod.Post, game + "/characters/submit", participant, JsonContent.Create(draft));
                Assert.Equal(HttpStatusCode.OK, submit.StatusCode);
            }

            using var initialized = await SendAsync(client, HttpMethod.Post, game + "/initialize-from-sheets", host);
            var initial = await ReadAsync(initialized, HttpStatusCode.Created);
            var characterId = initial.GetProperty("characters").EnumerateArray()
                .Single(character => character.GetProperty("ownerPlayerId").GetGuid() == member.PlayerId)
                .GetProperty("characterId").GetGuid();
            using var search = await SendAsync(client, HttpMethod.Post, game + "/investigation/search", member,
                JsonContent.Create(new { expectedGameRevision = 1, characterId, actionId = "inspect-logbook" }));
            Assert.Equal(HttpStatusCode.OK, search.StatusCode);
            using var travel = await SendAsync(client, HttpMethod.Post, game + "/investigation/travel", member,
                JsonContent.Create(new { expectedGameRevision = 2, characterId, exitId = "foyer-to-stairwell" }));
            Assert.Equal(HttpStatusCode.OK, travel.StatusCode);

            using var saved = await SaveAsync(client, host, 0);
            var summary = await ReadAsync(saved, HttpStatusCode.OK);
            campaignId = summary.GetProperty("campaignId").GetGuid();
            Assert.NotEqual(host.RoomId, campaignId);
            Assert.Equal(1, summary.GetProperty("checkpointRevision").GetInt64());
            Assert.Equal(3, summary.GetProperty("gameRevision").GetInt64());
            Assert.Equal(6, summary.EnumerateObject().Count());
            using var stale = await SaveAsync(client, host, 0);
            Assert.Equal(1, (await ReadAsync(stale, HttpStatusCode.Conflict)).GetProperty("currentCheckpointRevision").GetInt64());

            // The browser can lose the response, then read metadata without fetching canonical state.
            using var metadata = await SendAsync(client, HttpMethod.Get, checkpoint, host);
            Assert.Equal(campaignId, (await ReadAsync(metadata, HttpStatusCode.OK)).GetProperty("checkpoint").GetProperty("campaignId").GetGuid());
        }

        using var reopened = Start(db);
        using var restartedClient = reopened.CreateClient();
        using var oldToken = await SendAsync(restartedClient, HttpMethod.Get, PathFor(host) + "/checkpoint", host);
        Assert.Equal(HttpStatusCode.Unauthorized, oldToken.StatusCode);
        var repository = reopened.Services.GetRequiredService<ICampaignCheckpointRepository>();
        var loaded = await repository.LoadLatestAsync(campaignId);
        Assert.True(loaded.IsSuccess, loaded.ErrorCode);
        var stored = loaded.Value!.Envelope;
        Assert.Equal(pinned.ContentSha256, stored.ScenarioRef!.ContentSha256);
        Assert.Equal(pinned.Version, stored.ScenarioRef.Version);
        Assert.Equal(2, stored.CharacterSheets.Sheets.Count);
        var progress = Assert.IsType<ScenarioRuntimeCheckpointV1>(stored.ScenarioRuntime);
        Assert.Equal("clock-stairwell", progress.CurrentSceneId);
        Assert.Equal(1, progress.TransitionCount);
        Assert.Equal(member.PlayerId, Assert.Single(progress.OwnerClues).OwnerPlayerId);
        Assert.Equal(member.PlayerId, Assert.Single(progress.Attempts).PlayerId);
        Assert.NotNull(ScenarioJsonImporter.ParseAndValidate(progress.CanonicalDefinition).Definition);
        Assert.Null(stored.RoomMembership.AiConfiguration);
        var encoded = Encoding.UTF8.GetString(CheckpointCodec.Encode(stored).Value!.AsSpan());
        Assert.DoesNotContain(host.PlayerSessionToken, encoded, StringComparison.Ordinal);
        Assert.DoesNotContain(member.PlayerSessionToken, encoded, StringComparison.Ordinal);
        Assert.DoesNotContain(host.InviteCode, encoded, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Save_RefusesPendingNarrative_AndTransactionFailureKeepsPreviousSave()
    {
        using var db = new TempSqliteDatabaseScope();
        var repository = db.CreateRepository();
        using var app = Start(db, repository);
        using var client = app.CreateClient();
        var host = await CreateAsync(client, "Host");
        var game = PathFor(host) + "/game";
        using var initialized = await SendAsync(client, HttpMethod.Post, game + "/initialize", host,
            JsonContent.Create(new
            {
                characters = new[]
                {
                    new
                    {
                        playerId = host.PlayerId,
                        name = "Investigator",
                        checkValues = new { spotHidden = 75 },
                        health = new { currentHp = 10, maxHp = 10, con = 50 }
                    }
                }
            }));
        var initial = await ReadAsync(initialized, HttpStatusCode.Created);

        using var saved = await SaveAsync(client, host, 0);
        var summary = await ReadAsync(saved, HttpStatusCode.OK);
        var campaignId = summary.GetProperty("campaignId").GetGuid();
        repository.BeforeCommitHook = _ => throw new IOException("Synthetic private storage failure");
        using var failure = await SaveAsync(client, host, 1);
        var failureBody = await ReadAsync(failure, HttpStatusCode.ServiceUnavailable);
        Assert.Equal(CheckpointErrorCodes.StorageUnavailable, failureBody.GetProperty("code").GetString());
        Assert.DoesNotContain("Synthetic", failureBody.GetRawText(), StringComparison.Ordinal);
        Assert.Equal(1, (await repository.LoadLatestAsync(campaignId)).Value!.Envelope.CheckpointRevision);
        Assert.Equal(CheckpointErrorCode.NotFound, (await repository.LoadRevisionAsync(campaignId, 2)).Error);
        repository.BeforeCommitHook = null;
        using var retried = await SaveAsync(client, host, 1);
        Assert.Equal(2, (await ReadAsync(retried, HttpStatusCode.OK)).GetProperty("checkpointRevision").GetInt64());

        var characterId = initial.GetProperty("characters")[0].GetProperty("characterId").GetGuid();
        using var declared = await SendAsync(client, HttpMethod.Post, game + "/narrative/declare", host,
            JsonContent.Create(new { expectedGameRevision = 1, characterId, actionText = "Only a pending declaration" }));
        Assert.Equal(HttpStatusCode.OK, declared.StatusCode);
        using var pending = await SaveAsync(client, host, 2);
        Assert.Equal(CheckpointErrorCodes.UnsupportedRuntimeState,
            (await ReadAsync(pending, HttpStatusCode.Conflict)).GetProperty("code").GetString());
        Assert.Equal(2, (await repository.LoadLatestAsync(campaignId)).Value!.Envelope.CheckpointRevision);
    }

    private static WebApplicationFactory<Program> Start(TempSqliteDatabaseScope db, SqliteCampaignCheckpointRepository? repository = null) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<ICampaignCheckpointRepository>(repository ?? db.CreateRepository());
            services.AddSingleton<IDiceRoller>(new SuccessfulDice());
        }));

    private static string PathFor(Session session) => $"/api/rooms/{session.RoomId:D}";

    private static async Task<Session> CreateAsync(HttpClient client, string nickname)
    {
        using var response = await client.PostAsJsonAsync("/api/rooms", new { nickname, maxPlayers = 3 });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<Session>())!;
    }

    private static async Task<Session> JoinAsync(HttpClient client, Session host)
    {
        using var response = await client.PostAsJsonAsync("/api/rooms/join", new { inviteCode = host.InviteCode, nickname = "Member" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<Session>())!;
    }

    private static Task<HttpResponseMessage> SaveAsync(HttpClient client, Session host, long expectedRevision) =>
        SendAsync(client, HttpMethod.Post, PathFor(host) + $"/checkpoint?expectedCheckpointRevision={expectedRevision}", host);

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string path,
        Session? session = null, HttpContent? content = null)
    {
        using var message = new HttpRequestMessage(method, path) { Content = content };
        if (session is not null)
        {
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.PlayerSessionToken);
        }

        return await client.SendAsync(message);
    }

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        Assert.Equal(status, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private sealed record Session(Guid RoomId, Guid PlayerId, string PlayerSessionToken, string InviteCode);

    private sealed class SuccessfulDice : IDiceRoller
    {
        public PercentileDiceRoll RollPercentile(int bonusDice, int penaltyDice) => new(1, [1]);

        public GenericDiceRoll RollDice(DiceRollRequest request) => throw new InvalidOperationException("Unexpected roll.");
    }
}
