using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Trpg.Multiplayer.Api.Scenario;
using Xunit;

namespace Trpg.Multiplayer.Api.Tests.Scenario;

public sealed class ScenarioCanonicalHashAndCatalogTests
{
    private static string BuildSampleJson(
        string scenarioId = "harbor-bell",
        int version = 1,
        string keeperNotes = "仅服务端可见秘密笔记",
        string clueText = "仅发现者可见的隐藏线索内容",
        bool reverseUnorderedCollections = false,
        bool reverseIntentionalArrays = false)
    {
        var knownFacts = reverseIntentionalArrays
            ? "[\"已知事实二\", \"已知事实一\"]"
            : "[\"已知事实一\", \"已知事实二\"]";
        var themes = reverseUnorderedCollections
            ? "[\"主题乙\", \"主题甲\"]"
            : "[\"主题甲\", \"主题乙\"]";
        var recommendedSkills = reverseUnorderedCollections
            ? "[\"psychology\", \"spot_hidden\"]"
            : "[\"spot_hidden\", \"psychology\"]";
        var events = reverseUnorderedCollections
            ? """
              [
                { "eventId": "ev-b", "label": "事件乙", "publicSummary": "公开事件乙" },
                { "eventId": "ev-a", "label": "事件甲", "publicSummary": "公开事件甲" }
              ]
              """
            : """
              [
                { "eventId": "ev-a", "label": "事件甲", "publicSummary": "公开事件甲" },
                { "eventId": "ev-b", "label": "事件乙", "publicSummary": "公开事件乙" }
              ]
              """;
        var requiredEvents = reverseUnorderedCollections
            ? "[\"ev-b\", \"ev-a\"]"
            : "[\"ev-a\", \"ev-b\"]";
        var actions = reverseIntentionalArrays
            ? $$"""
              [
                { "actionId": "act-2", "label": "观察神情", "skillId": "psychology", "difficulty": "hard", "grantsPublicEventId": "ev-b" },
                { "actionId": "act-1", "label": "检查木箱", "skillId": "spot_hidden", "difficulty": "regular", "privateClueReward": { "clueId": "clue-1", "title": "木箱暗格", "text": "{{clueText}}" }, "grantsPublicEventId": "ev-a" }
              ]
              """
            : $$"""
              [
                { "actionId": "act-1", "label": "检查木箱", "skillId": "spot_hidden", "difficulty": "regular", "privateClueReward": { "clueId": "clue-1", "title": "木箱暗格", "text": "{{clueText}}" }, "grantsPublicEventId": "ev-a" },
                { "actionId": "act-2", "label": "观察神情", "skillId": "psychology", "difficulty": "hard", "grantsPublicEventId": "ev-b" }
              ]
              """;

        var sceneStart = $$"""
            {
              "sceneId": "scene-a",
              "title": "起点码头",
              "publicDescription": "海雾笼罩码头。",
              "isEnding": false,
              "keeperNotes": "{{keeperNotes}}",
              "npcs": [
                { "npcId": "npc-1", "name": "船夫", "publicDescriptor": "身穿雨衣。", "attitude": "沉默", "keeperNotes": "NPC秘密笔记" }
              ],
              "actions": {{actions}},
              "exits": [
                { "exitId": "exit-gated", "label": "进入密室", "targetSceneId": "ending-good", "requiredPublicEventIds": {{requiredEvents}} },
                { "exitId": "exit-fail", "label": "撤离码头", "targetSceneId": "ending-fail", "requiredPublicEventIds": [] }
              ]
            }
            """;
        var sceneGood = """
            {
              "sceneId": "ending-good",
              "title": "结局：真相大白",
              "publicDescription": "你揭开了谜团。",
              "isEnding": true,
              "endingOutcome": "resolved",
              "endingSummary": "调查完成。",
              "npcs": [],
              "actions": [],
              "exits": []
            }
            """;
        var sceneFail = """
            {
              "sceneId": "ending-fail",
              "title": "结局：雾中撤离",
              "publicDescription": "你离开了码头。",
              "isEnding": true,
              "endingOutcome": "failure",
              "endingSummary": "无功而返。",
              "npcs": [],
              "actions": [],
              "exits": []
            }
            """;

        var scenes = reverseUnorderedCollections
            ? $"[{sceneFail}, {sceneGood}, {sceneStart}]"
            : $"[{sceneStart}, {sceneGood}, {sceneFail}]";

        if (reverseUnorderedCollections)
        {
            // Different root property order and compact whitespace.
            return $$$"""{"version":{{{version}}},"title":"雾港测试","system":"coc7","schemaVersion":1,"scenarioId":"{{{scenarioId}}}","scenes":{{{scenes}}},"publicEvents":{{{events}}},"initialSceneId":"scene-a","keeperGuide":"总览秘密文本","metadata":{"themes":{{{themes}}},"recommendedSkills":{{{recommendedSkills}}},"era":"1920s","difficulty":"普通"},"briefing":{"opening":"雾气升起。","objectives":["查明异常"],"knownFacts":{{{knownFacts}}},"premise":"码头传出异响。","playerRole":"调查员"}}""";
        }

        return $$"""
        {
          "schemaVersion": 1,
          "scenarioId": "{{scenarioId}}",
          "version": {{version}},
          "title": "雾港测试",
          "system": "coc7",
          "metadata": {
            "era": "1920s",
            "difficulty": "普通",
            "themes": {{themes}},
            "recommendedSkills": {{recommendedSkills}}
          },
          "briefing": {
            "playerRole": "调查员",
            "premise": "码头传出异响。",
            "knownFacts": {{knownFacts}},
            "objectives": ["查明异常"],
            "opening": "雾气升起。"
          },
          "keeperGuide": "总览秘密文本",
          "initialSceneId": "scene-a",
          "publicEvents": {{events}},
          "scenes": {{scenes}}
        }
        """;
    }

    [Fact]
    public void CanonicalHash_IsDeterministicAcrossWhitespacePropertyOrderAndUnorderedSets()
    {
        var first = ScenarioJsonImporter.ParseAndValidate(BuildSampleJson(reverseUnorderedCollections: false));
        var second = ScenarioJsonImporter.ParseAndValidate(BuildSampleJson(reverseUnorderedCollections: true));

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.True(ScenarioIdentifiers.IsValidLowerHexSha256(first.Ref!.ContentSha256));
        Assert.Equal(first.Ref.ContentSha256, second.Ref!.ContentSha256);
    }

    [Fact]
    public void CanonicalHash_ChangesWhenIntentionalArrayOrderOrHiddenSecretsChange()
    {
        var baseline = ScenarioJsonImporter.ParseAndValidate(BuildSampleJson());
        var reorderedArrays = ScenarioJsonImporter.ParseAndValidate(BuildSampleJson(reverseIntentionalArrays: true));
        var alteredKeeperNotes = ScenarioJsonImporter.ParseAndValidate(BuildSampleJson(keeperNotes: "已修改的主持秘密"));
        var alteredClueText = ScenarioJsonImporter.ParseAndValidate(BuildSampleJson(clueText: "已修改的隐藏线索文本"));

        Assert.True(baseline.IsSuccess);
        Assert.True(reorderedArrays.IsSuccess);
        Assert.True(alteredKeeperNotes.IsSuccess);
        Assert.True(alteredClueText.IsSuccess);

        Assert.NotEqual(baseline.Ref!.ContentSha256, reorderedArrays.Ref!.ContentSha256);
        Assert.NotEqual(baseline.Ref.ContentSha256, alteredKeeperNotes.Ref!.ContentSha256);
        Assert.NotEqual(baseline.Ref.ContentSha256, alteredClueText.Ref!.ContentSha256);
    }

    [Fact]
    public void CatalogStore_SupportsIdempotentImport_RejectsConflictingVersion_AndPreservesPinnedVersions()
    {
        var store = new InMemoryScenarioCatalogStore();
        var host = ScenarioCallerContext.ForHost(Guid.NewGuid(), Guid.NewGuid());
        var service = new ScenarioManagementService(store);

        var v1Bytes = Encoding.UTF8.GetBytes(BuildSampleJson(version: 1));
        var v1ReorderedBytes = Encoding.UTF8.GetBytes(BuildSampleJson(version: 1, reverseUnorderedCollections: true));
        var v1ConflictBytes = Encoding.UTF8.GetBytes(BuildSampleJson(version: 1, keeperNotes: "冲突版本秘密"));
        var v2Bytes = Encoding.UTF8.GetBytes(BuildSampleJson(version: 2, keeperNotes: "第二版秘密"));

        var firstImport = service.Import(host, v1Bytes);
        Assert.True(firstImport.IsSuccess);
        Assert.False(firstImport.WasAlreadyPresent);
        var v1Ref = firstImport.Value!.Ref;

        // Idempotent identical import (different whitespace/key order, identical canonical hash).
        var idempotentImport = service.Import(host, v1ReorderedBytes);
        Assert.True(idempotentImport.IsSuccess);
        Assert.True(idempotentImport.WasAlreadyPresent);
        Assert.Equal(v1Ref, idempotentImport.Value!.Ref);

        // Conflicting same (scenarioId, version) with different content must be rejected.
        var conflictImport = service.Import(host, v1ConflictBytes);
        Assert.False(conflictImport.IsSuccess);
        Assert.Equal(ScenarioCatalogErrorCode.VersionConflict, conflictImport.Error!.Code);

        // Pin room to v1.
        var pinResult = service.PinToRoom(host, v1Ref);
        Assert.True(pinResult.IsSuccess);
        Assert.False(pinResult.WasAlreadyPresent);

        // Re-pinning identical ref is idempotent.
        var repinSame = service.PinToRoom(host, v1Ref);
        Assert.True(repinSame.IsSuccess);
        Assert.True(repinSame.WasAlreadyPresent);

        // Import v2; pinned room must still resolve v1 and reject silent replacement to v2.
        var v2Import = service.Import(host, v2Bytes);
        Assert.True(v2Import.IsSuccess);
        var v2Ref = v2Import.Value!.Ref;
        Assert.NotEqual(v1Ref.ContentSha256, v2Ref.ContentSha256);

        var pinnedBefore = service.GetPinnedSummary(host);
        Assert.True(pinnedBefore.IsSuccess);
        Assert.Equal(v1Ref, pinnedBefore.Value!.Ref);

        var replacePinAttempt = service.PinToRoom(host, v2Ref);
        Assert.False(replacePinAttempt.IsSuccess);
        Assert.Equal(ScenarioCatalogErrorCode.RoomAlreadyPinned, replacePinAttempt.Error!.Code);

        Assert.True(store.TryGetPinnedForRoom(host.RoomId, out var pinnedPackage));
        Assert.Equal(v1Ref, pinnedPackage!.Ref);
    }

    [Fact]
    public void CatalogStore_EnforcesCapacityBounds()
    {
        var store = new InMemoryScenarioCatalogStore(
            maxDistinctScenarios: 1,
            maxVersionsPerScenario: 2,
            maxTotalPackages: 2,
            maxPinnedRooms: 1);
        var host = ScenarioCallerContext.ForHost(Guid.NewGuid(), Guid.NewGuid());
        var service = new ScenarioManagementService(store);

        Assert.True(service.Import(host, Encoding.UTF8.GetBytes(BuildSampleJson("case-a", version: 1))).IsSuccess);
        Assert.True(service.Import(host, Encoding.UTF8.GetBytes(BuildSampleJson("case-a", version: 2))).IsSuccess);

        var thirdVersion = service.Import(host, Encoding.UTF8.GetBytes(BuildSampleJson("case-a", version: 3)));
        Assert.False(thirdVersion.IsSuccess);
        Assert.Equal(ScenarioCatalogErrorCode.CatalogCapacityReached, thirdVersion.Error!.Code);

        var secondScenario = service.Import(host, Encoding.UTF8.GetBytes(BuildSampleJson("case-b", version: 1)));
        Assert.False(secondScenario.IsSuccess);
        Assert.Equal(ScenarioCatalogErrorCode.CatalogCapacityReached, secondScenario.Error!.Code);
    }

    [Fact]
    public async Task CatalogStore_IsThreadSafeUnderConcurrentIdenticalAndConflictingImports()
    {
        var store = new InMemoryScenarioCatalogStore();
        var roomId = Guid.NewGuid();
        var host = ScenarioCallerContext.ForHost(roomId, Guid.NewGuid());
        var service = new ScenarioManagementService(store);

        var payloadA = Encoding.UTF8.GetBytes(BuildSampleJson("concurrent-case", version: 1, keeperNotes: "版本A"));
        var payloadB = Encoding.UTF8.GetBytes(BuildSampleJson("concurrent-case", version: 1, keeperNotes: "版本B"));

        var tasks = Enumerable.Range(0, 16)
            .Select(index => Task.Run(() => service.Import(host, index % 2 == 0 ? payloadA : payloadB)))
            .ToArray();
        var results = await Task.WhenAll(tasks);

        var successes = results.Where(r => r.IsSuccess).ToArray();
        var conflicts = results.Where(r => !r.IsSuccess && r.Error!.Code == ScenarioCatalogErrorCode.VersionConflict).ToArray();

        Assert.Equal(8, successes.Length);
        Assert.Equal(8, conflicts.Length);
        Assert.Single(successes.Select(r => r.Value!.Ref.ContentSha256).Distinct(StringComparer.Ordinal));
        Assert.Equal(1, successes.Count(r => !r.WasAlreadyPresent));
    }

    [Fact]
    public void ManagementService_EnforcesTrustedCallerContextAndNeverExposesHiddenText()
    {
        var store = new InMemoryScenarioCatalogStore();
        var service = new ScenarioManagementService(store);
        var roomId = Guid.NewGuid();
        var host = ScenarioCallerContext.ForHost(roomId, Guid.NewGuid());
        var member = ScenarioCallerContext.ForMember(roomId, Guid.NewGuid());
        var unauthenticated = ScenarioCallerContext.Unauthenticated(roomId, Guid.NewGuid());

        var payload = BuiltInExampleScenario.GetUtf8Bytes();

        Assert.Equal(ScenarioCatalogErrorCode.Unauthorized, service.PreviewImport(unauthenticated, payload).Error!.Code);
        Assert.Equal(ScenarioCatalogErrorCode.Unauthorized, service.Import(unauthenticated, payload).Error!.Code);
        Assert.Equal(ScenarioCatalogErrorCode.Unauthorized, service.ListCatalog(unauthenticated).Error!.Code);

        Assert.Equal(ScenarioCatalogErrorCode.HostRequired, service.PreviewImport(member, payload).Error!.Code);
        Assert.Equal(ScenarioCatalogErrorCode.HostRequired, service.Import(member, payload).Error!.Code);

        var preview = service.PreviewImport(host, payload);
        Assert.True(preview.IsSuccess);
        Assert.True(preview.Value!.HasKeeperGuide);
        Assert.True(preview.Value.PrivateClueCount > 0);
        // Preview must not mutate catalog.
        Assert.Empty(store.ListAll());

        var imported = service.Import(host, payload);
        Assert.True(imported.IsSuccess);
        Assert.Equal(ScenarioCatalogErrorCode.HostRequired, service.PinToRoom(member, imported.Value!.Ref).Error!.Code);

        Assert.True(service.PinToRoom(host, imported.Value.Ref).IsSuccess);
        var memberCatalog = service.ListCatalog(member);
        Assert.True(memberCatalog.IsSuccess);
        Assert.Single(memberCatalog.Value!);

        var unescapedJsonOptions = new JsonSerializerOptions
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };
        var serializedPreview = JsonSerializer.Serialize(imported.Value, unescapedJsonOptions);
        var serializedSummary = JsonSerializer.Serialize(memberCatalog.Value, unescapedJsonOptions);

        // Sanity check that Chinese text is serialized unescaped before negative secret assertions.
        Assert.Contains("静默钟楼的第七声", serializedPreview, StringComparison.Ordinal);
        Assert.Contains("静默钟楼的第七声", serializedSummary, StringComparison.Ordinal);

        // Verify hidden server-only secrets NEVER appear in author preview or public summary DTOs.
        Assert.DoesNotContain("【仅服务端秘密】", serializedPreview, StringComparison.Ordinal);
        Assert.DoesNotContain("【仅服务端秘密】", serializedSummary, StringComparison.Ordinal);
        Assert.DoesNotContain("镇流共振器", serializedPreview, StringComparison.Ordinal);
        Assert.DoesNotContain("镇流共振器", serializedSummary, StringComparison.Ordinal);
        Assert.DoesNotContain("螺旋细纹", serializedPreview, StringComparison.Ordinal);
        Assert.DoesNotContain("螺旋细纹", serializedSummary, StringComparison.Ordinal);
    }
}
