using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Sockets;
using Trpg.Multiplayer.Api.Ai.Gateway;

namespace Trpg.Multiplayer.Api.Ai.Transport;

internal interface ISecureSocketDialer
{
    ValueTask<Stream> ConnectAsync(IPEndPoint remoteEndPoint, CancellationToken cancellationToken);
}

internal sealed class DefaultSecureSocketDialer : ISecureSocketDialer
{
    private readonly Func<AddressFamily, Socket> _socketFactory;
    private readonly Func<Socket, IPEndPoint, CancellationToken, ValueTask> _connectAsync;

    internal static DefaultSecureSocketDialer Instance { get; } = new();

    private DefaultSecureSocketDialer()
        : this(CreateDefaultSocket, ConnectDefaultSocketAsync)
    {
    }

    internal DefaultSecureSocketDialer(
        Func<AddressFamily, Socket>? socketFactory,
        Func<Socket, IPEndPoint, CancellationToken, ValueTask>? connectAsync)
    {
        _socketFactory = socketFactory ?? CreateDefaultSocket;
        _connectAsync = connectAsync ?? ConnectDefaultSocketAsync;
    }

    public async ValueTask<Stream> ConnectAsync(
        IPEndPoint remoteEndPoint,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(remoteEndPoint);
        cancellationToken.ThrowIfCancellationRequested();

        if (!AiEndpointAddressPolicy.IsAllowedPublicAddress(remoteEndPoint.Address))
        {
            throw AiTransportPolicyException.EndpointRejected();
        }

        var socket = _socketFactory(remoteEndPoint.AddressFamily);
        try
        {
            await _connectAsync(socket, remoteEndPoint, cancellationToken).ConfigureAwait(false);
            if (cancellationToken.IsCancellationRequested)
            {
                socket.Dispose();
                cancellationToken.ThrowIfCancellationRequested();
            }

            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private static Socket CreateDefaultSocket(AddressFamily addressFamily) =>
        new(addressFamily, SocketType.Stream, ProtocolType.Tcp)
        {
            NoDelay = true
        };

    private static ValueTask ConnectDefaultSocketAsync(
        Socket socket,
        IPEndPoint remoteEndPoint,
        CancellationToken cancellationToken) =>
        socket.ConnectAsync(remoteEndPoint, cancellationToken);
}

internal sealed class AiTransportPolicyException : HttpRequestException
{
    internal string FailureCode { get; }

    private AiTransportPolicyException(string failureCode, string message)
        : base(message)
    {
        FailureCode = failureCode;
    }

    internal static AiTransportPolicyException EndpointRejected() =>
        new(AiCompletionFailureCodes.EndpointRejected, "AI transport endpoint rejected.");

    internal static AiTransportPolicyException DnsResolutionFailed() =>
        new(AiCompletionFailureCodes.DnsResolutionFailed, "AI transport DNS resolution failed.");

    internal static bool TryFind(Exception? exception, [NotNullWhen(true)] out AiTransportPolicyException? policyException)
    {
        var current = exception;
        for (var depth = 0; depth < 8 && current is not null; depth++)
        {
            if (current is AiTransportPolicyException found)
            {
                policyException = found;
                return true;
            }

            current = current.InnerException;
        }

        policyException = null;
        return false;
    }
}

internal sealed class SecureAiTransportConnector
{
    private readonly IHostAddressResolver _addressResolver;
    private readonly ISecureSocketDialer _socketDialer;
    private readonly TimeSpan _connectTimeout;

    internal SecureAiTransportConnector(
        IHostAddressResolver addressResolver,
        ISecureSocketDialer? socketDialer = null,
        TimeSpan? connectTimeout = null)
    {
        ArgumentNullException.ThrowIfNull(addressResolver);

        var effectiveTimeout = connectTimeout ?? AiCompletionGatewayOptions.DefaultConnectTimeout;
        if (effectiveTimeout <= TimeSpan.Zero || effectiveTimeout > AiCompletionGatewayOptions.MaxAllowedTimeout)
        {
            throw new ArgumentOutOfRangeException(nameof(connectTimeout));
        }

        _addressResolver = addressResolver;
        _socketDialer = socketDialer ?? DefaultSecureSocketDialer.Instance;
        _connectTimeout = effectiveTimeout;
    }

    internal ValueTask<Stream> ConnectAsync(
        SocketsHttpConnectionContext context,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        return ConnectCoreAsync(context.DnsEndPoint, context.InitialRequestMessage, cancellationToken);
    }

    internal async ValueTask<Stream> ConnectCoreAsync(
        DnsEndPoint? dnsEndPoint,
        HttpRequestMessage? initialRequestMessage,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (dnsEndPoint is null || initialRequestMessage is null)
        {
            throw AiTransportPolicyException.EndpointRejected();
        }

        var requestUri = initialRequestMessage.RequestUri;
        if (requestUri is null
            || !AiEndpointAddressPolicy.TryValidateRequestUri(requestUri, out var normalizedRequestHost)
            || !AiEndpointAddressPolicy.ValidateRequestHostHeader(initialRequestMessage, requestUri, normalizedRequestHost))
        {
            throw AiTransportPolicyException.EndpointRejected();
        }

        if (dnsEndPoint.Port is < 1 or > 65535
            || dnsEndPoint.Port != requestUri.Port
            || !AiEndpointAddressPolicy.TryNormalizeConnectHost(dnsEndPoint.Host, out var normalizedConnectHost)
            || !AiEndpointAddressPolicy.HostsMatch(normalizedRequestHost, normalizedConnectHost))
        {
            throw AiTransportPolicyException.EndpointRejected();
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(_connectTimeout);
        var effectiveToken = timeoutCts.Token;

        var validatedAddresses = await ResolveValidatedAddressesAsync(normalizedConnectHost, effectiveToken)
            .ConfigureAwait(false);

        return await DialValidatedAddressesAsync(validatedAddresses, dnsEndPoint.Port, effectiveToken)
            .ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<IPAddress>> ResolveValidatedAddressesAsync(
        string normalizedHost,
        CancellationToken cancellationToken)
    {
        if (AiEndpointAddressPolicy.TryParseStrictIpLiteral(normalizedHost, out var literalAddress))
        {
            if (!AiEndpointAddressPolicy.IsAllowedPublicAddress(literalAddress) || literalAddress is null)
            {
                throw AiTransportPolicyException.EndpointRejected();
            }

            return [literalAddress];
        }

        IReadOnlyList<IPAddress>? resolvedAddresses;
        try
        {
            resolvedAddresses = await _addressResolver.ResolveAsync(normalizedHost, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (SocketException)
        {
            throw AiTransportPolicyException.DnsResolutionFailed();
        }
        catch (TimeoutException)
        {
            throw AiTransportPolicyException.DnsResolutionFailed();
        }

        if (resolvedAddresses is null || resolvedAddresses.Count == 0)
        {
            throw AiTransportPolicyException.DnsResolutionFailed();
        }

        if (!AiEndpointAddressPolicy.AreAllAllowedPublicAddresses(resolvedAddresses))
        {
            throw AiTransportPolicyException.EndpointRejected();
        }

        var uniqueAddresses = new List<IPAddress>(resolvedAddresses.Count);
        var seen = new HashSet<IPAddress>();
        foreach (var address in resolvedAddresses)
        {
            if (seen.Add(address))
            {
                uniqueAddresses.Add(address);
            }
        }

        return uniqueAddresses;
    }

    private async Task<Stream> DialValidatedAddressesAsync(
        IReadOnlyList<IPAddress> validatedAddresses,
        int port,
        CancellationToken cancellationToken)
    {
        for (var i = 0; i < validatedAddresses.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var remoteEndPoint = new IPEndPoint(validatedAddresses[i], port);
            try
            {
                var stream = await _socketDialer.ConnectAsync(remoteEndPoint, cancellationToken)
                    .ConfigureAwait(false);
                if (cancellationToken.IsCancellationRequested)
                {
                    await stream.DisposeAsync().ConfigureAwait(false);
                    cancellationToken.ThrowIfCancellationRequested();
                }

                return stream;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (AiTransportPolicyException)
            {
                throw;
            }
            catch (SocketException)
            {
                if (i == validatedAddresses.Count - 1)
                {
                    throw new HttpRequestException("AI transport connection failed.");
                }
            }
            catch (IOException)
            {
                if (i == validatedAddresses.Count - 1)
                {
                    throw new HttpRequestException("AI transport connection failed.");
                }
            }
            catch (HttpRequestException)
            {
                if (i == validatedAddresses.Count - 1)
                {
                    throw new HttpRequestException("AI transport connection failed.");
                }
            }
        }

        throw new HttpRequestException("AI transport connection failed.");
    }
}
