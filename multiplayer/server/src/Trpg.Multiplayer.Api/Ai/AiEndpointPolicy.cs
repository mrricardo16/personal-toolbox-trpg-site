using System.Net;
using System.Net.Sockets;
using Trpg.Multiplayer.Api.Ai.Transport;

namespace Trpg.Multiplayer.Api.Ai;

public sealed class DnsHostAddressResolver : IHostAddressResolver
{
    public async Task<IReadOnlyList<IPAddress>> ResolveAsync(
        string host,
        CancellationToken cancellationToken)
    {
        return await Dns.GetHostAddressesAsync(host, cancellationToken);
    }
}

public sealed class AiEndpointPolicy(IHostAddressResolver addressResolver) : IAiEndpointPolicy
{
    public async Task<AiEndpointPolicyResult> ValidateAsync(
        string endpoint,
        CancellationToken cancellationToken)
    {
        if (!AiEndpointAddressPolicy.TryValidateEndpointUri(endpoint, out var uri, out var host))
        {
            return AiEndpointPolicyResult.Rejected(AiConnectionTestCodes.EndpointRejected);
        }

        if (AiEndpointAddressPolicy.TryParseStrictIpLiteral(host, out var literalAddress))
        {
            return AiEndpointAddressPolicy.IsAllowedPublicAddress(literalAddress)
                ? AiEndpointPolicyResult.Allowed(uri)
                : AiEndpointPolicyResult.Rejected(AiConnectionTestCodes.EndpointRejected);
        }

        IReadOnlyList<IPAddress>? resolvedAddresses;
        try
        {
            resolvedAddresses = await addressResolver.ResolveAsync(host, cancellationToken);
        }
        catch (SocketException)
        {
            return AiEndpointPolicyResult.Rejected(AiConnectionTestCodes.DnsResolutionFailed);
        }
        catch (TimeoutException)
        {
            return AiEndpointPolicyResult.Rejected(AiConnectionTestCodes.DnsResolutionFailed);
        }

        if (resolvedAddresses is null || resolvedAddresses.Count == 0)
        {
            return AiEndpointPolicyResult.Rejected(AiConnectionTestCodes.DnsResolutionFailed);
        }

        if (!AiEndpointAddressPolicy.AreAllAllowedPublicAddresses(resolvedAddresses))
        {
            return AiEndpointPolicyResult.Rejected(AiConnectionTestCodes.EndpointRejected);
        }

        return AiEndpointPolicyResult.Allowed(uri);
    }
}
