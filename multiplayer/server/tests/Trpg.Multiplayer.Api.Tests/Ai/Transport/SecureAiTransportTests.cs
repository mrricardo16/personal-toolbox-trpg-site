using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Trpg.Multiplayer.Api.Ai;
using Trpg.Multiplayer.Api.Ai.Gateway;
using Trpg.Multiplayer.Api.Ai.Transport;
using Trpg.Multiplayer.Api.Rooms;
using Xunit;

namespace Trpg.Multiplayer.Api.Tests.Ai.Transport;

public sealed class SecureAiTransportTests
{
    private const string TestSecret = "TEST-ONLY-TRANSPORT-SECRET-987654";
    private const string PublicEndpoint = "https://api.example.test/v1/chat/completions";

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("10.0.0.5")]
    [InlineData("169.254.169.254")]
    [InlineData("100.64.0.1")]
    [InlineData("::1")]
    [InlineData("::ffff:127.0.0.1")]
    [InlineData("::ffff:93.184.216.34")]
    [InlineData("fe80::1")]
    [InlineData("fd00::1")]
    [InlineData("2001:db8::1")]
    [InlineData("2002:5db8:d822::1")]
    public async Task GatewayWithSecureTransport_BlocksDnsRebindingToPrivateOrSpecialIpBeforeDialing(string reboundIpText)
    {
        var resolver = new SequencedHostAddressResolver(
            [IPAddress.Parse("93.184.216.34")],
            [IPAddress.Parse(reboundIpText)]);
        var dialer = new RecordingSocketDialer((_, _) => throw new InvalidOperationException("Dialer must not be invoked."));
        var loggerProvider = new RecordingLoggerProvider();

        using var provider = BuildTransportServiceProvider(resolver, dialer, loggerProvider);
        var gateway = provider.GetRequiredService<IAiCompletionGateway>();

        var result = await gateway.CompleteAsync(
            new RoomAiConfiguration(RoomAiProviders.DeepSeek, PublicEndpoint, "deepseek-chat", true),
            TestSecret,
            new AiCompletionRequest([new AiCompletionMessage(AiCompletionMessageRole.User, "Describe the harbor.")]),
            CancellationToken.None);

        Assert.False(result.Success);
        Assert.Null(result.Content);
        Assert.Equal(AiCompletionFailureCodes.EndpointRejected, result.FailureCode);
        Assert.Equal(2, resolver.CallCount);
        Assert.Empty(dialer.DialedEndPoints);
        AssertNoSecretOrUrlLogged(loggerProvider, TestSecret, PublicEndpoint, "api.example.test");
    }

    [Fact]
    public async Task GatewayWithSecureTransport_BlocksMixedPublicAndPrivateDnsRebindBeforeDialing()
    {
        var resolver = new SequencedHostAddressResolver(
            [IPAddress.Parse("93.184.216.34")],
            [IPAddress.Parse("93.184.216.34"), IPAddress.Parse("169.254.169.254")]);
        var dialer = new RecordingSocketDialer((_, _) => throw new InvalidOperationException("Dialer must not be invoked."));

        using var provider = BuildTransportServiceProvider(resolver, dialer);
        var gateway = provider.GetRequiredService<IAiCompletionGateway>();

        var result = await gateway.CompleteAsync(
            new RoomAiConfiguration(RoomAiProviders.OpenAiCompatible, PublicEndpoint, "gpt-4o-mini", true),
            TestSecret,
            new AiCompletionRequest([new AiCompletionMessage(AiCompletionMessageRole.User, "Describe the fog.")]),
            CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(AiCompletionFailureCodes.EndpointRejected, result.FailureCode);
        Assert.Equal(2, resolver.CallCount);
        Assert.Empty(dialer.DialedEndPoints);
    }

    [Fact]
    public async Task GatewayWithSecureTransport_BlocksEmptyDnsAtConnectTimeBeforeDialing()
    {
        var resolver = new SequencedHostAddressResolver(
            [IPAddress.Parse("93.184.216.34")],
            []);
        var dialer = new RecordingSocketDialer((_, _) => throw new InvalidOperationException("Dialer must not be invoked."));

        using var provider = BuildTransportServiceProvider(resolver, dialer);
        var gateway = provider.GetRequiredService<IAiCompletionGateway>();

        var result = await gateway.CompleteAsync(
            new RoomAiConfiguration(RoomAiProviders.DeepSeek, PublicEndpoint, "deepseek-chat", true),
            TestSecret,
            new AiCompletionRequest([new AiCompletionMessage(AiCompletionMessageRole.User, "Describe the hall.")]),
            CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(AiCompletionFailureCodes.DnsResolutionFailed, result.FailureCode);
        Assert.Equal(2, resolver.CallCount);
        Assert.Empty(dialer.DialedEndPoints);
    }

    [Fact]
    public async Task ConnectionTesterWithSecureTransport_BlocksDnsRebindingWithoutDialingOrLeakingSecret()
    {
        var resolver = new SequencedHostAddressResolver(
            [IPAddress.Parse("93.184.216.34")],
            [IPAddress.Parse("127.0.0.1")]);
        var dialer = new RecordingSocketDialer((_, _) => throw new InvalidOperationException("Dialer must not be invoked."));
        var loggerProvider = new RecordingLoggerProvider();

        using var provider = BuildTransportServiceProvider(resolver, dialer, loggerProvider);
        var tester = provider.GetRequiredService<IAiConnectionTester>();

        var result = await tester.TestAsync(
            new RoomAiConfiguration(RoomAiProviders.DeepSeek, PublicEndpoint, "deepseek-chat", true),
            TestSecret,
            CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(AiConnectionTestCodes.NetworkError, result.Code);
        Assert.Equal(2, resolver.CallCount);
        Assert.Empty(dialer.DialedEndPoints);
        Assert.DoesNotContain(TestSecret, JsonSerializer.Serialize(result), StringComparison.Ordinal);
        AssertNoSecretOrUrlLogged(loggerProvider, TestSecret, PublicEndpoint, "api.example.test");
    }

    [Theory]
    [InlineData("https://api.example.test/v1/chat/completions", "93.184.216.34", 443)]
    [InlineData("https://api.example.test:8443/v1/chat/completions", "2606:4700:4700::1111", 8443)]
    public async Task SocketsHttpHandler_ResolvesOnceAndPinsValidatedPublicIpv4OrIpv6Literal(
        string endpoint,
        string resolvedIpText,
        int expectedPort)
    {
        var expectedIp = IPAddress.Parse(resolvedIpText);
        var resolver = new SequencedHostAddressResolver([expectedIp]);
        var dialer = new RecordingSocketDialer((_, _) => ValueTask.FromException<Stream>(new DialSentinelException()));

        using var handler = AiCompletionGatewayHttpClientFactory.CreatePrimaryHandler(
            resolver,
            TimeSpan.FromSeconds(5),
            dialer);
        using var client = new HttpClient(handler, disposeHandler: false);
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => client.SendAsync(request, CancellationToken.None));

        Assert.NotNull(ex);
        Assert.Equal(1, resolver.CallCount);
        var dialed = Assert.Single(dialer.DialedEndPoints);
        Assert.Equal(expectedIp, dialed.Address);
        Assert.Equal(expectedPort, dialed.Port);
    }

    [Fact]
    public async Task SocketsHttpHandler_RejectsHttpDowngradeUserInfoAndCrossHostHeaderBeforeDnsOrDial()
    {
        var resolver = new SequencedHostAddressResolver([IPAddress.Parse("93.184.216.34")]);
        var dialer = new RecordingSocketDialer((_, _) => throw new InvalidOperationException("Dialer must not be invoked."));

        using var handler = AiCompletionGatewayHttpClientFactory.CreatePrimaryHandler(
            resolver,
            TimeSpan.FromSeconds(5),
            dialer);
        using var client = new HttpClient(handler, disposeHandler: false);

        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, "http://api.example.test/v1/chat/completions");
        var httpEx = await Assert.ThrowsAsync<HttpRequestException>(() => client.SendAsync(httpRequest, CancellationToken.None));
        Assert.True(AiTransportPolicyException.TryFind(httpEx, out var httpPolicyEx));
        Assert.NotNull(httpPolicyEx);
        Assert.Equal(AiCompletionFailureCodes.EndpointRejected, httpPolicyEx.FailureCode);

        using var userInfoRequest = new HttpRequestMessage(HttpMethod.Post, "https://user:pass@api.example.test/v1/chat/completions");
        var userInfoEx = await Assert.ThrowsAsync<HttpRequestException>(() => client.SendAsync(userInfoRequest, CancellationToken.None));
        Assert.True(AiTransportPolicyException.TryFind(userInfoEx, out var userInfoPolicyEx));
        Assert.NotNull(userInfoPolicyEx);
        Assert.Equal(AiCompletionFailureCodes.EndpointRejected, userInfoPolicyEx.FailureCode);

        using var crossHostRequest = new HttpRequestMessage(HttpMethod.Post, PublicEndpoint);
        crossHostRequest.Headers.Host = "evil.example.test";
        var crossHostEx = await Assert.ThrowsAsync<HttpRequestException>(() => client.SendAsync(crossHostRequest, CancellationToken.None));
        Assert.True(AiTransportPolicyException.TryFind(crossHostEx, out var crossHostPolicyEx));
        Assert.NotNull(crossHostPolicyEx);
        Assert.Equal(AiCompletionFailureCodes.EndpointRejected, crossHostPolicyEx.FailureCode);

        using var crossPortRequest = new HttpRequestMessage(HttpMethod.Post, PublicEndpoint);
        crossPortRequest.Headers.Host = "api.example.test:8443";
        var crossPortEx = await Assert.ThrowsAsync<HttpRequestException>(() => client.SendAsync(crossPortRequest, CancellationToken.None));
        Assert.True(AiTransportPolicyException.TryFind(crossPortEx, out var crossPortPolicyEx));
        Assert.NotNull(crossPortPolicyEx);
        Assert.Equal(AiCompletionFailureCodes.EndpointRejected, crossPortPolicyEx.FailureCode);

        Assert.Equal(0, resolver.CallCount);
        Assert.Empty(dialer.DialedEndPoints);
    }

    [Fact]
    public async Task Connector_EnforcesHostPortBindingSingleResolutionFailoverAndLiteralIps()
    {
        var ip1 = IPAddress.Parse("93.184.216.34");
        var ip2 = IPAddress.Parse("2606:4700:4700::1111");
        var resolver = new SequencedHostAddressResolver([ip1, ip2]);
        var returnedStream = new TrackingDisposableStream();
        var attempt = 0;
        var dialer = new RecordingSocketDialer((_, _) =>
        {
            attempt++;
            if (attempt == 1)
            {
                return ValueTask.FromException<Stream>(new SocketException((int)SocketError.ConnectionRefused));
            }

            return ValueTask.FromResult<Stream>(returnedStream);
        });

        var connector = new SecureAiTransportConnector(resolver, dialer, TimeSpan.FromSeconds(5));

        using var validRequest = new HttpRequestMessage(HttpMethod.Post, "https://api.example.test:8443/v1/chat/completions");
        await using var stream = await connector.ConnectCoreAsync(
            new DnsEndPoint("api.example.test", 8443),
            validRequest,
            CancellationToken.None);

        Assert.Same(returnedStream, stream);
        Assert.Equal(1, resolver.CallCount);
        Assert.Equal(2, dialer.DialedEndPoints.Count);
        Assert.Equal(new IPEndPoint(ip1, 8443), dialer.DialedEndPoints[0]);
        Assert.Equal(new IPEndPoint(ip2, 8443), dialer.DialedEndPoints[1]);

        // Mismatched host binding rejected without DNS or dial.
        await Assert.ThrowsAsync<AiTransportPolicyException>(() =>
            connector.ConnectCoreAsync(
                new DnsEndPoint("other.example.test", 8443),
                validRequest,
                CancellationToken.None).AsTask());

        // Mismatched port binding rejected without DNS or dial.
        await Assert.ThrowsAsync<AiTransportPolicyException>(() =>
            connector.ConnectCoreAsync(
                new DnsEndPoint("api.example.test", 443),
                validRequest,
                CancellationToken.None).AsTask());

        // Null initial request message rejected without DNS or dial.
        await Assert.ThrowsAsync<AiTransportPolicyException>(() =>
            connector.ConnectCoreAsync(
                new DnsEndPoint("api.example.test", 8443),
                null,
                CancellationToken.None).AsTask());

        Assert.Equal(1, resolver.CallCount);
        Assert.Equal(2, dialer.DialedEndPoints.Count);

        // Direct public IPv6 literal does not call DNS and pins the literal IPv6 endpoint.
        var literalStream = new TrackingDisposableStream();
        var literalDialer = new RecordingSocketDialer((_, _) => ValueTask.FromResult<Stream>(literalStream));
        var literalConnector = new SecureAiTransportConnector(resolver, literalDialer, TimeSpan.FromSeconds(5));
        using var literalV6Request = new HttpRequestMessage(HttpMethod.Post, "https://[2606:4700:4700::1111]:8443/v1");

        await using var connectedLiteral = await literalConnector.ConnectCoreAsync(
            new DnsEndPoint("[2606:4700:4700::1111]", 8443),
            literalV6Request,
            CancellationToken.None);

        Assert.Same(literalStream, connectedLiteral);
        Assert.Equal(1, resolver.CallCount);
        var dialedLiteral = Assert.Single(literalDialer.DialedEndPoints);
        Assert.Equal(ip2, dialedLiteral.Address);
        Assert.Equal(8443, dialedLiteral.Port);
    }

    [Fact]
    public async Task Connector_RespectsCancellationTimeoutAndDisposesStreamOnPostConnectCancellationRace()
    {
        var ip = IPAddress.Parse("93.184.216.34");
        var resolver = new SequencedHostAddressResolver([ip], [ip], [ip]);

        // 1. Pre-canceled token aborts before DNS or dial.
        using var preCancelled = new CancellationTokenSource();
        preCancelled.Cancel();
        var neverDialer = new RecordingSocketDialer((_, _) => throw new InvalidOperationException("Must not dial."));
        var preCancelConnector = new SecureAiTransportConnector(resolver, neverDialer, TimeSpan.FromSeconds(5));
        using var request = new HttpRequestMessage(HttpMethod.Post, PublicEndpoint);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            preCancelConnector.ConnectCoreAsync(
                new DnsEndPoint("api.example.test", 443),
                request,
                preCancelled.Token).AsTask());
        Assert.Equal(0, resolver.CallCount);
        Assert.Empty(neverDialer.DialedEndPoints);

        // 2. Bounded connect timeout cancels slow dial.
        var slowDialer = new RecordingSocketDialer(async (_, ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(5), ct);
            return new TrackingDisposableStream();
        });
        var timeoutConnector = new SecureAiTransportConnector(resolver, slowDialer, TimeSpan.FromMilliseconds(50));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            timeoutConnector.ConnectCoreAsync(
                new DnsEndPoint("api.example.test", 443),
                request,
                CancellationToken.None).AsTask());
        Assert.Equal(1, resolver.CallCount);
        Assert.Single(slowDialer.DialedEndPoints);

        // 3. Cancellation triggered right as dial returns disposes the stream immediately.
        using var raceCts = new CancellationTokenSource();
        var raceStream = new TrackingDisposableStream();
        var raceDialer = new RecordingSocketDialer((_, _) =>
        {
            raceCts.Cancel();
            return ValueTask.FromResult<Stream>(raceStream);
        });
        var raceConnector = new SecureAiTransportConnector(resolver, raceDialer, TimeSpan.FromSeconds(5));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            raceConnector.ConnectCoreAsync(
                new DnsEndPoint("api.example.test", 443),
                request,
                raceCts.Token).AsTask());

        Assert.True(raceStream.IsDisposed);
    }

    [Fact]
    public async Task DefaultSecureSocketDialer_DisposesSocketOnFailureAndCancellationAndRejectsNonPublicIp()
    {
        // 1. Non-public IP rejected before creating socket.
        var socketCreated = false;
        var guardDialer = new DefaultSecureSocketDialer(
            af =>
            {
                socketCreated = true;
                return new Socket(af, SocketType.Stream, ProtocolType.Tcp);
            },
            (_, _, _) => ValueTask.CompletedTask);

        await Assert.ThrowsAsync<AiTransportPolicyException>(() =>
            guardDialer.ConnectAsync(new IPEndPoint(IPAddress.Loopback, 443), CancellationToken.None).AsTask());
        Assert.False(socketCreated);

        // 2. SocketException during Socket.ConnectAsync disposes the created socket.
        Socket? failedSocket = null;
        var failingDialer = new DefaultSecureSocketDialer(
            af =>
            {
                failedSocket = new Socket(af, SocketType.Stream, ProtocolType.Tcp);
                return failedSocket;
            },
            (_, _, _) => ValueTask.FromException(new SocketException((int)SocketError.ConnectionRefused)));

        await Assert.ThrowsAsync<SocketException>(() =>
            failingDialer.ConnectAsync(new IPEndPoint(IPAddress.Parse("93.184.216.34"), 443), CancellationToken.None).AsTask());
        Assert.NotNull(failedSocket);
        Assert.True(failedSocket.SafeHandle.IsClosed);

        // 3. OperationCanceledException during Socket.ConnectAsync disposes the created socket.
        Socket? canceledSocket = null;
        var cancelingDialer = new DefaultSecureSocketDialer(
            af =>
            {
                canceledSocket = new Socket(af, SocketType.Stream, ProtocolType.Tcp);
                return canceledSocket;
            },
            (_, _, _) => ValueTask.FromCanceled(new CancellationToken(canceled: true)));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            cancelingDialer.ConnectAsync(new IPEndPoint(IPAddress.Parse("93.184.216.34"), 443), CancellationToken.None).AsTask());
        Assert.NotNull(canceledSocket);
        Assert.True(canceledSocket.SafeHandle.IsClosed);
    }

    [Fact]
    public void CreatePrimaryHandler_AttachesSecureConnectCallbackAndKeepsDefaultTlsValidation()
    {
        using var defaultHandler = AiCompletionGatewayHttpClientFactory.CreatePrimaryHandler();
        Assert.NotNull(defaultHandler.ConnectCallback);
        Assert.Null(defaultHandler.SslOptions.RemoteCertificateValidationCallback);
        Assert.False(defaultHandler.AllowAutoRedirect);
        Assert.False(defaultHandler.UseProxy);
        Assert.Null(defaultHandler.Proxy);
        Assert.False(defaultHandler.UseCookies);
        Assert.False(defaultHandler.PreAuthenticate);
        Assert.Null(defaultHandler.Credentials);
        Assert.Null(defaultHandler.DefaultProxyCredentials);
        Assert.Equal(DecompressionMethods.None, defaultHandler.AutomaticDecompression);
        Assert.True(defaultHandler.ConnectTimeout > TimeSpan.Zero);
        Assert.True(defaultHandler.ConnectTimeout <= AiCompletionGatewayOptions.MaxAllowedTimeout);
    }

    [Fact]
    public async Task AddSecureAiTransport_RegistersBothNamedClientsGatewayAndRemovesHttpClientLoggersWithoutDuplicatePolicy()
    {
        var resolver = new SequencedHostAddressResolver(
            [IPAddress.Parse("93.184.216.34")],
            [IPAddress.Parse("93.184.216.34")]);
        var dialer = new RecordingSocketDialer((_, _) => ValueTask.FromException<Stream>(new DialSentinelException()));
        var loggerProvider = new RecordingLoggerProvider();

        var services = new ServiceCollection();
        services.AddLogging(builder => builder.AddProvider(loggerProvider).SetMinimumLevel(LogLevel.Trace));
        services.AddSingleton<IHostAddressResolver>(resolver);
        services.AddSingleton<IAiEndpointPolicy, AiEndpointPolicy>();
        services.AddSingleton<IAiConnectionTester, AiConnectionTester>();
        services.AddSingleton<ISecureSocketDialer>(dialer);

        services.AddSecureAiTransport();

        // No duplicate policy or resolver registration added by AddSecureAiTransport.
        Assert.Single(services, d => d.ServiceType == typeof(IAiEndpointPolicy));
        Assert.Single(services, d => d.ServiceType == typeof(IHostAddressResolver));
        Assert.Single(services, d => d.ServiceType == typeof(IAiCompletionGateway));

        using var provider = services.BuildServiceProvider();
        var httpClientFactory = provider.GetRequiredService<IHttpClientFactory>();
        var gateway = provider.GetRequiredService<IAiCompletionGateway>();
        Assert.IsType<AiCompletionGateway>(gateway);

        using var testerClient = httpClientFactory.CreateClient(AiConnectionTester.HttpClientName);
        Assert.Equal(AiConnectionTester.ConnectionTimeout, testerClient.Timeout);
        Assert.Equal(AiConnectionTester.MaxResponseBytes, testerClient.MaxResponseContentBufferSize);
        Assert.Contains(testerClient.DefaultRequestHeaders.Accept, h => h.MediaType == "application/json");

        using var gatewayClient = httpClientFactory.CreateClient(AiCompletionGateway.HttpClientName);
        Assert.Equal(AiCompletionGatewayOptions.Default.RequestTimeout, gatewayClient.Timeout);
        Assert.Equal(AiCompletionGatewayOptions.Default.MaxResponseBytes, gatewayClient.MaxResponseContentBufferSize);
        Assert.Contains(gatewayClient.DefaultRequestHeaders.Accept, h => h.MediaType == "application/json");

        // Send through both named clients with bearer credentials and verify RemoveAllLoggers suppresses HttpClient URL/header logs.
        const string sensitivePath = "/v1/secret-path-marker/completions";
        var sensitiveUrl = $"https://api.example.test{sensitivePath}";

        using var testerRequest = new HttpRequestMessage(HttpMethod.Post, sensitiveUrl);
        testerRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", TestSecret);
        await Assert.ThrowsAsync<HttpRequestException>(() => testerClient.SendAsync(testerRequest, CancellationToken.None));

        using var gatewayRequest = new HttpRequestMessage(HttpMethod.Post, sensitiveUrl);
        gatewayRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", TestSecret);
        await Assert.ThrowsAsync<HttpRequestException>(() => gatewayClient.SendAsync(gatewayRequest, CancellationToken.None));

        Assert.Equal(2, resolver.CallCount);
        Assert.Equal(2, dialer.DialedEndPoints.Count);
        Assert.DoesNotContain(loggerProvider.Entries, e =>
            e.Category.StartsWith("System.Net.Http.HttpClient", StringComparison.Ordinal));
        AssertNoSecretOrUrlLogged(loggerProvider, TestSecret, sensitiveUrl, sensitivePath, "api.example.test");
    }

    private static ServiceProvider BuildTransportServiceProvider(
        IHostAddressResolver resolver,
        ISecureSocketDialer dialer,
        RecordingLoggerProvider? loggerProvider = null)
    {
        var services = new ServiceCollection();
        if (loggerProvider is not null)
        {
            services.AddLogging(builder => builder.AddProvider(loggerProvider).SetMinimumLevel(LogLevel.Trace));
        }

        services.AddSingleton(resolver);
        services.AddSingleton<IAiEndpointPolicy, AiEndpointPolicy>();
        services.AddSingleton<IAiConnectionTester, AiConnectionTester>();
        services.AddSingleton(dialer);
        services.AddSecureAiTransport();
        return services.BuildServiceProvider();
    }

    private static void AssertNoSecretOrUrlLogged(
        RecordingLoggerProvider loggerProvider,
        params string[] forbiddenTokens)
    {
        foreach (var entry in loggerProvider.Entries)
        {
            Assert.Null(entry.Exception);
            foreach (var token in forbiddenTokens)
            {
                Assert.DoesNotContain(token, entry.Message, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    private sealed class DialSentinelException() : IOException("Dial intercepted by test double.");

    private sealed class SequencedHostAddressResolver(params IReadOnlyList<IPAddress>[] responses)
        : IHostAddressResolver
    {
        private readonly Queue<IReadOnlyList<IPAddress>> _queue = new(responses);

        public int CallCount { get; private set; }

        public Task<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CallCount++;
            var next = _queue.Count > 0 ? _queue.Dequeue() : [];
            return Task.FromResult(next);
        }
    }

    private sealed class RecordingSocketDialer(
        Func<IPEndPoint, CancellationToken, ValueTask<Stream>> dial) : ISecureSocketDialer
    {
        public List<IPEndPoint> DialedEndPoints { get; } = [];

        public ValueTask<Stream> ConnectAsync(IPEndPoint remoteEndPoint, CancellationToken cancellationToken)
        {
            DialedEndPoints.Add(remoteEndPoint);
            return dial(remoteEndPoint, cancellationToken);
        }
    }

    private sealed class TrackingDisposableStream : MemoryStream
    {
        public bool IsDisposed { get; private set; }

        protected override void Dispose(bool disposing)
        {
            IsDisposed = true;
            base.Dispose(disposing);
        }

        public override ValueTask DisposeAsync()
        {
            IsDisposed = true;
            return base.DisposeAsync();
        }
    }

    private sealed class RecordingLoggerProvider : ILoggerProvider
    {
        public List<(string Category, LogLevel Level, string Message, Exception? Exception)> Entries { get; } = [];

        public ILogger CreateLogger(string categoryName) => new RecordingLogger(categoryName, Entries);

        public void Dispose()
        {
        }

        private sealed class RecordingLogger(
            string category,
            List<(string Category, LogLevel Level, string Message, Exception? Exception)> entries) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                entries.Add((category, logLevel, formatter(state, exception), exception));
            }
        }
    }
}
