using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Trpg.Multiplayer.Api.Ai.Proposals;
using Trpg.Multiplayer.Api.Rooms;

namespace Trpg.Multiplayer.Api.Ai.Gateway;

/// <summary>
/// Deterministic in-memory AI completion gateway injected ONLY into a disposable
/// isolated server copy outside the repository during Phase 5C fixture browser acceptance.
/// Makes zero outbound HTTP/DNS/socket calls and writes only sanitized boolean/count audit records.
/// </summary>
internal sealed class Phase5CDeterministicFixtureGateway : IAiCompletionGateway
{
    private const string FailUnavailableMarker = "[FIXTURE_FAIL_UNAVAILABLE]";
    private const string FailRejectedMarker = "[FIXTURE_FAIL_REJECTED]";
    private const int DefaultDelayMs = 1200;

    private static readonly Regex ActorAliasPattern = new("^Investigator [1-9][0-9]*$", RegexOptions.CultureInvariant);
    private static readonly object AuditLock = new();

    private static readonly HashSet<string> ForbiddenPropertyNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "keeperGuide",
        "keeperNotes",
        "discoveredClues",
        "privateClueReward",
        "privateClues",
        "currentHp",
        "maxHp",
        "health",
        "checkValues",
        "recoveryProof",
        "playerSessionToken",
        "apiKey"
    };

    private static readonly string[] ForbiddenContentMarkers =
    [
        "【仅服务端秘密】",
        "异质陨铁",
        "镇流共振器",
        "林澄撕去三日前",
        "clue-torn-log",
        "clue-lin-fear",
        "clue-cipher-strip",
        "clue-copper-coil",
        "撕裂的值班日志压痕",
        "林澄隐瞒的夜班目击",
        "PRIVATE_BG_",
        "档案员沈砚",
        "记者苏禾",
        "技师陆衡"
    ];

    private int _callCounter;

    public async Task<AiCompletionResult> CompleteAsync(
        RoomAiConfiguration configuration,
        string credential,
        AiCompletionRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(request);

        var callIndex = Interlocked.Increment(ref _callCounter);
        var delayMs = ResolveDelayMs();

        var systemMessage = request.Messages.FirstOrDefault(m => m.Role == AiCompletionMessageRole.System)?.Content;
        var userMessage = request.Messages.FirstOrDefault(m => m.Role == AiCompletionMessageRole.User)?.Content;
        var systemAndUserOnly = request.Messages.Count == 2
            && request.Messages[0].Role == AiCompletionMessageRole.System
            && request.Messages[1].Role == AiCompletionMessageRole.User;

        if (string.IsNullOrWhiteSpace(userMessage))
        {
            WriteSanitizedAudit(new
            {
                callIndex,
                outcome = "failed_invalid_input",
                hasSystemMessage = !string.IsNullOrWhiteSpace(systemMessage),
                hasUserMessage = false,
                systemAndUserOnly
            });
            return AiCompletionResult.Failed(AiCompletionFailureCodes.InvalidInput, latencyMs: 5);
        }

        string? requestId = null;
        long baseRevision = 0;
        var hasPublicScenario = false;
        string? publicScenarioId = null;
        var hasScenarioBriefing = false;
        var triggeredPublicEventCount = 0;
        var hasPublicScene = false;
        string? publicSceneId = null;
        string? publicSceneTitle = null;
        var recentNarrativeCount = 0;
        var recentNarrativeSequences = new List<long>();
        var declarationCount = 0;
        var allActorAliasesOnly = true;
        var triggerUnavailable = false;
        var triggerRejected = false;
        var hasForbiddenProperty = false;

        try
        {
            using var doc = JsonDocument.Parse(userMessage);
            var root = doc.RootElement;
            hasForbiddenProperty = ContainsForbiddenPropertyName(root);

            if (root.TryGetProperty(AiNarrativeProposalProtocol.RequestIdField, out var reqIdProp)
                && reqIdProp.ValueKind == JsonValueKind.String)
            {
                requestId = reqIdProp.GetString();
            }

            if (root.TryGetProperty(AiNarrativeProposalProtocol.BaseRevisionField, out var revProp)
                && revProp.ValueKind == JsonValueKind.Number
                && revProp.TryGetInt64(out var parsedRev))
            {
                baseRevision = parsedRev;
            }

            if (root.TryGetProperty("publicScenario", out var scenarioProp)
                && scenarioProp.ValueKind == JsonValueKind.Object)
            {
                hasPublicScenario = true;
                if (scenarioProp.TryGetProperty("scenarioId", out var sidProp) && sidProp.ValueKind == JsonValueKind.String)
                {
                    publicScenarioId = sidProp.GetString();
                }

                hasScenarioBriefing = scenarioProp.TryGetProperty("briefing", out var briefingProp)
                    && briefingProp.ValueKind == JsonValueKind.Object;

                if (scenarioProp.TryGetProperty("triggeredPublicEvents", out var evProp)
                    && evProp.ValueKind == JsonValueKind.Array)
                {
                    triggeredPublicEventCount = evProp.GetArrayLength();
                }
            }

            if (root.TryGetProperty("publicScene", out var sceneProp)
                && sceneProp.ValueKind == JsonValueKind.Object)
            {
                hasPublicScene = true;
                if (sceneProp.TryGetProperty("sceneId", out var sceneIdProp) && sceneIdProp.ValueKind == JsonValueKind.String)
                {
                    publicSceneId = sceneIdProp.GetString();
                }

                if (sceneProp.TryGetProperty("title", out var titleProp) && titleProp.ValueKind == JsonValueKind.String)
                {
                    publicSceneTitle = titleProp.GetString();
                }
            }

            if (root.TryGetProperty("recentPublicNarrative", out var historyProp)
                && historyProp.ValueKind == JsonValueKind.Array)
            {
                recentNarrativeCount = historyProp.GetArrayLength();
                foreach (var entry in historyProp.EnumerateArray())
                {
                    if (entry.ValueKind == JsonValueKind.Object
                        && entry.TryGetProperty("sequence", out var seqProp)
                        && seqProp.ValueKind == JsonValueKind.Number
                        && seqProp.TryGetInt64(out var seq))
                    {
                        recentNarrativeSequences.Add(seq);
                    }
                }
            }

            if (root.TryGetProperty("publicDeclarations", out var declsProp)
                && declsProp.ValueKind == JsonValueKind.Array)
            {
                declarationCount = declsProp.GetArrayLength();
                foreach (var decl in declsProp.EnumerateArray())
                {
                    if (decl.ValueKind != JsonValueKind.Object)
                    {
                        allActorAliasesOnly = false;
                        continue;
                    }

                    var actor = decl.TryGetProperty("actor", out var actorProp) && actorProp.ValueKind == JsonValueKind.String
                        ? actorProp.GetString() ?? string.Empty
                        : string.Empty;
                    if (!ActorAliasPattern.IsMatch(actor))
                    {
                        allActorAliasesOnly = false;
                    }

                    var text = decl.TryGetProperty("text", out var textProp) && textProp.ValueKind == JsonValueKind.String
                        ? textProp.GetString() ?? string.Empty
                        : string.Empty;
                    if (text.Contains(FailUnavailableMarker, StringComparison.Ordinal))
                    {
                        triggerUnavailable = true;
                    }

                    if (text.Contains(FailRejectedMarker, StringComparison.Ordinal))
                    {
                        triggerRejected = true;
                    }
                }
            }
            else
            {
                allActorAliasesOnly = false;
            }
        }
        catch (JsonException)
        {
            WriteSanitizedAudit(new
            {
                callIndex,
                outcome = "failed_malformed_context",
                hasSystemMessage = !string.IsNullOrWhiteSpace(systemMessage),
                hasUserMessage = true,
                systemAndUserOnly
            });
            return AiCompletionResult.Failed(AiCompletionFailureCodes.InvalidInput, latencyMs: 5);
        }

        var credentialEchoFree = string.IsNullOrEmpty(credential)
            || (!userMessage.Contains(credential, StringComparison.OrdinalIgnoreCase)
                && (systemMessage is null || !systemMessage.Contains(credential, StringComparison.OrdinalIgnoreCase)));

        var hasForbiddenText = ForbiddenContentMarkers.Any(marker =>
            userMessage.Contains(marker, StringComparison.Ordinal));
        var forbiddenPrivateMarkerFree = !hasForbiddenProperty && !hasForbiddenText;

        var outcome = triggerUnavailable
            ? "failed_unavailable"
            : triggerRejected
                ? "failed_rejected"
                : "succeeded";

        var effectiveDelay = triggerUnavailable || triggerRejected
            ? Math.Min(delayMs, 250)
            : delayMs;

        if (effectiveDelay > 0)
        {
            await Task.Delay(effectiveDelay, cancellationToken);
        }

        WriteSanitizedAudit(new
        {
            callIndex,
            outcome,
            hasSystemMessage = !string.IsNullOrWhiteSpace(systemMessage),
            hasUserMessage = true,
            systemAndUserOnly,
            hasRequestId = !string.IsNullOrWhiteSpace(requestId),
            baseRevision,
            hasPublicScenario,
            publicScenarioId,
            hasScenarioBriefing,
            triggeredPublicEventCount,
            hasPublicScene,
            publicSceneId,
            recentNarrativeCount,
            recentNarrativeSequences,
            declarationCount,
            allActorAliasesOnly,
            credentialEchoFree,
            forbiddenPrivateMarkerFree
        });

        if (triggerUnavailable)
        {
            return AiCompletionResult.Failed(AiCompletionFailureCodes.ProviderHttpError, latencyMs: effectiveDelay);
        }

        if (triggerRejected)
        {
            // Intentionally violate AiNarrativeProposalValidator so real server rejection (502 narrative_rejected) is verified.
            return AiCompletionResult.Succeeded("{\"unexpectedField\":true}", latencyMs: effectiveDelay);
        }

        if (string.IsNullOrWhiteSpace(requestId) || baseRevision <= 0)
        {
            return AiCompletionResult.Failed(AiCompletionFailureCodes.InvalidInput, latencyMs: effectiveDelay);
        }

        var sceneDisplay = !string.IsNullOrWhiteSpace(publicSceneTitle)
            ? publicSceneTitle
            : (!string.IsNullOrWhiteSpace(publicSceneId) ? publicSceneId : "未知场景");
        var narrativeText =
            $"【合成守秘人第 {callIndex} 轮 · {sceneDisplay}】寒风掠过旧建筑的石阶与木窗，共收到 {declarationCount} 名调查员的公开行动（历史衔接 {recentNarrativeCount} 条）。" +
            $"昏黄灯光在墙面摇曳，周围的公共景象随众人的举动出现细微回响，但并未改变任何规则判定或私密信息。";

        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString(AiNarrativeProposalProtocol.RequestIdField, requestId);
            writer.WriteNumber(AiNarrativeProposalProtocol.BaseRevisionField, baseRevision);
            writer.WriteString(AiNarrativeProposalProtocol.NarrativeField, narrativeText);
            writer.WriteEndObject();
        }

        var payload = Encoding.UTF8.GetString(buffer.ToArray());
        return AiCompletionResult.Succeeded(payload, latencyMs: effectiveDelay);
    }

    private static int ResolveDelayMs()
    {
        var raw = Environment.GetEnvironmentVariable("PHASE5C_FIXTURE_DELAY_MS");
        return int.TryParse(raw, out var parsed) && parsed is >= 0 and <= 10_000
            ? parsed
            : DefaultDelayMs;
    }

    private static bool ContainsForbiddenPropertyName(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var prop in element.EnumerateObject())
                {
                    if (ForbiddenPropertyNames.Contains(prop.Name) || ContainsForbiddenPropertyName(prop.Value))
                    {
                        return true;
                    }
                }
                return false;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    if (ContainsForbiddenPropertyName(item))
                    {
                        return true;
                    }
                }
                return false;
            default:
                return false;
        }
    }

    private static void WriteSanitizedAudit(object record)
    {
        var path = Environment.GetEnvironmentVariable("PHASE5C_FIXTURE_AUDIT_LOG");
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        var line = JsonSerializer.Serialize(record) + Environment.NewLine;
        lock (AuditLock)
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }
            File.AppendAllText(path, line, Encoding.UTF8);
        }
    }
}
