using System.Text;
using Trpg.Multiplayer.Api.Scenario;
using Xunit;

namespace Trpg.Multiplayer.Api.Tests.Scenario;

public sealed class ScenarioImportValidationTests
{
    private const string MinimalValidJson = """
{
  "schemaVersion": 1,
  "scenarioId": "sample-case",
  "version": 1,
  "title": "雾夜驿站",
  "system": "coc7",
  "metadata": {
    "era": "1920s",
    "difficulty": "入门",
    "themes": ["调查", "孤立地点"],
    "estimatedMinutes": 45,
    "recommendedSkills": ["spot_hidden", "library_use"]
  },
  "briefing": {
    "subtitle": "停驶的马车与失踪的信使",
    "era": "1926 年秋",
    "playerRole": "受托寻找失踪信使的调查员。",
    "premise": "信使在暴风雨夜进入荒野驿站后失去联系。",
    "knownFacts": ["驿站只有一名守夜人。", "木桥在半夜被洪水冲断。"],
    "objectives": ["查明信使去向。", "安全撤离或带回信件。"],
    "opening": "雨点砸在木门上，油灯在窗后晃动。",
    "contentNote": "无剧透提要。"
  },
  "keeperGuide": "仅服务端可见的主持总览秘密。",
  "initialSceneId": "scene-entry",
  "publicEvents": [
    {
      "eventId": "ev-cellar-open",
      "label": "地窖铁锁打开",
      "publicSummary": "通往地窖的活板门已经开启。"
    }
  ],
  "scenes": [
    {
      "sceneId": "scene-entry",
      "title": "驿站大堂",
      "publicDescription": "潮湿的大堂里摆着几张旧木桌。",
      "isEnding": false,
      "keeperNotes": "仅服务端可见的场景秘密。",
      "npcs": [
        {
          "npcId": "npc-keeper",
          "name": "守夜人老陈",
          "publicDescriptor": "提着煤油灯的沉默老人。",
          "attitude": "戒备",
          "keeperNotes": "仅服务端可见的 NPC 秘密。"
        }
      ],
      "actions": [
        {
          "actionId": "act-search-desk",
          "label": "检查柜台抽屉",
          "skillId": "spot_hidden",
          "difficulty": "regular",
          "privateClueReward": {
            "clueId": "clue-wax-seal",
            "title": "封蜡碎片",
            "text": "私密线索内容：封蜡印章属于邮务总署。"
          },
          "grantsPublicEventId": "ev-cellar-open"
        }
      ],
      "exits": [
        {
          "exitId": "exit-to-cellar",
          "label": "进入地窖",
          "targetSceneId": "scene-cellar",
          "requiredPublicEventIds": ["ev-cellar-open"]
        },
        {
          "exitId": "exit-retreat",
          "label": "放弃搜索撤离",
          "targetSceneId": "ending-fail",
          "requiredPublicEventIds": []
        }
      ]
    },
    {
      "sceneId": "scene-cellar",
      "title": "驿站地窖",
      "publicDescription": "地窖角落里藏着一只防水邮包。",
      "isEnding": false,
      "npcs": [],
      "actions": [],
      "exits": [
        {
          "exitId": "exit-back-entry",
          "label": "返回大堂",
          "targetSceneId": "scene-entry",
          "requiredPublicEventIds": []
        },
        {
          "exitId": "exit-resolve",
          "label": "带着邮包离开",
          "targetSceneId": "ending-ok",
          "requiredPublicEventIds": []
        }
      ]
    },
    {
      "sceneId": "ending-ok",
      "title": "结局：雨过天晴",
      "publicDescription": "你保住了邮包并查明真相。",
      "isEnding": true,
      "endingOutcome": "resolved",
      "endingSummary": "信使邮包被安全带回。",
      "npcs": [],
      "actions": [],
      "exits": []
    },
    {
      "sceneId": "ending-fail",
      "title": "结局：无功而返",
      "publicDescription": "你在暴雨升级前平安撤出驿站。",
      "isEnding": true,
      "endingOutcome": "failure",
      "endingSummary": "未能找到邮包，但调查员平安脱险。",
      "npcs": [],
      "actions": [],
      "exits": []
    }
  ]
}
""";

    [Fact]
    public void BuiltInExampleScenario_ParsesAndValidatesSuccessfully()
    {
        var result = ScenarioJsonImporter.ParseAndValidate(BuiltInExampleScenario.GetUtf8Bytes());

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Ref);
        Assert.NotNull(result.Definition);
        Assert.Equal(BuiltInExampleScenario.ScenarioId, result.Ref!.ScenarioId);
        Assert.Equal(BuiltInExampleScenario.Version, result.Ref.Version);
        Assert.True(ScenarioIdentifiers.IsValidLowerHexSha256(result.Ref.ContentSha256));
        Assert.Equal(7, result.Definition!.Scenes.Count);
        Assert.Equal(3, result.Definition.Scenes.Count(scene => scene.IsEnding));
        Assert.Contains(result.Definition.Scenes, scene => scene.IsEnding && scene.EndingOutcome == ScenarioEndingOutcomes.Failure);
        Assert.False(string.IsNullOrWhiteSpace(result.Definition.KeeperGuide));
    }

    [Fact]
    public void RejectsEmptyAndOversizedPayloads()
    {
        var empty = ScenarioJsonImporter.ParseAndValidate(ReadOnlySpan<byte>.Empty);
        Assert.False(empty.IsSuccess);
        Assert.Equal(ScenarioValidationErrorCode.EmptyPayload, empty.Error!.Code);

        var oversized = new byte[ScenarioLimits.MaxImportBytes + 1];
        Array.Fill(oversized, (byte)' ');
        oversized[0] = (byte)'{';
        oversized[^1] = (byte)'}';
        var tooLarge = ScenarioJsonImporter.ParseAndValidate(oversized);
        Assert.False(tooLarge.IsSuccess);
        Assert.Equal(ScenarioValidationErrorCode.PayloadTooLarge, tooLarge.Error!.Code);
    }

    [Fact]
    public void RejectsInvalidUtf8AndUtf8Bom()
    {
        byte[] invalidUtf8 = [0x7B, 0xFF, 0xFE, 0x7D];
        var invalidResult = ScenarioJsonImporter.ParseAndValidate(invalidUtf8);
        Assert.False(invalidResult.IsSuccess);
        Assert.Equal(ScenarioValidationErrorCode.InvalidUtf8, invalidResult.Error!.Code);

        var body = Encoding.UTF8.GetBytes(MinimalValidJson);
        var withBom = new byte[body.Length + 3];
        withBom[0] = 0xEF;
        withBom[1] = 0xBB;
        withBom[2] = 0xBF;
        Buffer.BlockCopy(body, 0, withBom, 3, body.Length);
        var bomResult = ScenarioJsonImporter.ParseAndValidate(withBom);
        Assert.False(bomResult.IsSuccess);
        Assert.Equal(ScenarioValidationErrorCode.MalformedJson, bomResult.Error!.Code);
    }

    [Theory]
    [InlineData("[]", ScenarioValidationErrorCode.InvalidType)]
    [InlineData("\"hello\"", ScenarioValidationErrorCode.InvalidType)]
    [InlineData("{\"schemaVersion\": 1, /* comment */ \"version\": 1}", ScenarioValidationErrorCode.MalformedJson)]
    [InlineData("{\"schemaVersion\": 1,}", ScenarioValidationErrorCode.MalformedJson)]
    [InlineData("{}{}", ScenarioValidationErrorCode.MalformedJson)]
    public void RejectsMalformedJsonAndNonObjectRoot(string payload, ScenarioValidationErrorCode expected)
    {
        var result = ScenarioJsonImporter.ParseAndValidate(payload);
        Assert.False(result.IsSuccess);
        Assert.Equal(expected, result.Error!.Code);
    }

    [Fact]
    public void RejectsJsonDepthGreaterThan24()
    {
        var builder = new StringBuilder();
        for (var i = 0; i < 25; i++)
        {
            builder.Append("{\"a\":");
        }

        builder.Append('1');
        for (var i = 0; i < 25; i++)
        {
            builder.Append('}');
        }

        var result = ScenarioJsonImporter.ParseAndValidate(builder.ToString());
        Assert.False(result.IsSuccess);
        Assert.Equal(ScenarioValidationErrorCode.MaxDepthExceeded, result.Error!.Code);
    }

    [Fact]
    public void RejectsDuplicatePropertiesAtRootAndNestedLevels()
    {
        var duplicateRoot = MinimalValidJson.Replace(
            "\"version\": 1,",
            "\"version\": 1, \"version\": 1,",
            StringComparison.Ordinal);
        var rootResult = ScenarioJsonImporter.ParseAndValidate(duplicateRoot);
        Assert.False(rootResult.IsSuccess);
        Assert.Equal(ScenarioValidationErrorCode.DuplicateProperty, rootResult.Error!.Code);

        var duplicateNested = MinimalValidJson.Replace(
            "\"difficulty\": \"regular\",",
            "\"difficulty\": \"regular\", \"difficulty\": \"hard\",",
            StringComparison.Ordinal);
        var nestedResult = ScenarioJsonImporter.ParseAndValidate(duplicateNested);
        Assert.False(nestedResult.IsSuccess);
        Assert.Equal(ScenarioValidationErrorCode.DuplicateProperty, nestedResult.Error!.Code);
    }

    [Fact]
    public void RejectsUnknownPropertiesIncludingRoleSmuggling()
    {
        var smuggledRole = MinimalValidJson.Replace(
            "\"version\": 1,",
            "\"version\": 1, \"callerRole\": \"host\",",
            StringComparison.Ordinal);
        var result = ScenarioJsonImporter.ParseAndValidate(smuggledRole);
        Assert.False(result.IsSuccess);
        Assert.Equal(ScenarioValidationErrorCode.UnknownProperty, result.Error!.Code);

        var unknownActionField = MinimalValidJson.Replace(
            "\"difficulty\": \"regular\",",
            "\"difficulty\": \"regular\", \"autoWin\": true,",
            StringComparison.Ordinal);
        var nestedResult = ScenarioJsonImporter.ParseAndValidate(unknownActionField);
        Assert.False(nestedResult.IsSuccess);
        Assert.Equal(ScenarioValidationErrorCode.UnknownProperty, nestedResult.Error!.Code);
    }

    [Fact]
    public void RejectsWrongTypesAndInvalidVersionOrSchemaVersion()
    {
        var stringVersion = MinimalValidJson.Replace("\"version\": 1,", "\"version\": \"1\",", StringComparison.Ordinal);
        Assert.Equal(ScenarioValidationErrorCode.InvalidType, ScenarioJsonImporter.ParseAndValidate(stringVersion).Error!.Code);

        var decimalVersion = MinimalValidJson.Replace("\"version\": 1,", "\"version\": 1.5,", StringComparison.Ordinal);
        Assert.Equal(ScenarioValidationErrorCode.InvalidType, ScenarioJsonImporter.ParseAndValidate(decimalVersion).Error!.Code);

        var zeroVersion = MinimalValidJson.Replace("\"version\": 1,", "\"version\": 0,", StringComparison.Ordinal);
        Assert.Equal(ScenarioValidationErrorCode.InvalidVersion, ScenarioJsonImporter.ParseAndValidate(zeroVersion).Error!.Code);

        var badSchema = MinimalValidJson.Replace("\"schemaVersion\": 1,", "\"schemaVersion\": 2,", StringComparison.Ordinal);
        Assert.Equal(ScenarioValidationErrorCode.UnsupportedSchemaVersion, ScenarioJsonImporter.ParseAndValidate(badSchema).Error!.Code);

        var stringEndingFlag = MinimalValidJson.Replace("\"isEnding\": false,", "\"isEnding\": \"false\",", StringComparison.Ordinal);
        Assert.Equal(ScenarioValidationErrorCode.InvalidType, ScenarioJsonImporter.ParseAndValidate(stringEndingFlag).Error!.Code);
    }

    [Theory]
    [InlineData("中文id")]
    [InlineData("bad id")]
    [InlineData("../escape")]
    [InlineData("__proto__")]
    public void RejectsInvalidScenarioIds(string badId)
    {
        var mutated = MinimalValidJson.Replace("\"scenarioId\": \"sample-case\"", $"\"scenarioId\": \"{badId}\"", StringComparison.Ordinal);
        var result = ScenarioJsonImporter.ParseAndValidate(mutated);
        Assert.False(result.IsSuccess);
        Assert.Equal(ScenarioValidationErrorCode.InvalidIdentifier, result.Error!.Code);
    }

    [Fact]
    public void RejectsDuplicateIdentifiersAndInvalidReferencesOrSkills()
    {
        var dupScene = MinimalValidJson.Replace("\"sceneId\": \"scene-cellar\"", "\"sceneId\": \"scene-entry\"", StringComparison.Ordinal);
        Assert.Equal(ScenarioValidationErrorCode.DuplicateIdentifier, ScenarioJsonImporter.ParseAndValidate(dupScene).Error!.Code);

        var badInitial = MinimalValidJson.Replace("\"initialSceneId\": \"scene-entry\"", "\"initialSceneId\": \"missing-scene\"", StringComparison.Ordinal);
        Assert.Equal(ScenarioValidationErrorCode.InvalidReference, ScenarioJsonImporter.ParseAndValidate(badInitial).Error!.Code);

        var endingAsInitial = MinimalValidJson.Replace("\"initialSceneId\": \"scene-entry\"", "\"initialSceneId\": \"ending-ok\"", StringComparison.Ordinal);
        Assert.Equal(ScenarioValidationErrorCode.InvalidEndingConfiguration, ScenarioJsonImporter.ParseAndValidate(endingAsInitial).Error!.Code);

        var badExitRef = MinimalValidJson.Replace("\"targetSceneId\": \"scene-cellar\"", "\"targetSceneId\": \"unknown-room\"", StringComparison.Ordinal);
        Assert.Equal(ScenarioValidationErrorCode.InvalidReference, ScenarioJsonImporter.ParseAndValidate(badExitRef).Error!.Code);

        var selfLoop = MinimalValidJson.Replace("\"targetSceneId\": \"scene-cellar\"", "\"targetSceneId\": \"scene-entry\"", StringComparison.Ordinal);
        Assert.Equal(ScenarioValidationErrorCode.InvalidReference, ScenarioJsonImporter.ParseAndValidate(selfLoop).Error!.Code);

        var privateClueAsPrerequisite = MinimalValidJson.Replace("\"requiredPublicEventIds\": [\"ev-cellar-open\"]", "\"requiredPublicEventIds\": [\"clue-wax-seal\"]", StringComparison.Ordinal);
        Assert.Equal(ScenarioValidationErrorCode.InvalidReference, ScenarioJsonImporter.ParseAndValidate(privateClueAsPrerequisite).Error!.Code);

        var camelCaseSkill = MinimalValidJson.Replace("\"skillId\": \"spot_hidden\"", "\"skillId\": \"spotHidden\"", StringComparison.Ordinal);
        Assert.Equal(ScenarioValidationErrorCode.InvalidSkillId, ScenarioJsonImporter.ParseAndValidate(camelCaseSkill).Error!.Code);

        var badDifficulty = MinimalValidJson.Replace("\"difficulty\": \"regular\"", "\"difficulty\": \"impossible\"", StringComparison.Ordinal);
        Assert.Equal(ScenarioValidationErrorCode.InvalidDifficulty, ScenarioJsonImporter.ParseAndValidate(badDifficulty).Error!.Code);
    }

    [Theory]
    [InlineData("<script>alert(1)</script>")]
    [InlineData("javascript:alert(1)")]
    [InlineData("{{7*7}}")]
    [InlineData("${process.env}")]
    [InlineData("<img src=x onerror=alert(1)>")]
    public void RejectsExecutableHtmlAndTemplateText(string unsafeText)
    {
        var mutated = MinimalValidJson.Replace("潮湿的大堂里摆着几张旧木桌。", unsafeText, StringComparison.Ordinal);
        var result = ScenarioJsonImporter.ParseAndValidate(mutated);
        Assert.False(result.IsSuccess);
        Assert.Equal(ScenarioValidationErrorCode.UnsafeTextContent, result.Error!.Code);
    }

    [Fact]
    public void RejectsOverlongTextAndMoreThan64Scenes()
    {
        var longTitle = new string('甲', ScenarioLimits.MaxTitleLength + 1);
        var overlong = MinimalValidJson.Replace("雾夜驿站", longTitle, StringComparison.Ordinal);
        Assert.Equal(ScenarioValidationErrorCode.TextLimitExceeded, ScenarioJsonImporter.ParseAndValidate(overlong).Error!.Code);

        var sb = new StringBuilder();
        sb.Append("""
{
  "schemaVersion": 1,
  "scenarioId": "too-many-scenes",
  "version": 1,
  "title": "超限场景测试",
  "system": "coc7",
  "briefing": {
    "playerRole": "调查员",
    "premise": "测试场景上限",
    "knownFacts": [],
    "objectives": ["抵达结局"],
    "opening": "开始。"
  },
  "initialSceneId": "s0",
  "scenes": [
""");
        for (var i = 0; i < 65; i++)
        {
            if (i > 0)
            {
                sb.Append(',');
            }

            if (i < 64)
            {
                sb.Append($"{{\"sceneId\":\"s{i}\",\"title\":\"场景{i}\",\"publicDescription\":\"描述\",\"isEnding\":false,\"exits\":[{{\"exitId\":\"e{i}\",\"label\":\"前进\",\"targetSceneId\":\"s{i + 1}\"}}]}}");
            }
            else
            {
                sb.Append("{\"sceneId\":\"s64\",\"title\":\"结局\",\"publicDescription\":\"结束\",\"isEnding\":true,\"endingOutcome\":\"resolved\",\"endingSummary\":\"结束。\"}");
            }
        }

        sb.Append("]}");
        var tooMany = ScenarioJsonImporter.ParseAndValidate(sb.ToString());
        Assert.False(tooMany.IsSuccess);
        Assert.Equal(ScenarioValidationErrorCode.ListLimitExceeded, tooMany.Error!.Code);
    }

    [Fact]
    public void RejectsUnreachableSceneNonTerminalDeadEndAndMissingFailForwardPath()
    {
        // 1. Unreachable orphan scene.
        var orphanJson = """
{
  "schemaVersion": 1,
  "scenarioId": "orphan-case",
  "version": 1,
  "title": "孤立场景",
  "system": "coc7",
  "briefing": { "playerRole": "角色", "premise": "前提", "knownFacts": [], "objectives": ["目标"], "opening": "开场" },
  "initialSceneId": "start",
  "scenes": [
    { "sceneId": "start", "title": "起点", "publicDescription": "起点", "isEnding": false, "exits": [{ "exitId": "e1", "label": "结束", "targetSceneId": "end" }] },
    { "sceneId": "orphan", "title": "孤岛", "publicDescription": "不可达", "isEnding": false, "exits": [{ "exitId": "e2", "label": "结束", "targetSceneId": "end" }] },
    { "sceneId": "end", "title": "结局", "publicDescription": "结局", "isEnding": true, "endingOutcome": "resolved", "endingSummary": "完成" }
  ]
}
""";
        Assert.Equal(ScenarioValidationErrorCode.UnreachableScene, ScenarioJsonImporter.ParseAndValidate(orphanJson).Error!.Code);

        // 2. Nonterminal dead-end (inescapable cycle between trap-a and trap-b).
        var trapCycleJson = """
{
  "schemaVersion": 1,
  "scenarioId": "trap-cycle-case",
  "version": 1,
  "title": "死循环陷阱",
  "system": "coc7",
  "briefing": { "playerRole": "角色", "premise": "前提", "knownFacts": [], "objectives": ["目标"], "opening": "开场" },
  "initialSceneId": "start",
  "scenes": [
    { "sceneId": "start", "title": "起点", "publicDescription": "起点", "isEnding": false, "exits": [
      { "exitId": "e1", "label": "进陷阱", "targetSceneId": "trap-a" },
      { "exitId": "e2", "label": "结束", "targetSceneId": "end" }
    ]},
    { "sceneId": "trap-a", "title": "陷阱甲", "publicDescription": "陷阱甲", "isEnding": false, "exits": [{ "exitId": "e3", "label": "去乙", "targetSceneId": "trap-b" }] },
    { "sceneId": "trap-b", "title": "陷阱乙", "publicDescription": "陷阱乙", "isEnding": false, "exits": [{ "exitId": "e4", "label": "回甲", "targetSceneId": "trap-a" }] },
    { "sceneId": "end", "title": "结局", "publicDescription": "结局", "isEnding": true, "endingOutcome": "resolved", "endingSummary": "完成" }
  ]
}
""";
        Assert.Equal(ScenarioValidationErrorCode.NonTerminalDeadEnd, ScenarioJsonImporter.ParseAndValidate(trapCycleJson).Error!.Code);

        // 3. Missing fail-forward unconditional path (only conditional exit reaches ending).
        var gatedOnlyJson = """
{
  "schemaVersion": 1,
  "scenarioId": "gated-only-case",
  "version": 1,
  "title": "仅限检定通关",
  "system": "coc7",
  "briefing": { "playerRole": "角色", "premise": "前提", "knownFacts": [], "objectives": ["目标"], "opening": "开场" },
  "initialSceneId": "start",
  "publicEvents": [{ "eventId": "ev-pass", "label": "通过检定", "publicSummary": "成功开启门锁。" }],
  "scenes": [
    { "sceneId": "start", "title": "起点", "publicDescription": "起点", "isEnding": false, "exits": [
      { "exitId": "e1", "label": "条件出口", "targetSceneId": "end", "requiredPublicEventIds": ["ev-pass"] }
    ]},
    { "sceneId": "end", "title": "结局", "publicDescription": "结局", "isEnding": true, "endingOutcome": "resolved", "endingSummary": "完成" }
  ]
}
""";
        Assert.Equal(ScenarioValidationErrorCode.FailForwardPathMissing, ScenarioJsonImporter.ParseAndValidate(gatedOnlyJson).Error!.Code);
    }

    [Fact]
    public void AcceptsValidScenarioWithCyclesAndFailForwardPath()
    {
        var result = ScenarioJsonImporter.ParseAndValidate(MinimalValidJson);
        Assert.True(result.IsSuccess);
        Assert.Equal("sample-case", result.Ref!.ScenarioId);
        Assert.Equal(1, result.Ref.Version);
        Assert.Equal(4, result.Definition!.Scenes.Count);
    }
}
