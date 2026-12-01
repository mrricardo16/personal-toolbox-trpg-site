using System.Text;
using System.Text.Json;
using System.Text.Unicode;

namespace Trpg.Multiplayer.Api.Ai.Proposals;

internal interface IAiNarrativeProposalValidator
{
    AiNarrativeProposalValidationResult Validate(
        ReadOnlySpan<byte> utf8Payload,
        AiNarrativeProposalExpectation expectation);

    AiNarrativeProposalValidationResult Validate(
        string? rawPayload,
        AiNarrativeProposalExpectation expectation);
}

internal sealed class AiNarrativeProposalValidator : IAiNarrativeProposalValidator
{
    private static readonly UTF8Encoding StrictUtf8 = new(
        encoderShouldEmitUTF8Identifier: false,
        throwOnInvalidBytes: true);

    private static readonly JsonReaderOptions StrictReaderOptions = new()
    {
        AllowTrailingCommas = false,
        CommentHandling = JsonCommentHandling.Disallow,
        MaxDepth = AiNarrativeProposalProtocol.MaxJsonDepth + 2
    };

    public static AiNarrativeProposalValidator Instance { get; } = new();

    public AiNarrativeProposalValidationResult Validate(
        string? rawPayload,
        AiNarrativeProposalExpectation expectation)
    {
        if (!IsValidExpectation(expectation))
        {
            return AiNarrativeProposalValidationResult.Fail(AiNarrativeProposalFailureCode.InvalidExpectation);
        }

        if (rawPayload is null || rawPayload.Length == 0)
        {
            return AiNarrativeProposalValidationResult.Fail(AiNarrativeProposalFailureCode.EmptyPayload);
        }

        int byteCount;
        try
        {
            byteCount = StrictUtf8.GetByteCount(rawPayload);
        }
        catch (EncoderFallbackException)
        {
            return AiNarrativeProposalValidationResult.Fail(AiNarrativeProposalFailureCode.InvalidUtf8);
        }

        if (byteCount == 0)
        {
            return AiNarrativeProposalValidationResult.Fail(AiNarrativeProposalFailureCode.EmptyPayload);
        }

        if (byteCount > AiNarrativeProposalProtocol.MaxPayloadBytes)
        {
            return AiNarrativeProposalValidationResult.Fail(AiNarrativeProposalFailureCode.PayloadTooLarge);
        }

        var buffer = new byte[byteCount];
        try
        {
            StrictUtf8.GetBytes(rawPayload, buffer);
        }
        catch (EncoderFallbackException)
        {
            return AiNarrativeProposalValidationResult.Fail(AiNarrativeProposalFailureCode.InvalidUtf8);
        }

        return Validate(buffer.AsSpan(), expectation);
    }

    public AiNarrativeProposalValidationResult Validate(
        ReadOnlySpan<byte> utf8Payload,
        AiNarrativeProposalExpectation expectation)
    {
        if (!IsValidExpectation(expectation))
        {
            return AiNarrativeProposalValidationResult.Fail(AiNarrativeProposalFailureCode.InvalidExpectation);
        }

        if (utf8Payload.IsEmpty)
        {
            return AiNarrativeProposalValidationResult.Fail(AiNarrativeProposalFailureCode.EmptyPayload);
        }

        if (utf8Payload.Length > AiNarrativeProposalProtocol.MaxPayloadBytes)
        {
            return AiNarrativeProposalValidationResult.Fail(AiNarrativeProposalFailureCode.PayloadTooLarge);
        }

        if (!Utf8.IsValid(utf8Payload))
        {
            return AiNarrativeProposalValidationResult.Fail(AiNarrativeProposalFailureCode.InvalidUtf8);
        }

        // Utf8JsonReader throws on a final block containing only JSON whitespace.
        var hasNonWhitespace = false;
        foreach (var value in utf8Payload)
        {
            if (value is not (0x20 or 0x09 or 0x0A or 0x0D))
            {
                hasNonWhitespace = true;
                break;
            }
        }

        if (!hasNonWhitespace)
        {
            return AiNarrativeProposalValidationResult.Fail(AiNarrativeProposalFailureCode.EmptyPayload);
        }

        var structureFailure = ValidateStructureAndTrailingData(utf8Payload, out var rootTokenType);
        if (structureFailure is { } structuralError)
        {
            return AiNarrativeProposalValidationResult.Fail(structuralError);
        }

        if (rootTokenType != JsonTokenType.StartObject)
        {
            return AiNarrativeProposalValidationResult.Fail(AiNarrativeProposalFailureCode.InvalidRootType);
        }

        return ParseAndValidateRootObject(utf8Payload, expectation);
    }

    private static bool IsValidExpectation(AiNarrativeProposalExpectation? expectation) =>
        expectation is not null
        && expectation.ExpectedRequestId != Guid.Empty
        && expectation.ExpectedBaseRevision > 0;

    private static AiNarrativeProposalFailureCode? ValidateStructureAndTrailingData(
        ReadOnlySpan<byte> utf8Payload,
        out JsonTokenType rootTokenType)
    {
        rootTokenType = JsonTokenType.None;
        var reader = new Utf8JsonReader(utf8Payload, StrictReaderOptions);

        bool hasRootToken;
        try
        {
            hasRootToken = reader.Read();
        }
        catch (JsonException)
        {
            return AiNarrativeProposalFailureCode.MalformedJson;
        }

        if (!hasRootToken)
        {
            return AiNarrativeProposalFailureCode.EmptyPayload;
        }

        rootTokenType = reader.TokenType;
        if (!TryValidateCurrentTokenString(ref reader))
        {
            return AiNarrativeProposalFailureCode.MalformedJson;
        }

        if (reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray)
        {
            var openContainers = 1;
            while (openContainers > 0)
            {
                bool readNext;
                try
                {
                    readNext = reader.Read();
                }
                catch (JsonException)
                {
                    return AiNarrativeProposalFailureCode.MalformedJson;
                }

                if (!readNext)
                {
                    return AiNarrativeProposalFailureCode.MalformedJson;
                }

                var effectiveDepth = reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray
                    ? reader.CurrentDepth + 1
                    : reader.CurrentDepth;
                if (effectiveDepth > AiNarrativeProposalProtocol.MaxJsonDepth)
                {
                    return AiNarrativeProposalFailureCode.ExcessiveNesting;
                }

                if (!TryValidateCurrentTokenString(ref reader))
                {
                    return AiNarrativeProposalFailureCode.MalformedJson;
                }

                if (reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray)
                {
                    openContainers++;
                }
                else if (reader.TokenType is JsonTokenType.EndObject or JsonTokenType.EndArray)
                {
                    openContainers--;
                }
            }
        }

        try
        {
            if (reader.Read())
            {
                return AiNarrativeProposalFailureCode.TrailingData;
            }
        }
        catch (JsonException)
        {
            return AiNarrativeProposalFailureCode.TrailingData;
        }

        if (reader.BytesConsumed < utf8Payload.Length)
        {
            var remaining = utf8Payload[(int)reader.BytesConsumed..];
            foreach (var current in remaining)
            {
                if (current is not ((byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n'))
                {
                    return AiNarrativeProposalFailureCode.TrailingData;
                }
            }
        }

        return null;
    }

    private static bool TryValidateCurrentTokenString(ref Utf8JsonReader reader)
    {
        if (reader.TokenType is not (JsonTokenType.String or JsonTokenType.PropertyName))
        {
            return true;
        }

        try
        {
            _ = reader.GetString();
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static AiNarrativeProposalValidationResult ParseAndValidateRootObject(
        ReadOnlySpan<byte> utf8Payload,
        AiNarrativeProposalExpectation expectation)
    {
        var reader = new Utf8JsonReader(utf8Payload, StrictReaderOptions);
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
        {
            return AiNarrativeProposalValidationResult.Fail(AiNarrativeProposalFailureCode.InvalidRootType);
        }

        var seenKeys = new HashSet<string>(3, StringComparer.OrdinalIgnoreCase);
        var hasUnknownField = false;

        var hasRequestId = false;
        var requestIdToken = JsonTokenType.None;
        string? rawRequestId = null;

        var hasBaseRevision = false;
        var baseRevisionToken = JsonTokenType.None;
        var baseRevisionIntegral = false;
        long parsedBaseRevision = 0;

        var hasNarrative = false;
        var narrativeToken = JsonTokenType.None;
        string? rawNarrative = null;

        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject)
            {
                break;
            }

            if (reader.TokenType != JsonTokenType.PropertyName)
            {
                return AiNarrativeProposalValidationResult.Fail(AiNarrativeProposalFailureCode.MalformedJson);
            }

            var propertyName = reader.GetString() ?? string.Empty;
            if (!seenKeys.Add(propertyName))
            {
                return AiNarrativeProposalValidationResult.Fail(AiNarrativeProposalFailureCode.DuplicateField);
            }

            if (!reader.Read())
            {
                return AiNarrativeProposalValidationResult.Fail(AiNarrativeProposalFailureCode.MalformedJson);
            }

            if (string.Equals(propertyName, AiNarrativeProposalProtocol.RequestIdField, StringComparison.Ordinal))
            {
                hasRequestId = true;
                requestIdToken = reader.TokenType;
                if (reader.TokenType == JsonTokenType.String)
                {
                    rawRequestId = reader.GetString();
                }
                else if (reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray)
                {
                    reader.Skip();
                }
            }
            else if (string.Equals(propertyName, AiNarrativeProposalProtocol.BaseRevisionField, StringComparison.Ordinal))
            {
                hasBaseRevision = true;
                baseRevisionToken = reader.TokenType;
                if (reader.TokenType == JsonTokenType.Number)
                {
                    baseRevisionIntegral = TryParseStrictPositiveInt64(ref reader, out parsedBaseRevision);
                }
                else if (reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray)
                {
                    reader.Skip();
                }
            }
            else if (string.Equals(propertyName, AiNarrativeProposalProtocol.NarrativeField, StringComparison.Ordinal))
            {
                hasNarrative = true;
                narrativeToken = reader.TokenType;
                if (reader.TokenType == JsonTokenType.String)
                {
                    rawNarrative = reader.GetString();
                }
                else if (reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray)
                {
                    reader.Skip();
                }
            }
            else
            {
                hasUnknownField = true;
                if (reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray)
                {
                    reader.Skip();
                }
            }
        }

        if (hasUnknownField)
        {
            return AiNarrativeProposalValidationResult.Fail(AiNarrativeProposalFailureCode.UnknownField);
        }

        if (!hasRequestId || !hasBaseRevision || !hasNarrative)
        {
            return AiNarrativeProposalValidationResult.Fail(AiNarrativeProposalFailureCode.MissingRequiredField);
        }

        if (requestIdToken != JsonTokenType.String || !TryParseStrictGuid(rawRequestId, out var parsedRequestId))
        {
            return AiNarrativeProposalValidationResult.Fail(AiNarrativeProposalFailureCode.InvalidRequestId);
        }

        if (parsedRequestId != expectation.ExpectedRequestId)
        {
            return AiNarrativeProposalValidationResult.Fail(AiNarrativeProposalFailureCode.RequestIdMismatch);
        }

        if (baseRevisionToken != JsonTokenType.Number || !baseRevisionIntegral)
        {
            return AiNarrativeProposalValidationResult.Fail(AiNarrativeProposalFailureCode.InvalidBaseRevision);
        }

        if (parsedBaseRevision != expectation.ExpectedBaseRevision)
        {
            return AiNarrativeProposalValidationResult.Fail(AiNarrativeProposalFailureCode.BaseRevisionMismatch);
        }

        if (narrativeToken != JsonTokenType.String || rawNarrative is null)
        {
            return AiNarrativeProposalValidationResult.Fail(AiNarrativeProposalFailureCode.InvalidNarrative);
        }

        if (rawNarrative.Length > AiNarrativeProposalProtocol.MaxNarrativeLength)
        {
            return AiNarrativeProposalValidationResult.Fail(AiNarrativeProposalFailureCode.NarrativeTooLong);
        }

        if (string.IsNullOrWhiteSpace(rawNarrative) || ContainsDisallowedControlCharacter(rawNarrative))
        {
            return AiNarrativeProposalValidationResult.Fail(AiNarrativeProposalFailureCode.InvalidNarrative);
        }

        return AiNarrativeProposalValidationResult.Success(
            new AiNarrativeProposal(parsedRequestId, parsedBaseRevision, rawNarrative));
    }

    private static bool TryParseStrictGuid(string? raw, out Guid value)
    {
        value = Guid.Empty;
        if (raw is null || raw.Length != 36)
        {
            return false;
        }

        return Guid.TryParseExact(raw, "D", out value) && value != Guid.Empty;
    }

    private static bool TryParseStrictPositiveInt64(ref Utf8JsonReader reader, out long value)
    {
        value = 0;
        var span = reader.ValueSpan;
        if (span.IsEmpty)
        {
            return false;
        }

        foreach (var current in span)
        {
            if (current is < (byte)'0' or > (byte)'9')
            {
                return false;
            }
        }

        return reader.TryGetInt64(out value) && value > 0;
    }

    private static bool ContainsDisallowedControlCharacter(string text)
    {
        foreach (var ch in text)
        {
            if (char.IsControl(ch) && ch is not ('\n' or '\r' or '\t'))
            {
                return true;
            }
        }

        return false;
    }
}
