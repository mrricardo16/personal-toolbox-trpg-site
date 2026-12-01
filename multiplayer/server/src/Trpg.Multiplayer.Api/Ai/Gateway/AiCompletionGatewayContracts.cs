using Trpg.Multiplayer.Api.Rooms;

namespace Trpg.Multiplayer.Api.Ai.Gateway;

internal static class AiCompletionFailureCodes
{
    internal const string ConfigurationInvalid = "CONFIGURATION_INVALID";
    internal const string UnsupportedProvider = "UNSUPPORTED_PROVIDER";
    internal const string InvalidModel = "INVALID_MODEL";
    internal const string InvalidInput = "INVALID_INPUT";
    internal const string RequestTooLarge = "REQUEST_TOO_LARGE";
    internal const string CredentialMissing = "CREDENTIAL_MISSING";
    internal const string CredentialInvalid = "CREDENTIAL_INVALID";
    internal const string EndpointRejected = "ENDPOINT_REJECTED";
    internal const string DnsResolutionFailed = "DNS_RESOLUTION_FAILED";
    internal const string Timeout = "TIMEOUT";
    internal const string RequestCancelled = "REQUEST_CANCELLED";
    internal const string NetworkError = "NETWORK_ERROR";
    internal const string RedirectRejected = "REDIRECT_REJECTED";
    internal const string ProviderUnauthorized = "PROVIDER_UNAUTHORIZED";
    internal const string ProviderRateLimited = "PROVIDER_RATE_LIMITED";
    internal const string ProviderHttpError = "PROVIDER_HTTP_ERROR";
    internal const string ResponseTooLarge = "RESPONSE_TOO_LARGE";
    internal const string InvalidResponse = "INVALID_RESPONSE";
    internal const string ResponseTruncated = "RESPONSE_TRUNCATED";
    internal const string ToolCallsRejected = "TOOL_CALLS_REJECTED";
    internal const string SecretLeakDetected = "SECRET_LEAK_DETECTED";

    internal static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal)
    {
        ConfigurationInvalid,
        UnsupportedProvider,
        InvalidModel,
        InvalidInput,
        RequestTooLarge,
        CredentialMissing,
        CredentialInvalid,
        EndpointRejected,
        DnsResolutionFailed,
        Timeout,
        RequestCancelled,
        NetworkError,
        RedirectRejected,
        ProviderUnauthorized,
        ProviderRateLimited,
        ProviderHttpError,
        ResponseTooLarge,
        InvalidResponse,
        ResponseTruncated,
        ToolCallsRejected,
        SecretLeakDetected
    };

    internal static bool IsAllowlisted(string? code) =>
        code is not null && All.Contains(code);
}

internal enum AiCompletionMessageRole
{
    System,
    User,
    Assistant
}

internal sealed record AiCompletionMessage(
    AiCompletionMessageRole Role,
    string Content);

internal sealed record AiCompletionRequest(
    IReadOnlyList<AiCompletionMessage> Messages,
    int? MaxTokens = null,
    double? Temperature = null)
{
    public override string ToString() =>
        $"AiCompletionRequest {{ MessageCount = {Messages?.Count ?? 0}, MaxTokens = {MaxTokens}, Temperature = {Temperature} }}";
}

internal sealed record AiCompletionResult(
    bool Success,
    string? Content,
    string? FailureCode,
    long? LatencyMs)
{
    internal static AiCompletionResult Succeeded(string content, long? latencyMs = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(content);
        return new AiCompletionResult(true, content, null, latencyMs);
    }

    internal static AiCompletionResult Failed(string failureCode, long? latencyMs = null)
    {
        var safeCode = AiCompletionFailureCodes.IsAllowlisted(failureCode)
            ? failureCode
            : AiCompletionFailureCodes.InvalidResponse;
        return new AiCompletionResult(false, null, safeCode, latencyMs);
    }

    public override string ToString() =>
        Success
            ? $"AiCompletionResult {{ Success = True, ContentLength = {Content?.Length ?? 0}, LatencyMs = {LatencyMs} }}"
            : $"AiCompletionResult {{ Success = False, FailureCode = {FailureCode}, LatencyMs = {LatencyMs} }}";
}

internal sealed class AiCompletionGatewayOptions
{
    internal const int DefaultMaxMessageCount = 32;
    internal const int DefaultMaxMessageBytes = 32 * 1024;
    internal const int DefaultMaxTotalInputBytes = 64 * 1024;
    internal const int DefaultMaxRequestBytes = 96 * 1024;
    internal const int DefaultMaxResponseBytes = 64 * 1024;
    internal const int DefaultMaxModelLength = 128;
    internal const int DefaultMaxCredentialLength = 4096;
    internal const int DefaultMaxCompletionTokens = 4096;
    internal static readonly TimeSpan DefaultRequestTimeout = TimeSpan.FromSeconds(30);
    internal static readonly TimeSpan MaxAllowedTimeout = TimeSpan.FromSeconds(60);
    internal static readonly TimeSpan DefaultConnectTimeout = TimeSpan.FromSeconds(10);

    internal static AiCompletionGatewayOptions Default { get; } = new();

    internal TimeSpan RequestTimeout { get; }
    internal int MaxMessageCount { get; }
    internal int MaxMessageBytes { get; }
    internal int MaxTotalInputBytes { get; }
    internal int MaxRequestBytes { get; }
    internal int MaxResponseBytes { get; }
    internal int MaxCompletionTokens { get; }

    internal AiCompletionGatewayOptions(
        TimeSpan? requestTimeout = null,
        int maxMessageCount = DefaultMaxMessageCount,
        int maxMessageBytes = DefaultMaxMessageBytes,
        int maxTotalInputBytes = DefaultMaxTotalInputBytes,
        int maxRequestBytes = DefaultMaxRequestBytes,
        int maxResponseBytes = DefaultMaxResponseBytes,
        int maxCompletionTokens = DefaultMaxCompletionTokens)
    {
        var timeout = requestTimeout ?? DefaultRequestTimeout;
        if (timeout <= TimeSpan.Zero || timeout > MaxAllowedTimeout)
        {
            throw new ArgumentOutOfRangeException(nameof(requestTimeout));
        }

        if (maxMessageCount is <= 0 or > DefaultMaxMessageCount)
        {
            throw new ArgumentOutOfRangeException(nameof(maxMessageCount));
        }

        if (maxMessageBytes is <= 0 or > DefaultMaxMessageBytes)
        {
            throw new ArgumentOutOfRangeException(nameof(maxMessageBytes));
        }

        if (maxTotalInputBytes is <= 0 or > DefaultMaxTotalInputBytes)
        {
            throw new ArgumentOutOfRangeException(nameof(maxTotalInputBytes));
        }

        if (maxRequestBytes is <= 0 or > DefaultMaxRequestBytes)
        {
            throw new ArgumentOutOfRangeException(nameof(maxRequestBytes));
        }

        if (maxResponseBytes is <= 0 or > DefaultMaxResponseBytes)
        {
            throw new ArgumentOutOfRangeException(nameof(maxResponseBytes));
        }

        if (maxCompletionTokens is <= 0 or > DefaultMaxCompletionTokens)
        {
            throw new ArgumentOutOfRangeException(nameof(maxCompletionTokens));
        }

        RequestTimeout = timeout;
        MaxMessageCount = maxMessageCount;
        MaxMessageBytes = maxMessageBytes;
        MaxTotalInputBytes = maxTotalInputBytes;
        MaxRequestBytes = maxRequestBytes;
        MaxResponseBytes = maxResponseBytes;
        MaxCompletionTokens = maxCompletionTokens;
    }
}

internal interface IAiCompletionGateway
{
    Task<AiCompletionResult> CompleteAsync(
        RoomAiConfiguration configuration,
        string credential,
        AiCompletionRequest request,
        CancellationToken cancellationToken);
}
