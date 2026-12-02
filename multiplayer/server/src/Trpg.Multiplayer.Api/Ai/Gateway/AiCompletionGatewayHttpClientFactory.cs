using System.Net;
using System.Net.Http.Headers;
using Trpg.Multiplayer.Api.Ai.Transport;

namespace Trpg.Multiplayer.Api.Ai.Gateway;

/// <summary>
/// Hardened named-client configuration helpers for outbound AI HTTP clients.
/// Enforces connection-time HTTPS, host/port binding, and single-resolution public IP
/// pinning via <see cref="SocketsHttpHandler.ConnectCallback"/> while preserving default
/// TLS SNI and certificate hostname verification.
/// </summary>
internal static class AiCompletionGatewayHttpClientFactory
{
    internal const string HttpClientName = "ai-completion-gateway";
    internal static readonly TimeSpan DefaultPooledConnectionLifetime = TimeSpan.FromMinutes(2);

    internal static SocketsHttpHandler CreatePrimaryHandler(TimeSpan? connectTimeout = null) =>
        CreatePrimaryHandler(new DnsHostAddressResolver(), connectTimeout, socketDialer: null);

    internal static SocketsHttpHandler CreatePrimaryHandler(
        IHostAddressResolver addressResolver,
        TimeSpan? connectTimeout = null,
        ISecureSocketDialer? socketDialer = null)
    {
        ArgumentNullException.ThrowIfNull(addressResolver);

        var effectiveConnectTimeout = connectTimeout ?? AiCompletionGatewayOptions.DefaultConnectTimeout;
        if (effectiveConnectTimeout <= TimeSpan.Zero
            || effectiveConnectTimeout > AiCompletionGatewayOptions.MaxAllowedTimeout)
        {
            throw new ArgumentOutOfRangeException(nameof(connectTimeout));
        }

        var connector = new SecureAiTransportConnector(
            addressResolver,
            socketDialer,
            effectiveConnectTimeout);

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
            ConnectTimeout = effectiveConnectTimeout,
            PooledConnectionLifetime = DefaultPooledConnectionLifetime,
            ConnectCallback = connector.ConnectAsync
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
