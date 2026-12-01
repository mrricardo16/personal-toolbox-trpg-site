using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Trpg.Multiplayer.Api.Ai.Proposals;
using Xunit;

namespace Trpg.Multiplayer.Api.Tests.Ai.Proposals;

public sealed class AiNarrativeProposalValidatorTests
{
    private static readonly Guid ExpectedRequestId = Guid.Parse("550e8400-e29b-41d4-a716-446655440000");
    private static readonly Guid OtherRequestId = Guid.Parse("660e8400-e29b-41d4-a716-446655440000");
    private const long ExpectedBaseRevision = 7;

    private static readonly AiNarrativeProposalExpectation ValidExpectation =
        new(ExpectedRequestId, ExpectedBaseRevision);

    private readonly AiNarrativeProposalValidator _validator = new();

    [Fact]
    public void Validate_ValidStrictThreeFieldProposal_SucceedsForSpanAndString()
    {
        var json = $$"""
            {
              "requestId": "{{ExpectedRequestId:D}}",
              "baseRevision": {{ExpectedBaseRevision}},
              "narrative": "A cold draft stirs the papers across the warehouse desk."
            }
            """;

        var stringResult = _validator.Validate(json, ValidExpectation);
        var spanResult = _validator.Validate(Encoding.UTF8.GetBytes(json), ValidExpectation);

        Assert.True(stringResult.IsSuccess);
        Assert.Null(stringResult.Failure);
        Assert.Null(stringResult.FailureCode);
        Assert.NotNull(stringResult.Proposal);
        Assert.Equal("multiplayer-narrative-proposal-v1", stringResult.Proposal!.ProtocolName);
        Assert.Equal(ExpectedRequestId, stringResult.Proposal.RequestId);
        Assert.Equal(ExpectedBaseRevision, stringResult.Proposal.BaseRevision);
        Assert.Equal("A cold draft stirs the papers across the warehouse desk.", stringResult.Proposal.Narrative);

        Assert.True(spanResult.IsSuccess);
        Assert.Equal(stringResult.Proposal, spanResult.Proposal);
    }

    [Fact]
    public void Validate_AnyFieldOrderUppercaseGuidAndMaxInt64Revision_Succeeds()
    {
        var expectation = new AiNarrativeProposalExpectation(ExpectedRequestId, long.MaxValue);
        var json =
            $"  {{\"narrative\":\"Line 1\\nLine 2\\r\\n\\t昏暗的灯火摇曳。\",\"baseRevision\":{long.MaxValue},\"requestId\":\"{ExpectedRequestId.ToString("D").ToUpperInvariant()}\"}} \r\n";

        var result = _validator.Validate(Encoding.UTF8.GetBytes(json), expectation);

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Proposal);
        Assert.Equal(ExpectedRequestId, result.Proposal!.RequestId);
        Assert.Equal(long.MaxValue, result.Proposal.BaseRevision);
        Assert.Equal("Line 1\nLine 2\r\n\t昏暗的灯火摇曳。", result.Proposal.Narrative);
    }

    [Fact]
    public void Validate_PlainTextNarrativeWithAngleBrackets_IsPreservedVerbatimWithoutHtmlMutation()
    {
        const string untrustedText = "<script>alert(1)</script> & <b>shadow</b>";
        var json =
            $"{{\"requestId\":\"{ExpectedRequestId:D}\",\"baseRevision\":{ExpectedBaseRevision},\"narrative\":\"{untrustedText}\"}}";

        var result = _validator.Validate(json, ValidExpectation);

        Assert.True(result.IsSuccess);
        Assert.Equal(untrustedText, result.Proposal!.Narrative);
        Assert.DoesNotContain(untrustedText, result.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(untrustedText, result.Proposal.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Validate_DeterministicAcrossRepeatedInvocations()
    {
        var validJson = BuildJson(ExpectedRequestId.ToString("D"), ExpectedBaseRevision.ToString(), "Rain taps against the glass.");
        var invalidJson = BuildJson(OtherRequestId.ToString("D"), ExpectedBaseRevision.ToString(), "Stale.");

        var firstValid = _validator.Validate(validJson, ValidExpectation);
        var secondValid = _validator.Validate(validJson, ValidExpectation);
        var firstInvalid = _validator.Validate(invalidJson, ValidExpectation);
        var secondInvalid = _validator.Validate(invalidJson, ValidExpectation);

        Assert.True(firstValid.IsSuccess);
        Assert.Equal(firstValid.Proposal, secondValid.Proposal);
        Assert.False(firstInvalid.IsSuccess);
        Assert.Equal(firstInvalid.Failure, secondInvalid.Failure);
        Assert.Equal(firstInvalid.FailureCode, secondInvalid.FailureCode);
    }

    [Fact]
    public void Validate_InvalidServerExpectation_FailsClosedEvenIfAiMatchesInvalidValue()
    {
        var emptyGuidJson = BuildJson(Guid.Empty.ToString("D"), "1", "Attempt empty guid.");
        var zeroRevisionJson = BuildJson(ExpectedRequestId.ToString("D"), "0", "Attempt zero revision.");
        var negativeRevisionJson = BuildJson(ExpectedRequestId.ToString("D"), "-3", "Attempt negative revision.");

        AssertFailure(
            _validator.Validate(emptyGuidJson, null!),
            AiNarrativeProposalFailureCode.InvalidExpectation,
            AiNarrativeProposalFailureCodes.InvalidExpectation);
        AssertFailure(
            _validator.Validate(emptyGuidJson, new AiNarrativeProposalExpectation(Guid.Empty, 1)),
            AiNarrativeProposalFailureCode.InvalidExpectation,
            AiNarrativeProposalFailureCodes.InvalidExpectation);
        AssertFailure(
            _validator.Validate(zeroRevisionJson, new AiNarrativeProposalExpectation(ExpectedRequestId, 0)),
            AiNarrativeProposalFailureCode.InvalidExpectation,
            AiNarrativeProposalFailureCodes.InvalidExpectation);
        AssertFailure(
            _validator.Validate(negativeRevisionJson, new AiNarrativeProposalExpectation(ExpectedRequestId, -3)),
            AiNarrativeProposalFailureCode.InvalidExpectation,
            AiNarrativeProposalFailureCodes.InvalidExpectation);
        AssertFailure(
            _validator.Validate(Encoding.UTF8.GetBytes(emptyGuidJson), new AiNarrativeProposalExpectation(Guid.Empty, 1)),
            AiNarrativeProposalFailureCode.InvalidExpectation,
            AiNarrativeProposalFailureCodes.InvalidExpectation);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("   \r\n\t  ")]
    public void Validate_EmptyOrWhitespacePayload_ReturnsEmptyPayload(string? payload)
    {
        AssertFailure(
            _validator.Validate(payload, ValidExpectation),
            AiNarrativeProposalFailureCode.EmptyPayload,
            AiNarrativeProposalFailureCodes.EmptyPayload);
    }

    [Fact]
    public void Validate_EmptySpanPayload_ReturnsEmptyPayload()
    {
        AssertFailure(
            _validator.Validate(ReadOnlySpan<byte>.Empty, ValidExpectation),
            AiNarrativeProposalFailureCode.EmptyPayload,
            AiNarrativeProposalFailureCodes.EmptyPayload);
    }

    [Fact]
    public void Validate_InvalidUtf8BytesAndUnpairedUtf16Surrogate_ReturnsInvalidUtf8()
    {
        byte[][] invalidUtf8Payloads =
        [
            [0xFF, 0xFE],
            [0xC1, 0xBB],
            [0xED, 0xA0, 0x80],
            [
                .. Encoding.UTF8.GetBytes($"{{\"requestId\":\"{ExpectedRequestId:D}\",\"baseRevision\":{ExpectedBaseRevision},\"narrative\":\""),
                0xE2,
                0x82,
                .. Encoding.UTF8.GetBytes("\"}")
            ]
        ];

        foreach (var payload in invalidUtf8Payloads)
        {
            AssertFailure(
                _validator.Validate(payload, ValidExpectation),
                AiNarrativeProposalFailureCode.InvalidUtf8,
                AiNarrativeProposalFailureCodes.InvalidUtf8);
        }

        var unpairedSurrogate =
            $"{{\"requestId\":\"{ExpectedRequestId:D}\",\"baseRevision\":{ExpectedBaseRevision},\"narrative\":\"\uD800\"}}";
        AssertFailure(
            _validator.Validate(unpairedSurrogate, ValidExpectation),
            AiNarrativeProposalFailureCode.InvalidUtf8,
            AiNarrativeProposalFailureCodes.InvalidUtf8);
    }

    [Theory]
    [InlineData("```json\n{\"requestId\":\"550e8400-e29b-41d4-a716-446655440000\",\"baseRevision\":7,\"narrative\":\"ok\"}\n```")]
    [InlineData("```\n{\"requestId\":\"550e8400-e29b-41d4-a716-446655440000\",\"baseRevision\":7,\"narrative\":\"ok\"}\n```")]
    [InlineData("Here is the JSON: {\"requestId\":\"550e8400-e29b-41d4-a716-446655440000\",\"baseRevision\":7,\"narrative\":\"ok\"}")]
    [InlineData("\uFEFF{\"requestId\":\"550e8400-e29b-41d4-a716-446655440000\",\"baseRevision\":7,\"narrative\":\"ok\"}")]
    [InlineData("{\"requestId\":\"550e8400-e29b-41d4-a716-446655440000\",\"baseRevision\":7,\"narrative\":\"ok\",}")]
    [InlineData("/* comment */ {\"requestId\":\"550e8400-e29b-41d4-a716-446655440000\",\"baseRevision\":7,\"narrative\":\"ok\"}")]
    [InlineData("{'requestId':'550e8400-e29b-41d4-a716-446655440000','baseRevision':7,'narrative':'ok'}")]
    [InlineData("{requestId:\"550e8400-e29b-41d4-a716-446655440000\",baseRevision:7,narrative:\"ok\"}")]
    [InlineData("{\"requestId\":\"550e8400-e29b-41d4-a716-446655440000\",\"baseRevision\":7,\"narrative\":\"truncated")]
    [InlineData("{\"requestId\":\"550e8400-e29b-41d4-a716-446655440000\",\"baseRevision\":7,\"narrative\":\"\\uD800\"}")]
    public void Validate_MalformedJsonMarkdownFencesCommentsBomAndUnpairedEscape_RejectedWithoutRepair(string payload)
    {
        AssertFailure(
            _validator.Validate(payload, ValidExpectation),
            AiNarrativeProposalFailureCode.MalformedJson,
            AiNarrativeProposalFailureCodes.MalformedJson);
    }

    [Fact]
    public void Validate_Utf8BomPrefixBytes_RejectedWithoutStripping()
    {
        var validBytes = Encoding.UTF8.GetBytes(BuildJson(ExpectedRequestId.ToString("D"), ExpectedBaseRevision.ToString(), "ok"));
        byte[] withBom = [0xEF, 0xBB, 0xBF, .. validBytes];

        AssertFailure(
            _validator.Validate(withBom, ValidExpectation),
            AiNarrativeProposalFailureCode.MalformedJson,
            AiNarrativeProposalFailureCodes.MalformedJson);
    }

    [Theory]
    [InlineData("{\"requestId\":\"550e8400-e29b-41d4-a716-446655440000\",\"baseRevision\":7,\"narrative\":\"ok\"} trailing")]
    [InlineData("{\"requestId\":\"550e8400-e29b-41d4-a716-446655440000\",\"baseRevision\":7,\"narrative\":\"ok\"}{\"extra\":1}")]
    [InlineData("{\"requestId\":\"550e8400-e29b-41d4-a716-446655440000\",\"baseRevision\":7,\"narrative\":\"ok\"} 123")]
    [InlineData("{\"requestId\":\"550e8400-e29b-41d4-a716-446655440000\",\"baseRevision\":7,\"narrative\":\"ok\"} null")]
    [InlineData("{\"requestId\":\"550e8400-e29b-41d4-a716-446655440000\",\"baseRevision\":7,\"narrative\":\"ok\"} // comment")]
    [InlineData("{\"requestId\":\"550e8400-e29b-41d4-a716-446655440000\",\"baseRevision\":7,\"narrative\":\"ok\"} /* comment */")]
    [InlineData("{\"requestId\":\"550e8400-e29b-41d4-a716-446655440000\",\"baseRevision\":7,\"narrative\":\"ok\"}}")]
    [InlineData("{\"requestId\":\"550e8400-e29b-41d4-a716-446655440000\",\"baseRevision\":7,\"narrative\":\"ok\"},")]
    public void Validate_TrailingGarbage_ReturnsTrailingData(string payload)
    {
        AssertFailure(
            _validator.Validate(payload, ValidExpectation),
            AiNarrativeProposalFailureCode.TrailingData,
            AiNarrativeProposalFailureCodes.TrailingData);
    }

    [Fact]
    public void Validate_TrailingNullByte_ReturnsTrailingData()
    {
        var validBytes = Encoding.UTF8.GetBytes(BuildJson(ExpectedRequestId.ToString("D"), ExpectedBaseRevision.ToString(), "ok"));
        byte[] withTrailingNull = [.. validBytes, 0x00];

        AssertFailure(
            _validator.Validate(withTrailingNull, ValidExpectation),
            AiNarrativeProposalFailureCode.TrailingData,
            AiNarrativeProposalFailureCodes.TrailingData);
    }

    [Fact]
    public void Validate_ExcessiveNesting_ReturnsExcessiveNesting()
    {
        var deepArrays = new string('[', AiNarrativeProposalProtocol.MaxJsonDepth + 1)
            + "1"
            + new string(']', AiNarrativeProposalProtocol.MaxJsonDepth + 1);
        var veryDeepArrays = new string('[', 200) + new string(']', 200);
        var deepObjects = new StringBuilder();
        for (var i = 0; i <= AiNarrativeProposalProtocol.MaxJsonDepth; i++)
        {
            deepObjects.Append("{\"a\":");
        }

        deepObjects.Append('1');
        deepObjects.Append('}', AiNarrativeProposalProtocol.MaxJsonDepth + 1);

        var deepNestedField =
            $"{{\"requestId\":\"{ExpectedRequestId:D}\",\"baseRevision\":{ExpectedBaseRevision},\"narrative\":{deepArrays}}}";

        AssertFailure(
            _validator.Validate(deepArrays, ValidExpectation),
            AiNarrativeProposalFailureCode.ExcessiveNesting,
            AiNarrativeProposalFailureCodes.ExcessiveNesting);
        AssertFailure(
            _validator.Validate(veryDeepArrays, ValidExpectation),
            AiNarrativeProposalFailureCode.ExcessiveNesting,
            AiNarrativeProposalFailureCodes.ExcessiveNesting);
        AssertFailure(
            _validator.Validate(deepObjects.ToString(), ValidExpectation),
            AiNarrativeProposalFailureCode.ExcessiveNesting,
            AiNarrativeProposalFailureCodes.ExcessiveNesting);
        AssertFailure(
            _validator.Validate(deepNestedField, ValidExpectation),
            AiNarrativeProposalFailureCode.ExcessiveNesting,
            AiNarrativeProposalFailureCodes.ExcessiveNesting);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("[{\"requestId\":\"550e8400-e29b-41d4-a716-446655440000\",\"baseRevision\":7,\"narrative\":\"ok\"}]")]
    [InlineData("\"{\\\"requestId\\\":\\\"550e8400-e29b-41d4-a716-446655440000\\\",\\\"baseRevision\\\":7,\\\"narrative\\\":\\\"ok\\\"}\"")]
    [InlineData("123")]
    [InlineData("true")]
    [InlineData("false")]
    [InlineData("null")]
    public void Validate_NonObjectRoot_ReturnsInvalidRootType(string payload)
    {
        AssertFailure(
            _validator.Validate(payload, ValidExpectation),
            AiNarrativeProposalFailureCode.InvalidRootType,
            AiNarrativeProposalFailureCodes.InvalidRootType);
    }

    [Theory]
    [InlineData("stateChanges", "[{\"operation\":\"adjustHp\",\"amount\":-3}]")]
    [InlineData("operations", "[{\"type\":\"damage\"}]")]
    [InlineData("privateMessages", "[{\"playerId\":\"550e8400-e29b-41d4-a716-446655440000\",\"text\":\"secret\"}]")]
    [InlineData("toolCalls", "[{\"name\":\"rollDice\"}]")]
    [InlineData("dice", "{\"roll\":1}")]
    [InlineData("HP", "5")]
    [InlineData("hp", "5")]
    [InlineData("clues", "[\"shipping-note\"]")]
    [InlineData("playerId", "\"550e8400-e29b-41d4-a716-446655440000\"")]
    [InlineData("protocolVersion", "\"1.3\"")]
    [InlineData("roomId", "\"550e8400-e29b-41d4-a716-446655440000\"")]
    [InlineData("decision", "\"no_check\"")]
    [InlineData("check", "null")]
    [InlineData("san", "-2")]
    [InlineData("combat", "{}")]
    public void Validate_UnknownOrForbiddenField_ReturnsUnknownField(string fieldName, string rawValue)
    {
        var json =
            $"{{\"requestId\":\"{ExpectedRequestId:D}\",\"baseRevision\":{ExpectedBaseRevision},\"narrative\":\"ok\",\"{fieldName}\":{rawValue}}}";

        AssertFailure(
            _validator.Validate(json, ValidExpectation),
            AiNarrativeProposalFailureCode.UnknownField,
            AiNarrativeProposalFailureCodes.UnknownField);
    }

    [Theory]
    [InlineData("{\"RequestId\":\"550e8400-e29b-41d4-a716-446655440000\",\"baseRevision\":7,\"narrative\":\"ok\"}")]
    [InlineData("{\"requestId\":\"550e8400-e29b-41d4-a716-446655440000\",\"BaseRevision\":7,\"narrative\":\"ok\"}")]
    [InlineData("{\"requestId\":\"550e8400-e29b-41d4-a716-446655440000\",\"baseRevision\":7,\"Narrative\":\"ok\"}")]
    public void Validate_WrongCasedRequiredField_ReturnsUnknownField(string payload)
    {
        AssertFailure(
            _validator.Validate(payload, ValidExpectation),
            AiNarrativeProposalFailureCode.UnknownField,
            AiNarrativeProposalFailureCodes.UnknownField);
    }

    [Theory]
    [InlineData("{\"requestId\":\"550e8400-e29b-41d4-a716-446655440000\",\"requestId\":\"550e8400-e29b-41d4-a716-446655440000\",\"baseRevision\":7,\"narrative\":\"ok\"}")]
    [InlineData("{\"requestId\":\"550e8400-e29b-41d4-a716-446655440000\",\"RequestId\":\"550e8400-e29b-41d4-a716-446655440000\",\"baseRevision\":7,\"narrative\":\"ok\"}")]
    [InlineData("{\"RequestId\":\"550e8400-e29b-41d4-a716-446655440000\",\"requestId\":\"550e8400-e29b-41d4-a716-446655440000\",\"baseRevision\":7,\"narrative\":\"ok\"}")]
    [InlineData("{\"requestId\":\"550e8400-e29b-41d4-a716-446655440000\",\"\\u0072equestId\":\"550e8400-e29b-41d4-a716-446655440000\",\"baseRevision\":7,\"narrative\":\"ok\"}")]
    [InlineData("{\"requestId\":\"550e8400-e29b-41d4-a716-446655440000\",\"baseRevision\":7,\"baseRevision\":7,\"narrative\":\"ok\"}")]
    [InlineData("{\"requestId\":\"550e8400-e29b-41d4-a716-446655440000\",\"baseRevision\":7,\"BaseRevision\":7,\"narrative\":\"ok\"}")]
    [InlineData("{\"requestId\":\"550e8400-e29b-41d4-a716-446655440000\",\"BaseRevision\":7,\"baseRevision\":7,\"narrative\":\"ok\"}")]
    [InlineData("{\"requestId\":\"550e8400-e29b-41d4-a716-446655440000\",\"baseRevision\":7,\"narrative\":\"a\",\"narrative\":\"b\"}")]
    [InlineData("{\"requestId\":\"550e8400-e29b-41d4-a716-446655440000\",\"baseRevision\":7,\"narrative\":\"a\",\"NARRATIVE\":\"b\"}")]
    [InlineData("{\"requestId\":\"550e8400-e29b-41d4-a716-446655440000\",\"baseRevision\":7,\"NARRATIVE\":\"a\",\"narrative\":\"b\"}")]
    [InlineData("{\"requestId\":\"550e8400-e29b-41d4-a716-446655440000\",\"baseRevision\":7,\"narrative\":\"ok\",\"hp\":1,\"HP\":2}")]
    public void Validate_DuplicateKeysIncludingCasingAndEscapes_ReturnsDuplicateField(string payload)
    {
        AssertFailure(
            _validator.Validate(payload, ValidExpectation),
            AiNarrativeProposalFailureCode.DuplicateField,
            AiNarrativeProposalFailureCodes.DuplicateField);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"baseRevision\":7,\"narrative\":\"ok\"}")]
    [InlineData("{\"requestId\":\"550e8400-e29b-41d4-a716-446655440000\",\"narrative\":\"ok\"}")]
    [InlineData("{\"requestId\":\"550e8400-e29b-41d4-a716-446655440000\",\"baseRevision\":7}")]
    public void Validate_MissingRequiredField_ReturnsMissingRequiredField(string payload)
    {
        AssertFailure(
            _validator.Validate(payload, ValidExpectation),
            AiNarrativeProposalFailureCode.MissingRequiredField,
            AiNarrativeProposalFailureCodes.MissingRequiredField);
    }

    [Theory]
    [InlineData("123")]
    [InlineData("true")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("\"\"")]
    [InlineData("\"   \"")]
    [InlineData("\"not-a-guid\"")]
    [InlineData("\"00000000-0000-0000-0000-000000000000\"")]
    [InlineData("\" 550e8400-e29b-41d4-a716-446655440000\"")]
    [InlineData("\"550e8400-e29b-41d4-a716-446655440000 \"")]
    [InlineData("\"{550e8400-e29b-41d4-a716-446655440000}\"")]
    [InlineData("\"(550e8400-e29b-41d4-a716-446655440000)\"")]
    [InlineData("\"550e8400e29b41d4a716446655440000\"")]
    public void Validate_InvalidOrMalformedRequestId_ReturnsInvalidRequestId(string rawRequestIdToken)
    {
        var json =
            $"{{\"requestId\":{rawRequestIdToken},\"baseRevision\":{ExpectedBaseRevision},\"narrative\":\"ok\"}}";

        AssertFailure(
            _validator.Validate(json, ValidExpectation),
            AiNarrativeProposalFailureCode.InvalidRequestId,
            AiNarrativeProposalFailureCodes.InvalidRequestId);
    }

    [Fact]
    public void Validate_WrongRequestId_ReturnsRequestIdMismatch()
    {
        var json = BuildJson(OtherRequestId.ToString("D"), ExpectedBaseRevision.ToString(), "Wrong request.");

        AssertFailure(
            _validator.Validate(json, ValidExpectation),
            AiNarrativeProposalFailureCode.RequestIdMismatch,
            AiNarrativeProposalFailureCodes.RequestIdMismatch);
    }

    [Theory]
    [InlineData("\"7\"")]
    [InlineData("\"07\"")]
    [InlineData("true")]
    [InlineData("false")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("0")]
    [InlineData("-0")]
    [InlineData("-7")]
    [InlineData("7.0")]
    [InlineData("7.5")]
    [InlineData("7e0")]
    [InlineData("7E0")]
    [InlineData("1e2")]
    [InlineData("9223372036854775808")]
    public void Validate_InvalidBaseRevisionTypeNumericStringOrNonPositiveIntegral_ReturnsInvalidBaseRevision(string rawBaseRevisionToken)
    {
        var json =
            $"{{\"requestId\":\"{ExpectedRequestId:D}\",\"baseRevision\":{rawBaseRevisionToken},\"narrative\":\"ok\"}}";

        AssertFailure(
            _validator.Validate(json, ValidExpectation),
            AiNarrativeProposalFailureCode.InvalidBaseRevision,
            AiNarrativeProposalFailureCodes.InvalidBaseRevision);
    }

    [Theory]
    [InlineData(6)]
    [InlineData(1)]
    [InlineData(8)]
    [InlineData(999)]
    public void Validate_StaleOrFutureBaseRevision_ReturnsBaseRevisionMismatch(long actualRevision)
    {
        var json = BuildJson(ExpectedRequestId.ToString("D"), actualRevision.ToString(), "Revision mismatch.");

        AssertFailure(
            _validator.Validate(json, ValidExpectation),
            AiNarrativeProposalFailureCode.BaseRevisionMismatch,
            AiNarrativeProposalFailureCodes.BaseRevisionMismatch);
    }

    [Theory]
    [InlineData("123")]
    [InlineData("true")]
    [InlineData("false")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("\"\"")]
    [InlineData("\"   \"")]
    [InlineData("\"\\r\\n\\t \"")]
    [InlineData("\"null\\u0000byte\"")]
    [InlineData("\"bell\\u0007char\"")]
    [InlineData("\"ansi\\u001B[31mred\"")]
    [InlineData("\"del\\u007Fchar\"")]
    [InlineData("\"c1\\u0085control\"")]
    public void Validate_InvalidNarrativeTypeEmptyOrDisallowedControlChars_ReturnsInvalidNarrative(string rawNarrativeToken)
    {
        var json =
            $"{{\"requestId\":\"{ExpectedRequestId:D}\",\"baseRevision\":{ExpectedBaseRevision},\"narrative\":{rawNarrativeToken}}}";

        AssertFailure(
            _validator.Validate(json, ValidExpectation),
            AiNarrativeProposalFailureCode.InvalidNarrative,
            AiNarrativeProposalFailureCodes.InvalidNarrative);
    }

    [Fact]
    public void Validate_NarrativeLengthBoundary_AllowsMaxAndRejectsMaxPlusOne()
    {
        var maxAscii = new string('a', AiNarrativeProposalProtocol.MaxNarrativeLength);
        var overMaxAscii = new string('a', AiNarrativeProposalProtocol.MaxNarrativeLength + 1);
        var maxCjk = new string('影', AiNarrativeProposalProtocol.MaxNarrativeLength);
        var overMaxCjk = new string('影', AiNarrativeProposalProtocol.MaxNarrativeLength + 1);

        var maxAsciiResult = _validator.Validate(BuildJson(ExpectedRequestId.ToString("D"), ExpectedBaseRevision.ToString(), maxAscii), ValidExpectation);
        var maxCjkResult = _validator.Validate(BuildJson(ExpectedRequestId.ToString("D"), ExpectedBaseRevision.ToString(), maxCjk), ValidExpectation);

        Assert.True(maxAsciiResult.IsSuccess);
        Assert.Equal(AiNarrativeProposalProtocol.MaxNarrativeLength, maxAsciiResult.Proposal!.Narrative.Length);
        Assert.True(maxCjkResult.IsSuccess);
        Assert.Equal(AiNarrativeProposalProtocol.MaxNarrativeLength, maxCjkResult.Proposal!.Narrative.Length);

        AssertFailure(
            _validator.Validate(BuildJson(ExpectedRequestId.ToString("D"), ExpectedBaseRevision.ToString(), overMaxAscii), ValidExpectation),
            AiNarrativeProposalFailureCode.NarrativeTooLong,
            AiNarrativeProposalFailureCodes.NarrativeTooLong);
        AssertFailure(
            _validator.Validate(BuildJson(ExpectedRequestId.ToString("D"), ExpectedBaseRevision.ToString(), overMaxCjk), ValidExpectation),
            AiNarrativeProposalFailureCode.NarrativeTooLong,
            AiNarrativeProposalFailureCodes.NarrativeTooLong);
    }

    [Fact]
    public void Validate_PayloadByteSizeBoundary_AllowsExactMaxAndRejectsMaxPlusOne()
    {
        var coreJson = BuildJson(ExpectedRequestId.ToString("D"), ExpectedBaseRevision.ToString(), "Boundary payload.");
        var coreByteLength = Encoding.UTF8.GetByteCount(coreJson);
        var paddingNeeded = AiNarrativeProposalProtocol.MaxPayloadBytes - coreByteLength;
        Assert.True(paddingNeeded > 0);

        var exactMaxPayload = coreJson + new string(' ', paddingNeeded);
        var overMaxPayload = exactMaxPayload + " ";

        Assert.Equal(AiNarrativeProposalProtocol.MaxPayloadBytes, Encoding.UTF8.GetByteCount(exactMaxPayload));
        Assert.Equal(AiNarrativeProposalProtocol.MaxPayloadBytes + 1, Encoding.UTF8.GetByteCount(overMaxPayload));

        var exactResult = _validator.Validate(Encoding.UTF8.GetBytes(exactMaxPayload), ValidExpectation);
        Assert.True(exactResult.IsSuccess);
        Assert.Equal("Boundary payload.", exactResult.Proposal!.Narrative);

        AssertFailure(
            _validator.Validate(Encoding.UTF8.GetBytes(overMaxPayload), ValidExpectation),
            AiNarrativeProposalFailureCode.PayloadTooLarge,
            AiNarrativeProposalFailureCodes.PayloadTooLarge);
        AssertFailure(
            _validator.Validate(overMaxPayload, ValidExpectation),
            AiNarrativeProposalFailureCode.PayloadTooLarge,
            AiNarrativeProposalFailureCodes.PayloadTooLarge);
    }

    [Fact]
    public void FailureCodes_AllEnumValuesMapToUniqueFixedSafeAsciiCodesAndNeverLeakModelText()
    {
        var allEnumValues = Enum.GetValues<AiNarrativeProposalFailureCode>();
        var mappedCodes = new HashSet<string>(StringComparer.Ordinal);
        var safeCodePattern = new Regex("^proposal_[a-z0-9_]+$", RegexOptions.CultureInvariant);

        foreach (var value in allEnumValues)
        {
            var code = AiNarrativeProposalFailureCodes.ToCode(value);
            Assert.Matches(safeCodePattern, code);
            Assert.True(AiNarrativeProposalFailureCodes.All.Contains(code));
            Assert.True(mappedCodes.Add(code), $"Duplicate failure code mapped for {value}: {code}");
        }

        Assert.Equal(allEnumValues.Length, AiNarrativeProposalFailureCodes.All.Count);

        const string leakMarker = "SECRET_RAW_MODEL_LEAK_MARKER_9F2A";
        string[] failingPayloads =
        [
            $"```json\n{{\"narrative\":\"{leakMarker}\"}}\n```",
            $"{{\"requestId\":\"{ExpectedRequestId:D}\",\"baseRevision\":{ExpectedBaseRevision},\"narrative\":\"{leakMarker}\",\"stateChanges\":[]}}",
            $"{{\"requestId\":\"{ExpectedRequestId:D}\",\"baseRevision\":{ExpectedBaseRevision},\"narrative\":\"{leakMarker}\"}} {leakMarker}",
            $"{{\"requestId\":\"{leakMarker}\",\"baseRevision\":{ExpectedBaseRevision},\"narrative\":\"ok\"}}",
            $"{{\"requestId\":\"{OtherRequestId:D}\",\"baseRevision\":{ExpectedBaseRevision},\"narrative\":\"{leakMarker}\"}}",
            $"{{\"requestId\":\"{ExpectedRequestId:D}\",\"baseRevision\":{ExpectedBaseRevision - 1},\"narrative\":\"{leakMarker}\"}}",
            $"{{\"requestId\":\"{ExpectedRequestId:D}\",\"baseRevision\":{ExpectedBaseRevision},\"narrative\":\"{leakMarker}{new string('x', AiNarrativeProposalProtocol.MaxNarrativeLength)}\"}}",
            $"{{\"requestId\":\"{ExpectedRequestId:D}\",\"baseRevision\":{ExpectedBaseRevision},\"narrative\":\"{leakMarker}\"}}" + new string(' ', AiNarrativeProposalProtocol.MaxPayloadBytes)
        ];

        foreach (var payload in failingPayloads)
        {
            var result = _validator.Validate(payload, ValidExpectation);
            Assert.False(result.IsSuccess);
            Assert.Null(result.Proposal);
            Assert.NotNull(result.FailureCode);
            Assert.True(AiNarrativeProposalFailureCodes.All.Contains(result.FailureCode!));
            Assert.DoesNotContain(leakMarker, result.FailureCode!, StringComparison.Ordinal);
            Assert.DoesNotContain(leakMarker, result.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain("Exception", result.FailureCode!, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Exception", result.ToString(), StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void ProtocolTypes_AreInternalImmutableAndZeroDependency()
    {
        Type[] proposalTypes =
        [
            typeof(AiNarrativeProposalProtocol),
            typeof(AiNarrativeProposalExpectation),
            typeof(AiNarrativeProposalFailureCode),
            typeof(AiNarrativeProposalFailureCodes),
            typeof(AiNarrativeProposal),
            typeof(AiNarrativeProposalValidationResult),
            typeof(IAiNarrativeProposalValidator),
            typeof(AiNarrativeProposalValidator)
        ];

        foreach (var type in proposalTypes)
        {
            Assert.False(type.IsPublic, $"Type {type.Name} must remain internal.");
        }

        var validatorConstructors = typeof(AiNarrativeProposalValidator)
            .GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        var singleCtor = Assert.Single(validatorConstructors);
        Assert.Empty(singleCtor.GetParameters());

        var validatorInstanceFields = typeof(AiNarrativeProposalValidator)
            .GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.Empty(validatorInstanceFields);

        var proposalProperties = typeof(AiNarrativeProposal)
            .GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.Equal<string>(
            new[]
            {
                nameof(AiNarrativeProposal.BaseRevision),
                nameof(AiNarrativeProposal.Narrative),
                nameof(AiNarrativeProposal.ProtocolName),
                nameof(AiNarrativeProposal.RequestId)
            },
            proposalProperties.Select(property => property.Name).OrderBy(name => name, StringComparer.Ordinal).AsEnumerable());
        Assert.All(proposalProperties, property => Assert.False(property.CanWrite));

        var resultPropertyNames = typeof(AiNarrativeProposalValidationResult)
            .GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
            .Select(property => property.Name)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal<string>(
            new[]
            {
                nameof(AiNarrativeProposalValidationResult.Failure),
                nameof(AiNarrativeProposalValidationResult.FailureCode),
                nameof(AiNarrativeProposalValidationResult.IsSuccess),
                nameof(AiNarrativeProposalValidationResult.Proposal)
            },
            resultPropertyNames.AsEnumerable());
    }

    private static string BuildJson(string requestId, string baseRevision, string narrative) =>
        $"{{\"requestId\":\"{requestId}\",\"baseRevision\":{baseRevision},\"narrative\":\"{narrative}\"}}";

    private static void AssertFailure(
        AiNarrativeProposalValidationResult result,
        AiNarrativeProposalFailureCode expectedFailure,
        string expectedCode)
    {
        Assert.False(result.IsSuccess);
        Assert.Null(result.Proposal);
        Assert.Equal(expectedFailure, result.Failure);
        Assert.Equal(expectedCode, result.FailureCode);
    }
}
