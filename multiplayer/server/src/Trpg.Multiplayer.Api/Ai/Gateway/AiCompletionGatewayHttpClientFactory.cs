using System.Net;
using System.Net.Http.Headers;

namespace Trpg.Multiplayer.Api.Ai.Gateway;

/// <summary>
/// Isolated named-client configuration helpers for <see cref="AiCompletionGateway"/>.
/// Intentionally NOT wired into DI in Phase 3C: final integration must add secure DI
/// registration and connection-time endpoint protection (for example, validating resolved
/// IP addresses inside <see cref="SocketsHttpHandler.ConnectCallback"/> to close DNS
/// rebinding TOCTOU windows that pre-request <see cref="IAiEndpointPolicy"/> checks alone
/// do not prevent) before exposing the gateway at runtime.
/// </summary>
internal static class AiCompletionGatewayHttpClientFactory
{
    internal const string HttpClientName = "ai-completion-gateway";

    internal static SocketsHttpHandler CreatePrimaryHandler(TimeSpan? connectTimeout = null)
    {
        var effectiveConnectTimeout = connectTimeout ?? AiCompletionGatewayOptions.DefaultConnectTimeout;
        if (effectiveConnectTimeout <= TimeSpan.Zero
            || effectiveConnectTimeout > AiCompletionGatewayOptions.MaxAllowedTimeout)
        {
            throw new ArgumentOutOfRangeException(nameof(connectTimeout));
        }

        return new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false,
            Proxy = null,
            UseCookies = false,
            PreAuthenticate = false,
            Credentials = null,
            DefaultProxyCredentials = null,
            AutomaticDecompression = DecompressionMethods.None,
            ConnectTimeout = effectiveConnectTimeout
        };
    }

    internal static void ConfigureHttpClient(HttpClient client, AiCompletionGatewayOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(client);

        var effectiveOptions = options ?? AiCompletionGatewayOptions.Default;
        client.Timeout = effectiveOptions.RequestTimeout;
        client.MaxResponseContentBufferSize = effectiveOptions.MaxResponseBytes;
        client.DefaultRequestHeaders.Clear();
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
    }
}
