using System.Net.Http.Headers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Trpg.Multiplayer.Api.Ai.Gateway;

namespace Trpg.Multiplayer.Api.Ai.Transport;

internal static class SecureAiTransportServiceCollectionExtensions
{
    internal static IServiceCollection AddSecureAiTransport(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services
            .AddHttpClient(AiConnectionTester.HttpClientName, client =>
            {
                client.Timeout = AiConnectionTester.ConnectionTimeout;
                client.MaxResponseContentBufferSize = AiConnectionTester.MaxResponseBytes;
                client.DefaultRequestHeaders.Clear();
                client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            })
            .ConfigurePrimaryHttpMessageHandler(serviceProvider =>
                AiCompletionGatewayHttpClientFactory.CreatePrimaryHandler(
                    serviceProvider.GetRequiredService<IHostAddressResolver>(),
                    AiConnectionTester.ConnectionTimeout,
                    serviceProvider.GetService<ISecureSocketDialer>()))
            .RemoveAllLoggers();

        services
            .AddHttpClient(AiCompletionGateway.HttpClientName, (serviceProvider, client) =>
            {
                var options = serviceProvider.GetService<AiCompletionGatewayOptions>()
                    ?? AiCompletionGatewayOptions.Default;
                AiCompletionGatewayHttpClientFactory.ConfigureHttpClient(client, options);
            })
            .ConfigurePrimaryHttpMessageHandler(serviceProvider =>
                AiCompletionGatewayHttpClientFactory.CreatePrimaryHandler(
                    serviceProvider.GetRequiredService<IHostAddressResolver>(),
                    AiCompletionGatewayOptions.DefaultConnectTimeout,
                    serviceProvider.GetService<ISecureSocketDialer>()))
            .RemoveAllLoggers();

        services.AddSingleton<IAiCompletionGateway>(serviceProvider => new AiCompletionGateway(
            serviceProvider.GetRequiredService<IHttpClientFactory>(),
            serviceProvider.GetRequiredService<IAiEndpointPolicy>(),
            serviceProvider.GetService<AiCompletionGatewayOptions>() ?? AiCompletionGatewayOptions.Default,
            serviceProvider.GetService<ILogger<AiCompletionGateway>>()));

        return services;
    }
}
