using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Trpg.Multiplayer.Api.Rooms;
using Trpg.Multiplayer.Api.Ai.Narrative;
using Trpg.Multiplayer.Api.Ai.Proposals;
using Trpg.Multiplayer.Api.Ai.Runtime;
using Trpg.Multiplayer.Api.Gameplay;
using Trpg.Multiplayer.Api.Persistence;
using Trpg.Multiplayer.Api.Scenario;
using Trpg.Multiplayer.Api.Tests.Characters;
using Xunit;

namespace Trpg.Multiplayer.Api.Tests.Persistence;

public sealed class CampaignCheckpointHttpTests
{
    [Fact]
    public async Task Resume_ThreeOriginalMembersAcrossIsolatedHostReopen_PreservesExactScenarioAndKnowledge()
    {
        using var db = new TempSqliteDatabaseScope();
        Guid campaignId;
        Session host;
        Session member;
        Session third;
        Guid characterId;
        ScenarioRef pinned;
        using (var app = Start(db))
        using (var client = app.CreateClient())
        {
            host = await CreateAsync(client, "Host");
            member = await JoinAsync(client, host);
            third = await JoinAsync(client, host, "Third");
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
            foreach (var participant in new[] { host, member, third })
            {
                using var submit = await SendAsync(client, HttpMethod.Post, game + "/characters/submit", participant, JsonContent.Create(draft));
                Assert.Equal(HttpStatusCode.OK, submit.StatusCode);
            }

            using var initialized = await SendAsync(client, HttpMethod.Post, game + "/initialize-from-sheets", host);
            var initial = await ReadAsync(initialized, HttpStatusCode.Created);
            characterId = initial.GetProperty("characters").EnumerateArray()
                .Single(character => character.GetProperty("ownerPlayerId").GetGuid() == member.PlayerId)
                .GetProperty("characterId").GetGuid();
            using var search = await SendAsync(client, HttpMethod.Post, game + "/investigation/search", member,
                JsonContent.Create(new { expectedGameRevision = 1, characterId, actionId = "inspect-logbook" }));
            Assert.Equal(HttpStatusCode.OK, search.StatusCode);
            using var travel = await SendAsync(client, HttpMethod.Post, game + "/investigation/travel", member,
                JsonContent.Create(new { expectedGameRevision = 2, characterId, exitId = "foyer-to-stairwell" }));
            Assert.Equal(HttpStatusCode.OK, travel.StatusCode);

            var rooms = app.Services.GetRequiredService<IRoomStore>();
            Assert.True(rooms.TryGet(host.RoomId, out var activeRoom));
            var history = AiNarrativeHistory.Create(host.RoomId.ToString("D"))
                .TryAppend(new AiNarrativeProposal(Guid.NewGuid(), 3, "战役公开叙事"), 0, 3).History;
            var gate = app.Services.GetRequiredService<RoomMutationDeliveryGate>();
            Assert.True(await gate.RunAsync(host.RoomId, () => Task.FromResult(app.Services
                .GetRequiredService<AiNarrativeRuntimeOrchestrator>()
                .TryRestoreCheckpointUnderGate(activeRoom!, 3, history))));

            using var saved = await SaveAsync(client, host, 0);
            var summary = await ReadAsync(saved, HttpStatusCode.OK);
            campaignId = summary.GetProperty("campaignId").GetGuid();
            Assert.NotEqual(host.RoomId, campaignId);
            Assert.Equal(1, summary.GetProperty("checkpointRevision").GetInt64());
            Assert.Equal(3, summary.GetProperty("gameRevision").GetInt64());
            Assert.Equal(6, summary.EnumerateObject().Count());
            using var active = await ResumeAsync(client, $"/api/campaigns/{campaignId:D}/resume", host.RecoveryProof);
            Assert.Equal(CheckpointErrorCodes.RoomAlreadyActive,
                (await ReadAsync(active, HttpStatusCode.Conflict)).GetProperty("code").GetString());
            using var stale = await SaveAsync(client, host, 0);
            Assert.Equal(1, (await ReadAsync(stale, HttpStatusCode.Conflict)).GetProperty("currentCheckpointRevision").GetInt64());

            // The browser can lose the response, then read metadata without fetching canonical state.
            using var metadata = await SendAsync(client, HttpMethod.Get, checkpoint, host);
            Assert.Equal(campaignId, (await ReadAsync(metadata, HttpStatusCode.OK)).GetProperty("checkpoint").GetProperty("campaignId").GetGuid());
        }

        var repository = db.CreateRepository();
        using var reopened = Start(db, repository);
        using var restartedClient = reopened.CreateClient();
        var resumePath = $"/api/campaigns/{campaignId:D}/resume";
        using var oldToken = await SendAsync(restartedClient, HttpMethod.Get, PathFor(host), host);
        Assert.Equal(HttpStatusCode.Unauthorized, oldToken.StatusCode);
        using var missing = await ResumeAsync(restartedClient, resumePath, null);
        Assert.Equal(HttpStatusCode.Unauthorized, missing.StatusCode);
        using var wrongCampaign = await ResumeAsync(restartedClient, $"/api/campaigns/{Guid.NewGuid():D}/resume", host.RecoveryProof);
        Assert.Equal(HttpStatusCode.Unauthorized, wrongCampaign.StatusCode);
        var spoofedHost = $"{host.RoomId:N}.{host.PlayerId:N}.{member.RecoveryProof.Split('.')[2]}";
        using var wrong = await ResumeAsync(restartedClient, resumePath, spoofedHost);
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        using var hostRequired = await ResumeAsync(restartedClient, resumePath, member.RecoveryProof);
        Assert.Equal(CheckpointErrorCodes.HostMustResume,
            (await ReadAsync(hostRequired, HttpStatusCode.Conflict)).GetProperty("code").GetString());

        repository.BeforeCommitHook = _ => throw new IOException("Synthetic private resume failure");
        using var failed = await ResumeAsync(restartedClient, resumePath, host.RecoveryProof);
        Assert.Equal(CheckpointErrorCodes.StorageUnavailable,
            (await ReadAsync(failed, HttpStatusCode.ServiceUnavailable)).GetProperty("code").GetString());
        Assert.False(reopened.Services.GetRequiredService<IRoomStore>().Exists(host.RoomId));
        Assert.False(reopened.Services.GetRequiredService<IGameStateStore>().Exists(host.RoomId));
        Assert.Null(reopened.Services.GetRequiredService<RoomScenarioCatalog>().GetPinned(host.RoomId));
        Assert.Equal(1, (await repository.LoadLatestAsync(campaignId)).Value!.Envelope.CheckpointRevision);
        repository.BeforeCommitHook = null;

        await using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = db.DatabasePath,
            Pooling = false
        }.ToString()))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT payload_sha256 FROM campaign_checkpoints WHERE campaign_id = $campaign";
            command.Parameters.AddWithValue("$campaign", campaignId.ToString("D"));
            var originalHash = (string)(await command.ExecuteScalarAsync())!;
            command.CommandText = "UPDATE campaign_checkpoints SET payload_sha256 = $hash WHERE campaign_id = $campaign";
            var hash = command.Parameters.AddWithValue("$hash", new string('0', 64));
            Assert.Equal(1, await command.ExecuteNonQueryAsync());
            using var corrupted = await ResumeAsync(restartedClient, resumePath, host.RecoveryProof);
            Assert.Equal(CheckpointErrorCodes.DataCorrupted,
                (await ReadAsync(corrupted, HttpStatusCode.ServiceUnavailable)).GetProperty("code").GetString());
            Assert.False(reopened.Services.GetRequiredService<IRoomStore>().Exists(host.RoomId));
            Assert.False(reopened.Services.GetRequiredService<IGameStateStore>().Exists(host.RoomId));
            hash.Value = originalHash;
            Assert.Equal(1, await command.ExecuteNonQueryAsync());
        }

        var claims = await Task.WhenAll(ResumeAsync(restartedClient, resumePath, host.RecoveryProof),
            ResumeAsync(restartedClient, resumePath, host.RecoveryProof));
        using var hostSuccess = Assert.Single(claims, claim => claim.StatusCode == HttpStatusCode.OK);
        using var hostReplay = Assert.Single(claims, claim => claim.StatusCode == HttpStatusCode.Unauthorized);
        var resumedHost = await ReadResumedAsync(hostSuccess, host);
        using var duplicateHost = await ResumeAsync(restartedClient, resumePath, resumedHost.RecoveryProof);
        Assert.Equal(HttpStatusCode.Conflict, duplicateHost.StatusCode);
        using var secondClaim = await ResumeAsync(restartedClient, resumePath, member.RecoveryProof);
        var resumedMember = await ReadResumedAsync(secondClaim, member);
        using var thirdClaim = await ResumeAsync(restartedClient, resumePath, third.RecoveryProof);
        var resumedThird = await ReadResumedAsync(thirdClaim, third);
        Assert.Equal(3, new[] { resumedHost, resumedMember, resumedThird }.Select(item => item.PlayerSessionToken).Distinct().Count());
        Assert.Equal(3, new[] { resumedHost, resumedMember, resumedThird }.Select(item => item.RecoveryProof).Distinct().Count());
        using var memberReplay = await ResumeAsync(restartedClient, resumePath, member.RecoveryProof);
        Assert.Equal(HttpStatusCode.Unauthorized, memberReplay.StatusCode);

        foreach (var participant in new[] { resumedHost, resumedMember, resumedThird })
        {
            using var game = await SendAsync(restartedClient, HttpMethod.Get, PathFor(participant) + "/game", participant);
            var projection = await ReadAsync(game, HttpStatusCode.OK);
            Assert.Equal(3, projection.GetProperty("revision").GetInt64());
            Assert.Equal(3, projection.GetProperty("characters").GetArrayLength());
            var scenario = projection.GetProperty("scenario");
            Assert.Equal(pinned.ContentSha256, scenario.GetProperty("scenarioRef").GetProperty("contentSha256").GetString());
            Assert.Equal("clock-stairwell", scenario.GetProperty("currentScene").GetProperty("sceneId").GetString());
            var clues = scenario.GetProperty("viewerDiscoveredClues").EnumerateArray();
            if (participant.PlayerId == member.PlayerId)
            {
                Assert.Equal("clue-torn-log", Assert.Single(clues).GetProperty("clueId").GetString());
                Assert.Contains(projection.GetProperty("characters").EnumerateArray(),
                    character => character.GetProperty("characterId").GetGuid() == characterId
                        && character.GetProperty("ownerPlayerId").GetGuid() == member.PlayerId);
            }
            else
            {
                Assert.Empty(clues);
            }
        }

        using var forbiddenSave = await SaveAsync(restartedClient, resumedMember, 4);
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenSave.StatusCode);
        using var staleSave = await SaveAsync(restartedClient, resumedHost, 1);
        Assert.Equal(4, (await ReadAsync(staleSave, HttpStatusCode.Conflict)).GetProperty("currentCheckpointRevision").GetInt64());

        var loaded = await repository.LoadLatestAsync(campaignId);
        Assert.True(loaded.IsSuccess, loaded.ErrorCode);
        var stored = loaded.Value!.Envelope;
        Assert.Equal(pinned.ContentSha256, stored.ScenarioRef!.ContentSha256);
        Assert.Equal(pinned.Version, stored.ScenarioRef.Version);
        Assert.Equal(3, stored.CharacterSheets.Sheets.Count);
        var runtime = reopened.Services.GetRequiredService<AiNarrativeRuntimeOrchestrator>();
        var historyAfter = runtime.CaptureForCheckpointUnderGate(host.RoomId).History!;
        Assert.Equal(1, historyAfter.Sequence);
        Assert.Equal("战役公开叙事", Assert.Single(historyAfter.Entries).Narrative);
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
        foreach (var proof in new[] { host.RecoveryProof, member.RecoveryProof, third.RecoveryProof,
            resumedHost.RecoveryProof, resumedMember.RecoveryProof, resumedThird.RecoveryProof })
        {
            Assert.DoesNotContain(proof, encoded, StringComparison.Ordinal);
            Assert.DoesNotContain(proof.Split('.')[2], encoded, StringComparison.Ordinal);
        }

        using var savedAgain = await SaveAsync(restartedClient, resumedHost, 4);
        Assert.Equal(5, (await ReadAsync(savedAgain, HttpStatusCode.OK)).GetProperty("checkpointRevision").GetInt64());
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

    private static async Task<Session> JoinAsync(HttpClient client, Session host, string nickname = "Member")
    {
        using var response = await client.PostAsJsonAsync("/api/rooms/join", new { inviteCode = host.InviteCode, nickname });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<Session>())! with { RoomId = host.RoomId };
    }

    private static Task<HttpResponseMessage> ResumeAsync(HttpClient client, string path, string? recoveryProof) =>
        client.PostAsJsonAsync(path, new { recoveryProof });

    private static async Task<Session> ReadResumedAsync(HttpResponseMessage response, Session previous)
    {
        var body = await ReadAsync(response, HttpStatusCode.OK);
        Assert.Equal("no-store", response.Headers.CacheControl!.ToString());
        Assert.Equal(previous.PlayerId, body.GetProperty("playerId").GetGuid());
        var room = body.GetProperty("room");
        Assert.Equal(previous.RoomId, room.GetProperty("roomId").GetGuid());
        Assert.Equal(string.Empty, room.GetProperty("inviteCode").GetString());
        Assert.Equal(3, room.GetProperty("players").GetArrayLength());
        var token = body.GetProperty("playerSessionToken").GetString()!;
        var proof = body.GetProperty("recoveryProof").GetString()!;
        Assert.NotEqual(previous.PlayerSessionToken, token);
        Assert.NotEqual(previous.RecoveryProof, proof);
        return previous with { PlayerSessionToken = token, RecoveryProof = proof };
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

    private sealed record Session(Guid RoomId, Guid PlayerId, string PlayerSessionToken, string InviteCode, string RecoveryProof);

    private sealed class SuccessfulDice : IDiceRoller
    {
        public PercentileDiceRoll RollPercentile(int bonusDice, int penaltyDice) => new(1, [1]);

        public GenericDiceRoll RollDice(DiceRollRequest request) => throw new InvalidOperationException("Unexpected roll.");
    }
}
