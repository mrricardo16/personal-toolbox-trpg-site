using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Trpg.Multiplayer.Api.Ai.Transport;
using Trpg.Multiplayer.Api.Rooms;

namespace Trpg.Multiplayer.Api.Ai.Gateway;

internal sealed class AiCompletionGateway : IAiCompletionGateway
{
    internal const string HttpClientName = AiCompletionGatewayHttpClientFactory.HttpClientName;

    private static readonly UTF8Encoding StrictUtf8 = new(
        encoderShouldEmitUTF8Identifier: false,
        throwOnInvalidBytes: true);

    private static readonly JsonDocumentOptions StrictJsonOptions = new()
    {
        AllowTrailingCommas = false,
        CommentHandling = JsonCommentHandling.Disallow,
        MaxDepth = 32
    };

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IAiEndpointPolicy _endpointPolicy;
    private readonly AiCompletionGatewayOptions _options;
    private readonly ILogger<AiCompletionGateway>? _logger;

    internal AiCompletionGateway(
        IHttpClientFactory httpClientFactory,
        IAiEndpointPolicy endpointPolicy,
        AiCompletionGatewayOptions? options = null,
        ILogger<AiCompletionGateway>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(httpClientFactory);
        ArgumentNullException.ThrowIfNull(endpointPolicy);

        _httpClientFactory = httpClientFactory;
        _endpointPolicy = endpointPolicy;
        _options = options ?? AiCompletionGatewayOptions.Default;
        _logger = logger;
    }

    public async Task<AiCompletionResult> CompleteAsync(
        RoomAiConfiguration configuration,
        string credential,
        AiCompletionRequest request,
        CancellationToken cancellationToken)
    {
        var validationError = ValidateConfigurationAndCredential(configuration, credential);
        if (validationError is not null)
        {
            return Fail(validationError);
        }

        var (inputError, validatedMessages) = ValidateAndCopyMessages(request);
        if (inputError is not null || validatedMessages is null)
        {
            return Fail(inputError ?? AiCompletionFailureCodes.InvalidInput);
        }

        if (string.IsNullOrWhiteSpace(configuration.Endpoint))
        {
            return Fail(AiCompletionFailureCodes.EndpointRejected);
        }

        var payloadBytes = SerializeRequestPayload(
            configuration.Model,
            validatedMessages,
            request.MaxTokens,
            request.Temperature);
        if (payloadBytes.Length > _options.MaxRequestBytes)
        {
            return Fail(AiCompletionFailureCodes.RequestTooLarge);
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return Fail(AiCompletionFailureCodes.RequestCancelled);
        }

        var stopwatch = Stopwatch.StartNew();
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(_options.RequestTimeout);

        try
        {
            var endpointResult = await _endpointPolicy.ValidateAsync(configuration.Endpoint, timeoutCts.Token);
            if (endpointResult is null || !endpointResult.IsAllowed || endpointResult.Uri is null)
            {
                stopwatch.Stop();
                return Fail(MapEndpointFailureCode(endpointResult?.Code), stopwatch.ElapsedMilliseconds);
            }

            if (!IsValidatedHttpsUri(endpointResult.Uri))
            {
                stopwatch.Stop();
                return Fail(AiCompletionFailureCodes.EndpointRejected, stopwatch.ElapsedMilliseconds);
            }

            using var httpRequest = new HttpRequestMessage(HttpMethod.Post, endpointResult.Uri);
            var httpContent = new ByteArrayContent(payloadBytes);
            httpContent.Headers.ContentType = new MediaTypeHeaderValue("application/json")
            {
                CharSet = "utf-8"
            };
            httpRequest.Content = httpContent;
            httpRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", credential);
            httpRequest.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

            using var client = _httpClientFactory.CreateClient(HttpClientName);
            using var response = await client.SendAsync(
                httpRequest,
                HttpCompletionOption.ResponseHeadersRead,
                timeoutCts.Token);

            var statusFailure = MapStatusFailure(response.StatusCode);
            if (statusFailure is not null)
            {
                stopwatch.Stop();
                return Fail(statusFailure, stopwatch.ElapsedMilliseconds);
            }

            if (!IsAllowedResponseContentType(response.Content?.Headers.ContentType))
            {
                stopwatch.Stop();
                return Fail(AiCompletionFailureCodes.InvalidResponse, stopwatch.ElapsedMilliseconds);
            }

            var readResult = await ReadBoundedBodyAsync(response, _options.MaxResponseBytes, timeoutCts.Token);
            stopwatch.Stop();

            if (readResult.IsTooLarge)
            {
                return Fail(AiCompletionFailureCodes.ResponseTooLarge, stopwatch.ElapsedMilliseconds);
            }

            var parseResult = TryParseCompletionResponse(readResult.Payload);
            if (!parseResult.IsSuccess || parseResult.Content is null)
            {
                return Fail(
                    parseResult.FailureCode ?? AiCompletionFailureCodes.InvalidResponse,
                    stopwatch.ElapsedMilliseconds);
            }

            if (ContainsCredentialEcho(parseResult.Content, credential))
            {
                return Fail(AiCompletionFailureCodes.SecretLeakDetected, stopwatch.ElapsedMilliseconds);
            }

            _logger?.LogInformation(
                "AI completion gateway request succeeded in {LatencyMs}ms.",
                stopwatch.ElapsedMilliseconds);

            return AiCompletionResult.Succeeded(parseResult.Content, stopwatch.ElapsedMilliseconds);
        }
        catch (OperationCanceledException)
        {
            stopwatch.Stop();
            var code = cancellationToken.IsCancellationRequested
                ? AiCompletionFailureCodes.RequestCancelled
                : AiCompletionFailureCodes.Timeout;
            return Fail(code, stopwatch.ElapsedMilliseconds);
        }
        catch (TimeoutException)
        {
            stopwatch.Stop();
            return Fail(AiCompletionFailureCodes.Timeout, stopwatch.ElapsedMilliseconds);
        }
        catch (HttpRequestException ex)
        {
            stopwatch.Stop();
            var code = AiTransportPolicyException.TryFind(ex, out var policyException)
                ? policyException.FailureCode
                : AiCompletionFailureCodes.NetworkError;
            return Fail(code, stopwatch.ElapsedMilliseconds);
        }
        catch (IOException)
        {
            stopwatch.Stop();
            return Fail(AiCompletionFailureCodes.NetworkError, stopwatch.ElapsedMilliseconds);
        }
    }

    private string? ValidateConfigurationAndCredential(RoomAiConfiguration? configuration, string? credential)
    {
        if (configuration is null)
        {
            return AiCompletionFailureCodes.ConfigurationInvalid;
        }

        if (!IsSupportedProvider(configuration.Provider))
        {
            return AiCompletionFailureCodes.UnsupportedProvider;
        }

        if (!IsValidModel(configuration.Model))
        {
            return AiCompletionFailureCodes.InvalidModel;
        }

        if (!configuration.CredentialPresent || string.IsNullOrWhiteSpace(credential))
        {
            return AiCompletionFailureCodes.CredentialMissing;
        }

        if (!IsHeaderSafeCredential(credential))
        {
            return AiCompletionFailureCodes.CredentialInvalid;
        }

        return null;
    }

    private (string? ErrorCode, List<AiCompletionMessage>? Messages) ValidateAndCopyMessages(AiCompletionRequest? request)
    {
        if (request is null || request.Messages is null || request.Messages.Count == 0)
        {
            return (AiCompletionFailureCodes.InvalidInput, null);
        }

        if (request.Messages.Count > _options.MaxMessageCount)
        {
            return (AiCompletionFailureCodes.RequestTooLarge, null);
        }

        if (request.MaxTokens is int maxTokens
            && (maxTokens < 1 || maxTokens > _options.MaxCompletionTokens))
        {
            return (AiCompletionFailureCodes.InvalidInput, null);
        }

        if (request.Temperature is double temperature
            && (double.IsNaN(temperature) || double.IsInfinity(temperature) || temperature < 0.0 || temperature > 2.0))
        {
            return (AiCompletionFailureCodes.InvalidInput, null);
        }

        var copied = new List<AiCompletionMessage>(request.Messages.Count);
        var totalInputBytes = 0;
        var hasUserMessage = false;

        foreach (var message in request.Messages)
        {
            if (message is null)
            {
                return (AiCompletionFailureCodes.InvalidInput, null);
            }

            if (message.Role is not (AiCompletionMessageRole.System
                or AiCompletionMessageRole.User
                or AiCompletionMessageRole.Assistant))
            {
                return (AiCompletionFailureCodes.InvalidInput, null);
            }

            if (string.IsNullOrWhiteSpace(message.Content))
            {
                return (AiCompletionFailureCodes.InvalidInput, null);
            }

            var messageBytes = Encoding.UTF8.GetByteCount(message.Content);
            if (messageBytes > _options.MaxMessageBytes)
            {
                return (AiCompletionFailureCodes.RequestTooLarge, null);
            }

            totalInputBytes += messageBytes;
            if (totalInputBytes > _options.MaxTotalInputBytes)
            {
                return (AiCompletionFailureCodes.RequestTooLarge, null);
            }

            if (message.Role == AiCompletionMessageRole.User)
            {
                hasUserMessage = true;
            }

            copied.Add(message);
        }

        if (!hasUserMessage)
        {
            return (AiCompletionFailureCodes.InvalidInput, null);
        }

        return (null, copied);
    }

    private static bool IsSupportedProvider(string? provider) =>
        string.Equals(provider, RoomAiProviders.DeepSeek, StringComparison.Ordinal)
        || string.Equals(provider, RoomAiProviders.OpenAiCompatible, StringComparison.Ordinal);

    private static bool IsValidModel(string? model)
    {
        if (string.IsNullOrEmpty(model) || model.Length > AiCompletionGatewayOptions.DefaultMaxModelLength)
        {
            return false;
        }

        foreach (var ch in model)
        {
            if (ch < 0x21 || ch > 0x7E)
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsHeaderSafeCredential(string credential)
    {
        if (credential.Length > AiCompletionGatewayOptions.DefaultMaxCredentialLength)
        {
            return false;
        }

        foreach (var ch in credential)
        {
            if (ch < 0x21 || ch > 0x7E)
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsValidatedHttpsUri(Uri uri) =>
        uri.IsAbsoluteUri
        && string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
        && !string.IsNullOrWhiteSpace(uri.Host)
        && string.IsNullOrEmpty(uri.UserInfo);

    private static string MapEndpointFailureCode(string? policyCode) =>
        string.Equals(policyCode, AiConnectionTestCodes.DnsResolutionFailed, StringComparison.Ordinal)
            ? AiCompletionFailureCodes.DnsResolutionFailed
            : AiCompletionFailureCodes.EndpointRejected;

    private static string? MapStatusFailure(HttpStatusCode statusCode)
    {
        var code = (int)statusCode;
        if (code is >= 300 and <= 399)
        {
            return AiCompletionFailureCodes.RedirectRejected;
        }

        if (statusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            return AiCompletionFailureCodes.ProviderUnauthorized;
        }

        if (statusCode == HttpStatusCode.TooManyRequests)
        {
            return AiCompletionFailureCodes.ProviderRateLimited;
        }

        if (code is < 200 or > 299)
        {
            return AiCompletionFailureCodes.ProviderHttpError;
        }

        return null;
    }

    private static bool IsAllowedResponseContentType(MediaTypeHeaderValue? contentType)
    {
        if (contentType is null || string.IsNullOrWhiteSpace(contentType.MediaType))
        {
            return true;
        }

        if (!string.Equals(contentType.MediaType, "application/json", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(contentType.CharSet))
        {
            var charset = contentType.CharSet.Trim('"');
            if (!string.Equals(charset, "utf-8", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(charset, "utf8", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    private static byte[] SerializeRequestPayload(
        string model,
        IReadOnlyList<AiCompletionMessage> messages,
        int? maxTokens,
        double? temperature)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("model", model);
            writer.WritePropertyName("messages");
            writer.WriteStartArray();
            foreach (var message in messages)
            {
                writer.WriteStartObject();
                writer.WriteString("role", ToWireRole(message.Role));
                writer.WriteString("content", message.Content);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteBoolean("stream", false);

            if (maxTokens.HasValue)
            {
                writer.WriteNumber("max_tokens", maxTokens.Value);
            }

            if (temperature.HasValue)
            {
                writer.WriteNumber("temperature", temperature.Value);
            }

            writer.WriteEndObject();
        }

        return stream.ToArray();
    }

    private static string ToWireRole(AiCompletionMessageRole role) => role switch
    {
        AiCompletionMessageRole.System => "system",
        AiCompletionMessageRole.User => "user",
        AiCompletionMessageRole.Assistant => "assistant",
        _ => throw new ArgumentOutOfRangeException(nameof(role))
    };

    private static async Task<BoundedReadResult> ReadBoundedBodyAsync(
        HttpResponseMessage response,
        int maxResponseBytes,
        CancellationToken cancellationToken)
    {
        if (response.Content is null)
        {
            return BoundedReadResult.Ok(Array.Empty<byte>());
        }

        if (response.Content.Headers.ContentLength is long declaredLength
            && declaredLength > maxResponseBytes)
        {
            return BoundedReadResult.TooLarge();
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var bufferStream = new MemoryStream();
        var chunk = new byte[Math.Min(8192, maxResponseBytes + 1)];

        while (true)
        {
            var remainingAllowed = maxResponseBytes - (int)bufferStream.Length;
            var bytesToRead = Math.Min(chunk.Length, remainingAllowed + 1);
            var read = await stream.ReadAsync(chunk.AsMemory(0, bytesToRead), cancellationToken);
            if (read == 0)
            {
                break;
            }

            if (bufferStream.Length + read > maxResponseBytes)
            {
                return BoundedReadResult.TooLarge();
            }

            bufferStream.Write(chunk, 0, read);
        }

        return BoundedReadResult.Ok(bufferStream.ToArray());
    }

    private static ParseResult TryParseCompletionResponse(byte[] payload)
    {
        if (payload.Length == 0)
        {
            return ParseResult.Failed(AiCompletionFailureCodes.InvalidResponse);
        }

        if (payload.Length >= 3
            && payload[0] == 0xEF
            && payload[1] == 0xBB
            && payload[2] == 0xBF)
        {
            return ParseResult.Failed(AiCompletionFailureCodes.InvalidResponse);
        }

        try
        {
            _ = StrictUtf8.GetCharCount(payload);
        }
        catch (DecoderFallbackException)
        {
            return ParseResult.Failed(AiCompletionFailureCodes.InvalidResponse);
        }

        try
        {
            using var document = JsonDocument.Parse(payload, StrictJsonOptions);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return ParseResult.Failed(AiCompletionFailureCodes.InvalidResponse);
            }

            if (!TryReadUniqueObjectProperties(document.RootElement, out var rootProps)
                || !rootProps.TryGetValue("choices", out var choices)
                || choices.ValueKind != JsonValueKind.Array
                || choices.GetArrayLength() != 1)
            {
                return ParseResult.Failed(AiCompletionFailureCodes.InvalidResponse);
            }

            var choice = choices[0];
            if (choice.ValueKind != JsonValueKind.Object
                || !TryReadUniqueObjectProperties(choice, out var choiceProps))
            {
                return ParseResult.Failed(AiCompletionFailureCodes.InvalidResponse);
            }

            if (choiceProps.ContainsKey("delta"))
            {
                return ParseResult.Failed(AiCompletionFailureCodes.InvalidResponse);
            }

            if (choiceProps.TryGetValue("finish_reason", out var finishReasonElement))
            {
                if (finishReasonElement.ValueKind != JsonValueKind.String)
                {
                    return ParseResult.Failed(AiCompletionFailureCodes.InvalidResponse);
                }

                var finishReason = finishReasonElement.GetString();
                if (string.Equals(finishReason, "length", StringComparison.Ordinal))
                {
                    return ParseResult.Failed(AiCompletionFailureCodes.ResponseTruncated);
                }

                if (string.Equals(finishReason, "tool_calls", StringComparison.Ordinal)
                    || string.Equals(finishReason, "function_call", StringComparison.Ordinal))
                {
                    return ParseResult.Failed(AiCompletionFailureCodes.ToolCallsRejected);
                }

                if (!string.Equals(finishReason, "stop", StringComparison.Ordinal))
                {
                    return ParseResult.Failed(AiCompletionFailureCodes.InvalidResponse);
                }
            }

            if (!choiceProps.TryGetValue("message", out var messageElement)
                || messageElement.ValueKind != JsonValueKind.Object
                || !TryReadUniqueObjectProperties(messageElement, out var messageProps))
            {
                return ParseResult.Failed(AiCompletionFailureCodes.InvalidResponse);
            }

            if (messageProps.TryGetValue("role", out var roleElement))
            {
                if (roleElement.ValueKind != JsonValueKind.String
                    || !string.Equals(roleElement.GetString(), "assistant", StringComparison.Ordinal))
                {
                    return ParseResult.Failed(AiCompletionFailureCodes.InvalidResponse);
                }
            }

            if (messageProps.TryGetValue("tool_calls", out var toolCallsElement)
                && HasToolCalls(toolCallsElement))
            {
                return ParseResult.Failed(AiCompletionFailureCodes.ToolCallsRejected);
            }

            if (messageProps.TryGetValue("function_call", out var functionCallElement)
                && functionCallElement.ValueKind != JsonValueKind.Null)
            {
                return ParseResult.Failed(AiCompletionFailureCodes.ToolCallsRejected);
            }

            if (messageProps.TryGetValue("refusal", out var refusalElement))
            {
                if (refusalElement.ValueKind != JsonValueKind.Null
                    && (refusalElement.ValueKind != JsonValueKind.String
                        || !string.IsNullOrWhiteSpace(refusalElement.GetString())))
                {
                    return ParseResult.Failed(AiCompletionFailureCodes.InvalidResponse);
                }
            }

            if (!messageProps.TryGetValue("content", out var contentElement)
                || contentElement.ValueKind != JsonValueKind.String)
            {
                return ParseResult.Failed(AiCompletionFailureCodes.InvalidResponse);
            }

            var content = contentElement.GetString();
            if (string.IsNullOrWhiteSpace(content))
            {
                return ParseResult.Failed(AiCompletionFailureCodes.InvalidResponse);
            }

            return ParseResult.Ok(content);
        }
        catch (JsonException)
        {
            return ParseResult.Failed(AiCompletionFailureCodes.InvalidResponse);
        }
    }

    private static bool TryReadUniqueObjectProperties(
        JsonElement element,
        out Dictionary<string, JsonElement> properties)
    {
        properties = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
        {
            if (!properties.TryAdd(property.Name, property.Value))
            {
                return false;
            }
        }

        return true;
    }

    private static bool HasToolCalls(JsonElement toolCallsElement) => toolCallsElement.ValueKind switch
    {
        JsonValueKind.Null => false,
        JsonValueKind.Array => toolCallsElement.GetArrayLength() > 0,
        _ => true
    };

    private static bool ContainsCredentialEcho(string content, string credential)
    {
        if (string.IsNullOrEmpty(credential))
        {
            return false;
        }

        if (MatchesCredentialVariant(content, credential))
        {
            return true;
        }

        var current = content;
        for (var pass = 0; pass < 2 && current.Contains('\\', StringComparison.Ordinal); pass++)
        {
            var decoded = DecodeJsonStringEscapes(current);
            if (string.Equals(decoded, current, StringComparison.Ordinal))
            {
                break;
            }

            if (MatchesCredentialVariant(decoded, credential))
            {
                return true;
            }

            current = decoded;
        }

        return false;
    }

    private static bool MatchesCredentialVariant(string text, string credential)
    {
        if (text.Contains(credential, StringComparison.Ordinal))
        {
            return true;
        }

        if (credential.Length >= 8)
        {
            if (text.Contains(credential, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            var escaped = Uri.EscapeDataString(credential);
            if (!string.Equals(escaped, credential, StringComparison.Ordinal)
                && text.Contains(escaped, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (text.Contains('%', StringComparison.Ordinal))
            {
                var unescaped = Uri.UnescapeDataString(text);
                if (unescaped.Contains(credential, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static string DecodeJsonStringEscapes(string value)
    {
        var builder = new StringBuilder(value.Length);
        for (var i = 0; i < value.Length; i++)
        {
            var ch = value[i];
            if (ch == '\\' && i + 1 < value.Length)
            {
                var next = value[i + 1];
                switch (next)
                {
                    case '"':
                        builder.Append('"');
                        i++;
                        continue;
                    case '\\':
                        builder.Append('\\');
                        i++;
                        continue;
                    case '/':
                        builder.Append('/');
                        i++;
                        continue;
                    case 'b':
                        builder.Append('\b');
                        i++;
                        continue;
                    case 'f':
                        builder.Append('\f');
                        i++;
                        continue;
                    case 'n':
                        builder.Append('\n');
                        i++;
                        continue;
                    case 'r':
                        builder.Append('\r');
                        i++;
                        continue;
                    case 't':
                        builder.Append('\t');
                        i++;
                        continue;
                    case 'u' when i + 5 < value.Length
                        && TryParseHex4(value.AsSpan(i + 2, 4), out var codeUnit):
                        builder.Append(codeUnit);
                        i += 5;
                        continue;
                }
            }

            builder.Append(ch);
        }

        return builder.ToString();
    }

    private static bool TryParseHex4(ReadOnlySpan<char> hex, out char result)
    {
        var value = 0;
        for (var i = 0; i < 4; i++)
        {
            var digit = hex[i] switch
            {
                >= '0' and <= '9' => hex[i] - '0',
                >= 'a' and <= 'f' => hex[i] - 'a' + 10,
                >= 'A' and <= 'F' => hex[i] - 'A' + 10,
                _ => -1
            };

            if (digit < 0)
            {
                result = default;
                return false;
            }

            value = (value << 4) | digit;
        }

        result = (char)value;
        return true;
    }

    private AiCompletionResult Fail(string failureCode, long? latencyMs = null)
    {
        var result = AiCompletionResult.Failed(failureCode, latencyMs);
        _logger?.LogWarning(
            "AI completion gateway request failed with code {FailureCode} in {LatencyMs}ms.",
            result.FailureCode,
            result.LatencyMs);
        return result;
    }

    private readonly record struct BoundedReadResult(bool IsTooLarge, byte[] Payload)
    {
        internal static BoundedReadResult Ok(byte[] payload) => new(false, payload);

        internal static BoundedReadResult TooLarge() => new(true, Array.Empty<byte>());
    }

    private readonly record struct ParseResult(bool IsSuccess, string? Content, string? FailureCode)
    {
        internal static ParseResult Ok(string content) => new(true, content, null);

        internal static ParseResult Failed(string failureCode) => new(false, null, failureCode);
    }
}
