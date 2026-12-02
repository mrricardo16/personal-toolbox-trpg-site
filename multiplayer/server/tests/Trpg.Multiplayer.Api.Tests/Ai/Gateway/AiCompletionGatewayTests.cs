using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Trpg.Multiplayer.Api.Ai;
using Trpg.Multiplayer.Api.Ai.Gateway;
using Trpg.Multiplayer.Api.Rooms;
using Xunit;

namespace Trpg.Multiplayer.Api.Tests.Ai.Gateway;

public sealed class AiCompletionGatewayTests
{
    private const string TestSecret = "TEST-ONLY-SECRET-DO-NOT-LEAK-123456";
    private const string PublicEndpoint = "https://api.example.test/v1/chat/completions";

    [Theory]
    [InlineData(RoomAiProviders.DeepSeek, "deepseek-chat")]
    [InlineData(RoomAiProviders.OpenAiCompatible, "openai/gpt-4o-mini")]
    public async Task CompleteAsync_SendsNonStreamingOpenAiCompatibleRequestAndReturnsContent(
        string provider,
        string model)
    {
        const string expectedContent = "{\"narration\":\"The rain taps against the warehouse glass.\"}";
        var responseJson = JsonSerializer.Serialize(new
        {
            id = "chatcmpl-test-1",
            choices = new[]
            {
                new
                {
                    index = 0,
                    message = new
                    {
                        role = "assistant",
                        content = expectedContent
                    },
                    finish_reason = "stop"
                }
            }
        });

        var handler = new RecordingHandler((_, _) => Task.FromResult(CreateJsonResponse(HttpStatusCode.OK, responseJson)));
        var httpClientFactory = new FakeHttpClientFactory(handler);
        var logger = new RecordingLogger();
        var gateway = CreateGateway(httpClientFactory, PublicAddresses(), logger: logger);

        var request = new AiCompletionRequest(
            [
                new AiCompletionMessage(AiCompletionMessageRole.System, "You are a cautious Keeper."),
                new AiCompletionMessage(AiCompletionMessageRole.User, "Describe the darkened office."),
                new AiCompletionMessage(AiCompletionMessageRole.Assistant, "A single lamp flickers."),
                new AiCompletionMessage(AiCompletionMessageRole.User, "Inspect the locked drawer.")
            ],
            MaxTokens: 256,
            Temperature: 0.2);

        var result = await gateway.CompleteAsync(
            new RoomAiConfiguration(provider, PublicEndpoint, model, true),
            TestSecret,
            request,
            CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal(expectedContent, result.Content);
        Assert.Null(result.FailureCode);
        Assert.NotNull(result.LatencyMs);
        Assert.True(result.LatencyMs >= 0);

        Assert.Equal(1, handler.CallCount);
        Assert.Equal(AiCompletionGateway.HttpClientName, httpClientFactory.LastClientName);
        Assert.NotEqual(AiConnectionTester.HttpClientName, httpClientFactory.LastClientName);

        var sentRequest = handler.LastRequest!;
        Assert.Equal(HttpMethod.Post, sentRequest.Method);
        Assert.Equal(new Uri(PublicEndpoint), sentRequest.RequestUri);
        Assert.Equal(new AuthenticationHeaderValue("Bearer", TestSecret), sentRequest.Headers.Authorization);
        Assert.Contains(sentRequest.Headers.Accept, h => h.MediaType == "application/json");
        Assert.Equal("application/json", handler.LastRequestContentType?.MediaType);
        Assert.Equal("utf-8", handler.LastRequestContentType?.CharSet);

        var body = handler.LastRequestBody!;
        Assert.DoesNotContain(TestSecret, body, StringComparison.Ordinal);
        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        Assert.Equal(model, root.GetProperty("model").GetString());
        Assert.False(root.GetProperty("stream").GetBoolean());
        Assert.Equal(256, root.GetProperty("max_tokens").GetInt32());
        Assert.Equal(0.2, root.GetProperty("temperature").GetDouble(), 5);
        Assert.False(root.TryGetProperty("tools", out _));
        Assert.False(root.TryGetProperty("tool_choice", out _));
        Assert.False(root.TryGetProperty("functions", out _));
        Assert.False(root.TryGetProperty("function_call", out _));

        var messages = root.GetProperty("messages");
        Assert.Equal(4, messages.GetArrayLength());
        Assert.Equal("system", messages[0].GetProperty("role").GetString());
        Assert.Equal("user", messages[1].GetProperty("role").GetString());
        Assert.Equal("assistant", messages[2].GetProperty("role").GetString());
        Assert.Equal("user", messages[3].GetProperty("role").GetString());

        Assert.DoesNotContain(expectedContent, result.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(TestSecret, result.ToString(), StringComparison.Ordinal);
        AssertNoSensitiveLogs(logger, TestSecret, PublicEndpoint);
    }

    [Theory]
    [InlineData("{\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":\"Valid\",\"tool_calls\":null,\"refusal\":null},\"finish_reason\":\"stop\"}]}")]
    [InlineData("{\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":\"Valid\",\"tool_calls\":[],\"function_call\":null},\"finish_reason\":\"stop\"}]}")]
    [InlineData("{\"choices\":[{\"message\":{\"content\":\"Valid\"}}]}")]
    public async Task CompleteAsync_AcceptsValidOptionalProviderFields(string responseJson)
    {
        var handler = new RecordingHandler((_, _) => Task.FromResult(CreateJsonResponse(HttpStatusCode.OK, responseJson)));
        var gateway = CreateGateway(new FakeHttpClientFactory(handler), PublicAddresses());

        var result = await gateway.CompleteAsync(
            DefaultConfig(),
            TestSecret,
            DefaultRequest(),
            CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal("Valid", result.Content);
        Assert.Null(result.FailureCode);
        Assert.Equal(1, handler.CallCount);
    }

    [Fact]
    public void HttpClientFactory_ConfiguresHardenedHandlerAndBoundedClient()
    {
        using var handler = AiCompletionGatewayHttpClientFactory.CreatePrimaryHandler();
        Assert.False(handler.AllowAutoRedirect);
        Assert.False(handler.UseProxy);
        Assert.Null(handler.Proxy);
        Assert.False(handler.UseCookies);
        Assert.False(handler.PreAuthenticate);
        Assert.Null(handler.Credentials);
        Assert.Null(handler.DefaultProxyCredentials);
        Assert.Equal(DecompressionMethods.None, handler.AutomaticDecompression);
        Assert.True(handler.ConnectTimeout > TimeSpan.Zero);
        Assert.True(handler.ConnectTimeout <= AiCompletionGatewayOptions.MaxAllowedTimeout);
        Assert.NotNull(handler.ConnectCallback);
        Assert.Null(handler.SslOptions.RemoteCertificateValidationCallback);

        var options = new AiCompletionGatewayOptions(
            requestTimeout: TimeSpan.FromSeconds(15),
            maxResponseBytes: 16 * 1024);
        using var client = new HttpClient(handler, disposeHandler: false);
        AiCompletionGatewayHttpClientFactory.ConfigureHttpClient(client, options);

        Assert.Equal(TimeSpan.FromSeconds(15), client.Timeout);
        Assert.Equal(16 * 1024, client.MaxResponseContentBufferSize);
        Assert.Contains(client.DefaultRequestHeaders.Accept, h => h.MediaType == "application/json");
    }

    [Theory]
    [InlineData("DeepSeek", "deepseek-chat", true, TestSecret, AiCompletionFailureCodes.UnsupportedProvider)]
    [InlineData("openai", "gpt-4o", true, TestSecret, AiCompletionFailureCodes.UnsupportedProvider)]
    [InlineData("deepseek ", "deepseek-chat", true, TestSecret, AiCompletionFailureCodes.UnsupportedProvider)]
    [InlineData("", "deepseek-chat", true, TestSecret, AiCompletionFailureCodes.UnsupportedProvider)]
    [InlineData(RoomAiProviders.DeepSeek, "", true, TestSecret, AiCompletionFailureCodes.InvalidModel)]
    [InlineData(RoomAiProviders.DeepSeek, "   ", true, TestSecret, AiCompletionFailureCodes.InvalidModel)]
    [InlineData(RoomAiProviders.DeepSeek, " deepseek-chat", true, TestSecret, AiCompletionFailureCodes.InvalidModel)]
    [InlineData(RoomAiProviders.DeepSeek, "deepseek chat", true, TestSecret, AiCompletionFailureCodes.InvalidModel)]
    [InlineData(RoomAiProviders.DeepSeek, "deepseek\nchat", true, TestSecret, AiCompletionFailureCodes.InvalidModel)]
    [InlineData(RoomAiProviders.DeepSeek, "deepseek-chat", false, TestSecret, AiCompletionFailureCodes.CredentialMissing)]
    [InlineData(RoomAiProviders.DeepSeek, "deepseek-chat", true, "", AiCompletionFailureCodes.CredentialMissing)]
    [InlineData(RoomAiProviders.DeepSeek, "deepseek-chat", true, "   ", AiCompletionFailureCodes.CredentialMissing)]
    [InlineData(RoomAiProviders.DeepSeek, "deepseek-chat", true, "bad\r\nX-Inject: 1", AiCompletionFailureCodes.CredentialInvalid)]
    [InlineData(RoomAiProviders.DeepSeek, "deepseek-chat", true, "bad secret", AiCompletionFailureCodes.CredentialInvalid)]
    public async Task CompleteAsync_RejectsInvalidConfigurationProviderModelAndCredentialBeforePolicyOrHttp(
        string provider,
        string model,
        bool credentialPresent,
        string credential,
        string expectedCode)
    {
        var handler = new RecordingHandler((_, _) => throw new InvalidOperationException("HTTP must not be called."));
        var policy = new SpyEndpointPolicy(_ => AiEndpointPolicyResult.Allowed(new Uri(PublicEndpoint)));
        var gateway = new AiCompletionGateway(new FakeHttpClientFactory(handler), policy);

        var result = await gateway.CompleteAsync(
            new RoomAiConfiguration(provider, PublicEndpoint, model, credentialPresent),
            credential,
            DefaultRequest(),
            CancellationToken.None);

        Assert.False(result.Success);
        Assert.Null(result.Content);
        Assert.Equal(expectedCode, result.FailureCode);
        Assert.True(AiCompletionFailureCodes.IsAllowlisted(result.FailureCode));
        Assert.Equal(0, policy.CallCount);
        Assert.Equal(0, handler.CallCount);
    }

    [Fact]
    public async Task CompleteAsync_RejectsOversizedModelAndCredentialBeforePolicyOrHttp()
    {
        var handler = new RecordingHandler((_, _) => throw new InvalidOperationException("HTTP must not be called."));
        var policy = new SpyEndpointPolicy(_ => AiEndpointPolicyResult.Allowed(new Uri(PublicEndpoint)));
        var gateway = new AiCompletionGateway(new FakeHttpClientFactory(handler), policy);

        var nullConfigResult = await gateway.CompleteAsync(
            null!,
            TestSecret,
            DefaultRequest(),
            CancellationToken.None);

        Assert.False(nullConfigResult.Success);
        Assert.Equal(AiCompletionFailureCodes.ConfigurationInvalid, nullConfigResult.FailureCode);

        var nullRequestResult = await gateway.CompleteAsync(
            DefaultConfig(),
            TestSecret,
            null!,
            CancellationToken.None);

        Assert.False(nullRequestResult.Success);
        Assert.Equal(AiCompletionFailureCodes.InvalidInput, nullRequestResult.FailureCode);

        var longModelResult = await gateway.CompleteAsync(
            new RoomAiConfiguration(
                RoomAiProviders.DeepSeek,
                PublicEndpoint,
                new string('m', AiCompletionGatewayOptions.DefaultMaxModelLength + 1),
                true),
            TestSecret,
            DefaultRequest(),
            CancellationToken.None);

        Assert.False(longModelResult.Success);
        Assert.Equal(AiCompletionFailureCodes.InvalidModel, longModelResult.FailureCode);

        var longCredentialResult = await gateway.CompleteAsync(
            DefaultConfig(),
            new string('k', AiCompletionGatewayOptions.DefaultMaxCredentialLength + 1),
            DefaultRequest(),
            CancellationToken.None);

        Assert.False(longCredentialResult.Success);
        Assert.Equal(AiCompletionFailureCodes.CredentialInvalid, longCredentialResult.FailureCode);
        Assert.Equal(0, policy.CallCount);
        Assert.Equal(0, handler.CallCount);
    }

    [Fact]
    public async Task CompleteAsync_RejectsInvalidOrOversizedMessagesBeforePolicyOrHttp()
    {
        var handler = new RecordingHandler((_, _) => throw new InvalidOperationException("HTTP must not be called."));
        var policy = new SpyEndpointPolicy(_ => AiEndpointPolicyResult.Allowed(new Uri(PublicEndpoint)));
        var options = new AiCompletionGatewayOptions(
            maxMessageCount: 3,
            maxMessageBytes: 64,
            maxTotalInputBytes: 96,
            maxRequestBytes: 180);
        var gateway = new AiCompletionGateway(new FakeHttpClientFactory(handler), policy, options);

        var invalidRequests = new (AiCompletionRequest Request, string ExpectedCode)[]
        {
            (new AiCompletionRequest([]), AiCompletionFailureCodes.InvalidInput),
            (new AiCompletionRequest([new AiCompletionMessage(AiCompletionMessageRole.User, "   ")]), AiCompletionFailureCodes.InvalidInput),
            (new AiCompletionRequest([new AiCompletionMessage((AiCompletionMessageRole)99, "hello")]), AiCompletionFailureCodes.InvalidInput),
            (new AiCompletionRequest([new AiCompletionMessage(AiCompletionMessageRole.System, "system only")]), AiCompletionFailureCodes.InvalidInput),
            (new AiCompletionRequest([new AiCompletionMessage(AiCompletionMessageRole.User, "hi")], MaxTokens: 0), AiCompletionFailureCodes.InvalidInput),
            (new AiCompletionRequest([new AiCompletionMessage(AiCompletionMessageRole.User, "hi")], MaxTokens: 4097), AiCompletionFailureCodes.InvalidInput),
            (new AiCompletionRequest([new AiCompletionMessage(AiCompletionMessageRole.User, "hi")], Temperature: -0.1), AiCompletionFailureCodes.InvalidInput),
            (new AiCompletionRequest([new AiCompletionMessage(AiCompletionMessageRole.User, "hi")], Temperature: double.NaN), AiCompletionFailureCodes.InvalidInput),
            (
                new AiCompletionRequest(
                [
                    new AiCompletionMessage(AiCompletionMessageRole.User, "1"),
                    new AiCompletionMessage(AiCompletionMessageRole.User, "2"),
                    new AiCompletionMessage(AiCompletionMessageRole.User, "3"),
                    new AiCompletionMessage(AiCompletionMessageRole.User, "4")
                ]),
                AiCompletionFailureCodes.RequestTooLarge
            ),
            (
                new AiCompletionRequest([new AiCompletionMessage(AiCompletionMessageRole.User, new string('a', 65))]),
                AiCompletionFailureCodes.RequestTooLarge
            ),
            (
                // 22 Chinese characters = 22 UTF-16 chars (< 64), but 66 UTF-8 bytes (> 64).
                new AiCompletionRequest([new AiCompletionMessage(AiCompletionMessageRole.User, new string('谜', 22))]),
                AiCompletionFailureCodes.RequestTooLarge
            ),
            (
                new AiCompletionRequest(
                [
                    new AiCompletionMessage(AiCompletionMessageRole.System, new string('a', 50)),
                    new AiCompletionMessage(AiCompletionMessageRole.User, new string('b', 50))
                ]),
                AiCompletionFailureCodes.RequestTooLarge
            ),
            (
                // 32 quotes = 32 bytes raw (< 64), but expands to 64+ bytes after JSON escaping plus JSON envelope (> 180 bytes).
                new AiCompletionRequest(
                [
                    new AiCompletionMessage(AiCompletionMessageRole.System, new string('"', 30)),
                    new AiCompletionMessage(AiCompletionMessageRole.User, new string('"', 30))
                ]),
                AiCompletionFailureCodes.RequestTooLarge
            )
        };

        foreach (var (request, expectedCode) in invalidRequests)
        {
            var result = await gateway.CompleteAsync(DefaultConfig(), TestSecret, request, CancellationToken.None);
            Assert.False(result.Success);
            Assert.Null(result.Content);
            Assert.Equal(expectedCode, result.FailureCode);
        }

        Assert.Equal(0, policy.CallCount);
        Assert.Equal(0, handler.CallCount);
    }

    [Theory]
    [InlineData("http://api.example.test/v1/chat/completions", AiCompletionFailureCodes.EndpointRejected)]
    [InlineData("https://localhost/v1/chat/completions", AiCompletionFailureCodes.EndpointRejected)]
    [InlineData("https://127.0.0.1/v1/chat/completions", AiCompletionFailureCodes.EndpointRejected)]
    [InlineData("https://[::1]/v1/chat/completions", AiCompletionFailureCodes.EndpointRejected)]
    [InlineData("https://10.0.0.5/v1/chat/completions", AiCompletionFailureCodes.EndpointRejected)]
    [InlineData("https://172.16.0.1/v1/chat/completions", AiCompletionFailureCodes.EndpointRejected)]
    [InlineData("https://192.168.1.1/v1/chat/completions", AiCompletionFailureCodes.EndpointRejected)]
    [InlineData("https://169.254.169.254/latest", AiCompletionFailureCodes.EndpointRejected)]
    [InlineData("https://[fe80::1]/v1/chat/completions", AiCompletionFailureCodes.EndpointRejected)]
    [InlineData("https://[fd00::1]/v1/chat/completions", AiCompletionFailureCodes.EndpointRejected)]
    [InlineData("https://user:pass@api.example.test/v1/chat/completions", AiCompletionFailureCodes.EndpointRejected)]
    [InlineData("https://private-dns.example.test/v1/chat/completions", AiCompletionFailureCodes.EndpointRejected)]
    [InlineData("https://unresolvable.example.test/v1/chat/completions", AiCompletionFailureCodes.DnsResolutionFailed)]
    public async Task CompleteAsync_RejectsDeniedEndpointBeforeHttpSend(string endpoint, string expectedCode)
    {
        var handler = new RecordingHandler((_, _) => throw new InvalidOperationException("HTTP must not be called."));
        var addresses = new Dictionary<string, IPAddress[]>
        {
            ["api.example.test"] = [IPAddress.Parse("93.184.216.34")],
            ["private-dns.example.test"] = [IPAddress.Parse("10.0.0.5")]
        };
        var gateway = CreateGateway(new FakeHttpClientFactory(handler), addresses);

        var result = await gateway.CompleteAsync(
            new RoomAiConfiguration(RoomAiProviders.OpenAiCompatible, endpoint, "test-model", true),
            TestSecret,
            DefaultRequest(),
            CancellationToken.None);

        Assert.False(result.Success);
        Assert.Null(result.Content);
        Assert.Equal(expectedCode, result.FailureCode);
        Assert.Equal(0, handler.CallCount);
    }

    [Fact]
    public async Task CompleteAsync_EnforcesHttpsAndSanitizesCustomPolicyResultsBeforeHttpSend()
    {
        var handler = new RecordingHandler((_, _) => throw new InvalidOperationException("HTTP must not be called."));
        var logger = new RecordingLogger();

        var httpSchemeGateway = new AiCompletionGateway(
            new FakeHttpClientFactory(handler),
            new SpyEndpointPolicy(_ => AiEndpointPolicyResult.Allowed(new Uri("http://api.example.test/v1/chat/completions"))),
            logger: logger);

        var httpSchemeResult = await httpSchemeGateway.CompleteAsync(
            DefaultConfig(),
            TestSecret,
            DefaultRequest(),
            CancellationToken.None);

        Assert.False(httpSchemeResult.Success);
        Assert.Equal(AiCompletionFailureCodes.EndpointRejected, httpSchemeResult.FailureCode);

        var userInfoGateway = new AiCompletionGateway(
            new FakeHttpClientFactory(handler),
            new SpyEndpointPolicy(_ => AiEndpointPolicyResult.Allowed(new Uri("https://user:pass@api.example.test/v1/chat/completions"))),
            logger: logger);

        var userInfoResult = await userInfoGateway.CompleteAsync(
            DefaultConfig(),
            TestSecret,
            DefaultRequest(),
            CancellationToken.None);

        Assert.False(userInfoResult.Success);
        Assert.Equal(AiCompletionFailureCodes.EndpointRejected, userInfoResult.FailureCode);

        var customCodeLeak = $"UNSAFE_CUSTOM_CODE_{TestSecret}";
        var customErrorGateway = new AiCompletionGateway(
            new FakeHttpClientFactory(handler),
            new SpyEndpointPolicy(_ => AiEndpointPolicyResult.Rejected(customCodeLeak)),
            logger: logger);

        var customErrorResult = await customErrorGateway.CompleteAsync(
            DefaultConfig(),
            TestSecret,
            DefaultRequest(),
            CancellationToken.None);

        Assert.False(customErrorResult.Success);
        Assert.Equal(AiCompletionFailureCodes.EndpointRejected, customErrorResult.FailureCode);
        Assert.DoesNotContain(customCodeLeak, JsonSerializer.Serialize(customErrorResult), StringComparison.Ordinal);
        Assert.DoesNotContain(TestSecret, customErrorResult.ToString(), StringComparison.Ordinal);
        AssertNoSensitiveLogs(logger, TestSecret, customCodeLeak, PublicEndpoint);
        Assert.Equal(0, handler.CallCount);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, AiCompletionFailureCodes.ProviderUnauthorized)]
    [InlineData(HttpStatusCode.Forbidden, AiCompletionFailureCodes.ProviderUnauthorized)]
    [InlineData(HttpStatusCode.TooManyRequests, AiCompletionFailureCodes.ProviderRateLimited)]
    [InlineData(HttpStatusCode.InternalServerError, AiCompletionFailureCodes.ProviderHttpError)]
    [InlineData(HttpStatusCode.BadGateway, AiCompletionFailureCodes.ProviderHttpError)]
    [InlineData(HttpStatusCode.ServiceUnavailable, AiCompletionFailureCodes.ProviderHttpError)]
    [InlineData(HttpStatusCode.MovedPermanently, AiCompletionFailureCodes.RedirectRejected)]
    [InlineData(HttpStatusCode.Redirect, AiCompletionFailureCodes.RedirectRejected)]
    [InlineData(HttpStatusCode.TemporaryRedirect, AiCompletionFailureCodes.RedirectRejected)]
    [InlineData(HttpStatusCode.PermanentRedirect, AiCompletionFailureCodes.RedirectRejected)]
    public async Task CompleteAsync_MapsAuthRateLimitHttpAndRedirectErrorsWithoutRetryOrLeak(
        HttpStatusCode statusCode,
        string expectedCode)
    {
        const string rawErrorMarker = "RAW-PROVIDER-ERROR-BODY-DO-NOT-EXPOSE";
        const string rawHeaderMarker = "RAW-HEADER-MARKER-DO-NOT-EXPOSE";
        const string redirectLocation = "https://internal.redirect.target/secret-path";

        var handler = new RecordingHandler((_, _) =>
        {
            var response = new HttpResponseMessage(statusCode)
            {
                Content = new StringContent(
                    $"{{\"error\":\"{rawErrorMarker} {TestSecret}\"}}",
                    Encoding.UTF8,
                    "application/json")
            };
            response.Headers.Location = new Uri(redirectLocation);
            response.Headers.TryAddWithoutValidation("WWW-Authenticate", $"Bearer error=\"{rawHeaderMarker}\"");
            response.Headers.TryAddWithoutValidation("X-Provider-Debug", rawHeaderMarker);
            return Task.FromResult(response);
        });

        var logger = new RecordingLogger();
        var gateway = CreateGateway(new FakeHttpClientFactory(handler), PublicAddresses(), logger: logger);

        var result = await gateway.CompleteAsync(
            DefaultConfig(),
            TestSecret,
            DefaultRequest(),
            CancellationToken.None);

        Assert.False(result.Success);
        Assert.Null(result.Content);
        Assert.Equal(expectedCode, result.FailureCode);
        Assert.True(AiCompletionFailureCodes.IsAllowlisted(result.FailureCode));
        Assert.Equal(1, handler.CallCount);

        var serialized = JsonSerializer.Serialize(result);
        var formatted = result.ToString();
        foreach (var forbidden in new[] { TestSecret, rawErrorMarker, rawHeaderMarker, redirectLocation, PublicEndpoint })
        {
            Assert.DoesNotContain(forbidden, serialized, StringComparison.Ordinal);
            Assert.DoesNotContain(forbidden, formatted, StringComparison.Ordinal);
        }

        AssertNoSensitiveLogs(logger, TestSecret, rawErrorMarker, rawHeaderMarker, redirectLocation, PublicEndpoint);
    }

    [Fact]
    public async Task CompleteAsync_MapsNetworkTimeoutAndCancellationWithoutRetryOrExceptionLeak()
    {
        const string exceptionMarker = "SENSITIVE-EXCEPTION-DETAIL";
        var logger = new RecordingLogger();

        var networkHandler = new RecordingHandler((_, _) =>
            throw new HttpRequestException($"{exceptionMarker} {TestSecret} {PublicEndpoint}"));
        var networkGateway = CreateGateway(new FakeHttpClientFactory(networkHandler), PublicAddresses(), logger: logger);

        var networkResult = await networkGateway.CompleteAsync(
            DefaultConfig(),
            TestSecret,
            DefaultRequest(),
            CancellationToken.None);

        Assert.False(networkResult.Success);
        Assert.Equal(AiCompletionFailureCodes.NetworkError, networkResult.FailureCode);
        Assert.Equal(1, networkHandler.CallCount);

        var ioHandler = new RecordingHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new ThrowingStream($"{exceptionMarker} {TestSecret}"))
            {
                Headers = { ContentType = new MediaTypeHeaderValue("application/json") }
            }
        }));
        var ioGateway = CreateGateway(new FakeHttpClientFactory(ioHandler), PublicAddresses(), logger: logger);

        var ioResult = await ioGateway.CompleteAsync(
            DefaultConfig(),
            TestSecret,
            DefaultRequest(),
            CancellationToken.None);

        Assert.False(ioResult.Success);
        Assert.Equal(AiCompletionFailureCodes.NetworkError, ioResult.FailureCode);
        Assert.Equal(1, ioHandler.CallCount);

        var slowHandler = new RecordingHandler(async (_, ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(5), ct);
            return CreateJsonResponse(HttpStatusCode.OK, "{\"choices\":[{\"message\":{\"content\":\"late\"}}]}");
        });
        var shortTimeoutOptions = new AiCompletionGatewayOptions(requestTimeout: TimeSpan.FromMilliseconds(50));
        var timeoutGateway = CreateGateway(
            new FakeHttpClientFactory(slowHandler),
            PublicAddresses(),
            shortTimeoutOptions,
            logger);

        var timeoutResult = await timeoutGateway.CompleteAsync(
            DefaultConfig(),
            TestSecret,
            DefaultRequest(),
            CancellationToken.None);

        Assert.False(timeoutResult.Success);
        Assert.Equal(AiCompletionFailureCodes.Timeout, timeoutResult.FailureCode);
        Assert.Equal(1, slowHandler.CallCount);

        using var preCancelled = new CancellationTokenSource();
        preCancelled.Cancel();
        var neverSendHandler = new RecordingHandler((_, _) => throw new InvalidOperationException("HTTP must not be called."));
        var preCancelPolicy = new SpyEndpointPolicy(_ => AiEndpointPolicyResult.Allowed(new Uri(PublicEndpoint)));
        var preCancelGateway = new AiCompletionGateway(new FakeHttpClientFactory(neverSendHandler), preCancelPolicy, logger: logger);

        var preCancelResult = await preCancelGateway.CompleteAsync(
            DefaultConfig(),
            TestSecret,
            DefaultRequest(),
            preCancelled.Token);

        Assert.False(preCancelResult.Success);
        Assert.Equal(AiCompletionFailureCodes.RequestCancelled, preCancelResult.FailureCode);
        Assert.Equal(0, preCancelPolicy.CallCount);
        Assert.Equal(0, neverSendHandler.CallCount);

        using var callerCts = new CancellationTokenSource();
        var midFlightHandler = new RecordingHandler(async (_, ct) =>
        {
            callerCts.Cancel();
            await Task.Delay(TimeSpan.FromSeconds(5), ct);
            return CreateJsonResponse(HttpStatusCode.OK, "{\"choices\":[{\"message\":{\"content\":\"late\"}}]}");
        });
        var cancelGateway = CreateGateway(new FakeHttpClientFactory(midFlightHandler), PublicAddresses(), logger: logger);

        var cancelResult = await cancelGateway.CompleteAsync(
            DefaultConfig(),
            TestSecret,
            DefaultRequest(),
            callerCts.Token);

        Assert.False(cancelResult.Success);
        Assert.Equal(AiCompletionFailureCodes.RequestCancelled, cancelResult.FailureCode);
        Assert.Equal(1, midFlightHandler.CallCount);

        foreach (var res in new[] { networkResult, ioResult, timeoutResult, preCancelResult, cancelResult })
        {
            Assert.Null(res.Content);
            Assert.DoesNotContain(exceptionMarker, JsonSerializer.Serialize(res), StringComparison.Ordinal);
            Assert.DoesNotContain(TestSecret, JsonSerializer.Serialize(res), StringComparison.Ordinal);
            Assert.DoesNotContain(exceptionMarker, res.ToString(), StringComparison.Ordinal);
        }

        AssertNoSensitiveLogs(logger, TestSecret, exceptionMarker, PublicEndpoint);
    }

    [Theory]
    [InlineData("not-json", AiCompletionFailureCodes.InvalidResponse)]
    [InlineData("[]", AiCompletionFailureCodes.InvalidResponse)]
    [InlineData("{\"choices\":[]}", AiCompletionFailureCodes.InvalidResponse)]
    [InlineData("{\"choices\":[{\"message\":{\"content\":\"one\"}},{\"message\":{\"content\":\"two\"}}]}", AiCompletionFailureCodes.InvalidResponse)]
    [InlineData("{\"choices\":[{\"text\":\"legacy completion\"}]}", AiCompletionFailureCodes.InvalidResponse)]
    [InlineData("{\"choices\":[{\"delta\":{\"content\":\"stream chunk\"}}]}", AiCompletionFailureCodes.InvalidResponse)]
    [InlineData("{\"choices\":[{\"message\":{\"content\":null}}]}", AiCompletionFailureCodes.InvalidResponse)]
    [InlineData("{\"choices\":[{\"message\":{\"content\":\"\"}}]}", AiCompletionFailureCodes.InvalidResponse)]
    [InlineData("{\"choices\":[{\"message\":{\"content\":\"   \n\t\"}}]}", AiCompletionFailureCodes.InvalidResponse)]
    [InlineData("{\"choices\":[{\"message\":{\"content\":[\"part\"]}}]}", AiCompletionFailureCodes.InvalidResponse)]
    [InlineData("{\"choices\":[{\"message\":{\"role\":\"tool\",\"content\":\"hi\"}}]}", AiCompletionFailureCodes.InvalidResponse)]
    [InlineData("{\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":\"hi\",\"refusal\":\"no\"}}]}", AiCompletionFailureCodes.InvalidResponse)]
    [InlineData("{\"choices\":[{\"message\":{\"content\":\"hi\"},\"finish_reason\":\"content_filter\"}]}", AiCompletionFailureCodes.InvalidResponse)]
    [InlineData("{\"choices\":[{\"message\":{\"content\":\"hi\"},\"finish_reason\":null}]}", AiCompletionFailureCodes.InvalidResponse)]
    [InlineData("{\"choices\":[{\"message\":{\"content\":\"hi\"},\"finish_reason\":\"length\",\"finish_reason\":\"stop\"}]}", AiCompletionFailureCodes.InvalidResponse)]
    [InlineData("{\"choices\":[{\"message\":{\"content\":\"hi\"}}]} trailing", AiCompletionFailureCodes.InvalidResponse)]
    [InlineData("{\"choices\":[{\"message\":{\"content\":\"hi\"},}]}", AiCompletionFailureCodes.InvalidResponse)]
    [InlineData("/* comment */{\"choices\":[{\"message\":{\"content\":\"hi\"}}]}", AiCompletionFailureCodes.InvalidResponse)]
    [InlineData("{\"choices\":[{\"message\":{\"content\":\"cut off\"},\"finish_reason\":\"length\"}]}", AiCompletionFailureCodes.ResponseTruncated)]
    [InlineData("{\"choices\":[{\"message\":{\"content\":\"calling tool\"},\"finish_reason\":\"tool_calls\"}]}", AiCompletionFailureCodes.ToolCallsRejected)]
    [InlineData("{\"choices\":[{\"message\":{\"content\":\"calling fn\"},\"finish_reason\":\"function_call\"}]}", AiCompletionFailureCodes.ToolCallsRejected)]
    [InlineData("{\"choices\":[{\"message\":{\"content\":\"hi\",\"tool_calls\":[{\"id\":\"call_1\"}]},\"finish_reason\":\"stop\"}]}", AiCompletionFailureCodes.ToolCallsRejected)]
    [InlineData("{\"choices\":[{\"message\":{\"content\":\"hi\",\"function_call\":{\"name\":\"roll\"}},\"finish_reason\":\"stop\"}]}", AiCompletionFailureCodes.ToolCallsRejected)]
    public async Task CompleteAsync_RejectsMalformedNonStopAndToolCallResponsesWithoutRetry(
        string responseJson,
        string expectedCode)
    {
        var handler = new RecordingHandler((_, _) => Task.FromResult(CreateJsonResponse(HttpStatusCode.OK, responseJson)));
        var gateway = CreateGateway(new FakeHttpClientFactory(handler), PublicAddresses());

        var result = await gateway.CompleteAsync(
            DefaultConfig(),
            TestSecret,
            DefaultRequest(),
            CancellationToken.None);

        Assert.False(result.Success);
        Assert.Null(result.Content);
        Assert.Equal(expectedCode, result.FailureCode);
        Assert.Equal(1, handler.CallCount);
    }

    [Fact]
    public async Task CompleteAsync_RejectsInvalidUtf8BomAndNonJsonContentTypes()
    {
        var invalidUtf8Bytes = new byte[]
        {
            (byte)'{', (byte)'"', (byte)'c', (byte)'h', (byte)'o', (byte)'i', (byte)'c', (byte)'e', (byte)'s', (byte)'"',
            (byte)':', (byte)'[', (byte)'{', (byte)'"', (byte)'m', (byte)'e', (byte)'s', (byte)'s', (byte)'a', (byte)'g', (byte)'e', (byte)'"',
            (byte)':', (byte)'{', (byte)'"', (byte)'c', (byte)'o', (byte)'n', (byte)'t', (byte)'e', (byte)'n', (byte)'t', (byte)'"',
            (byte)':', (byte)'"', 0xFF, 0xFE, (byte)'"', (byte)'}', (byte)'}', (byte)']', (byte)'}'
        };

        var invalidUtf8Handler = new RecordingHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(invalidUtf8Bytes)
            {
                Headers = { ContentType = new MediaTypeHeaderValue("application/json") }
            }
        }));
        var invalidUtf8Result = await CreateGateway(new FakeHttpClientFactory(invalidUtf8Handler), PublicAddresses())
            .CompleteAsync(DefaultConfig(), TestSecret, DefaultRequest(), CancellationToken.None);
        Assert.False(invalidUtf8Result.Success);
        Assert.Equal(AiCompletionFailureCodes.InvalidResponse, invalidUtf8Result.FailureCode);

        var bomPayload = Encoding.UTF8.GetPreamble()
            .Concat(Encoding.UTF8.GetBytes("{\"choices\":[{\"message\":{\"content\":\"hi\"}}]}"))
            .ToArray();
        var bomHandler = new RecordingHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(bomPayload)
            {
                Headers = { ContentType = new MediaTypeHeaderValue("application/json") }
            }
        }));
        var bomResult = await CreateGateway(new FakeHttpClientFactory(bomHandler), PublicAddresses())
            .CompleteAsync(DefaultConfig(), TestSecret, DefaultRequest(), CancellationToken.None);
        Assert.False(bomResult.Success);
        Assert.Equal(AiCompletionFailureCodes.InvalidResponse, bomResult.FailureCode);

        var sseHandler = new RecordingHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("{\"choices\":[{\"message\":{\"content\":\"hi\"}}]}", Encoding.UTF8, "text/event-stream")
        }));
        var sseResult = await CreateGateway(new FakeHttpClientFactory(sseHandler), PublicAddresses())
            .CompleteAsync(DefaultConfig(), TestSecret, DefaultRequest(), CancellationToken.None);
        Assert.False(sseResult.Success);
        Assert.Equal(AiCompletionFailureCodes.InvalidResponse, sseResult.FailureCode);

        var latin1Handler = new RecordingHandler((_, _) =>
        {
            var content = new ByteArrayContent(Encoding.UTF8.GetBytes("{\"choices\":[{\"message\":{\"content\":\"hi\"}}]}"));
            content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "iso-8859-1" };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        });
        var latin1Result = await CreateGateway(new FakeHttpClientFactory(latin1Handler), PublicAddresses())
            .CompleteAsync(DefaultConfig(), TestSecret, DefaultRequest(), CancellationToken.None);
        Assert.False(latin1Result.Success);
        Assert.Equal(AiCompletionFailureCodes.InvalidResponse, latin1Result.FailureCode);
    }

    [Fact]
    public async Task CompleteAsync_EnforcesResponseSizeCapForDeclaredLengthChunkedAndExactBoundary()
    {
        const int maxResponseBytes = 256;
        var options = new AiCompletionGatewayOptions(maxResponseBytes: maxResponseBytes);

        // 1. Declared Content-Length exceeding cap must fail without reading stream.
        var declaredOversizedStream = new TrackingChunkedStream(maxResponseBytes + 128, chunkSize: 32);
        var declaredContent = new StreamContent(declaredOversizedStream);
        declaredContent.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        declaredContent.Headers.ContentLength = maxResponseBytes + 1;

        var declaredHandler = new RecordingHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = declaredContent
        }));
        var declaredResult = await CreateGateway(new FakeHttpClientFactory(declaredHandler), PublicAddresses(), options)
            .CompleteAsync(DefaultConfig(), TestSecret, DefaultRequest(), CancellationToken.None);

        Assert.False(declaredResult.Success);
        Assert.Equal(AiCompletionFailureCodes.ResponseTooLarge, declaredResult.FailureCode);
        Assert.Equal(0, declaredOversizedStream.BytesRead);
        Assert.Equal(1, declaredHandler.CallCount);

        // 2. Chunked stream (ContentLength == null) exceeding cap must fail and stop reading early.
        var chunkedOversizedStream = new TrackingChunkedStream(maxResponseBytes * 10, chunkSize: 37);
        var chunkedContent = new UnknownLengthStreamContent(chunkedOversizedStream);
        chunkedContent.Headers.ContentType = new MediaTypeHeaderValue("application/json");

        var chunkedHandler = new RecordingHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = chunkedContent
        }));
        var chunkedResult = await CreateGateway(new FakeHttpClientFactory(chunkedHandler), PublicAddresses(), options)
            .CompleteAsync(DefaultConfig(), TestSecret, DefaultRequest(), CancellationToken.None);

        Assert.False(chunkedResult.Success);
        Assert.Equal(AiCompletionFailureCodes.ResponseTooLarge, chunkedResult.FailureCode);
        Assert.True(chunkedOversizedStream.BytesRead > maxResponseBytes);
        Assert.True(chunkedOversizedStream.BytesRead < maxResponseBytes * 2);
        Assert.Equal(1, chunkedHandler.CallCount);

        // 3. Exact boundary payload (payload.Length == maxResponseBytes) succeeds via chunked stream.
        const string prefix = "{\"choices\":[{\"message\":{\"content\":\"";
        const string suffix = "\"}}]}";
        var exactContentText = new string('x', maxResponseBytes - prefix.Length - suffix.Length);
        var exactPayload = Encoding.UTF8.GetBytes(prefix + exactContentText + suffix);
        Assert.Equal(maxResponseBytes, exactPayload.Length);

        var exactContent = new UnknownLengthStreamContent(new FixedBytesChunkedStream(exactPayload, chunkSize: 29));
        exactContent.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        var exactHandler = new RecordingHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = exactContent
        }));
        var exactResult = await CreateGateway(new FakeHttpClientFactory(exactHandler), PublicAddresses(), options)
            .CompleteAsync(DefaultConfig(), TestSecret, DefaultRequest(), CancellationToken.None);

        Assert.True(exactResult.Success);
        Assert.Equal(exactContentText, exactResult.Content);
        Assert.Null(exactResult.FailureCode);
    }

    [Theory]
    [InlineData(TestSecret, $"Echo: {TestSecret}")]
    [InlineData(TestSecret, "Echo: test-only-secret-do-not-leak-123456")]
    [InlineData(TestSecret, "Echo: \\u0054EST-ONLY-SECRET-DO-NOT-LEAK-123456")]
    [InlineData(TestSecret, "{\\\"narration\\\":\\\"Echo: \\\\u0054EST-ONLY-SECRET-DO-NOT-LEAK-123456\\\"}")]
    [InlineData(TestSecret, "Echo: %54EST-ONLY-SECRET-DO-NOT-LEAK-123456")]
    [InlineData("sk-test+secret/value=1234", "Echo: sk-test%2Bsecret%2Fvalue%3D1234")]
    [InlineData("sk-test+secret/value=1234", "{\\\"narration\\\":\\\"sk-test+secret\\\\/value=1234\\\"}")]
    public async Task CompleteAsync_RejectsCredentialEchoInReturnedContentWithoutLeak(
        string credential,
        string rawJsonContentLiteral)
    {
        var responseJson = $"{{\"choices\":[{{\"message\":{{\"role\":\"assistant\",\"content\":\"{rawJsonContentLiteral}\"}},\"finish_reason\":\"stop\"}}]}}";
        var handler = new RecordingHandler((_, _) => Task.FromResult(CreateJsonResponse(HttpStatusCode.OK, responseJson)));
        var logger = new RecordingLogger();
        var gateway = CreateGateway(new FakeHttpClientFactory(handler), PublicAddresses(), logger: logger);

        var result = await gateway.CompleteAsync(
            DefaultConfig(),
            credential,
            DefaultRequest(),
            CancellationToken.None);

        Assert.False(result.Success);
        Assert.Null(result.Content);
        Assert.Equal(AiCompletionFailureCodes.SecretLeakDetected, result.FailureCode);
        Assert.Equal(1, handler.CallCount);
        Assert.DoesNotContain(credential, JsonSerializer.Serialize(result), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(credential, result.ToString(), StringComparison.OrdinalIgnoreCase);
        AssertNoSensitiveLogs(logger, credential, PublicEndpoint);
    }

    private static RoomAiConfiguration DefaultConfig() =>
        new(RoomAiProviders.DeepSeek, PublicEndpoint, "deepseek-chat", true);

    private static AiCompletionRequest DefaultRequest() =>
        new([new AiCompletionMessage(AiCompletionMessageRole.User, "Describe the room.")]);

    private static HttpResponseMessage CreateJsonResponse(HttpStatusCode statusCode, string json) =>
        new(statusCode)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };

    private static AiCompletionGateway CreateGateway(
        IHttpClientFactory httpClientFactory,
        IReadOnlyDictionary<string, IPAddress[]> addresses,
        AiCompletionGatewayOptions? options = null,
        ILogger<AiCompletionGateway>? logger = null)
    {
        var policy = new AiEndpointPolicy(new FakeHostAddressResolver(addresses));
        return new AiCompletionGateway(httpClientFactory, policy, options, logger);
    }

    private static IReadOnlyDictionary<string, IPAddress[]> PublicAddresses() =>
        new Dictionary<string, IPAddress[]>
        {
            ["api.example.test"] = [IPAddress.Parse("93.184.216.34")]
        };

    private static void AssertNoSensitiveLogs(RecordingLogger logger, params string[] forbiddenTokens)
    {
        foreach (var entry in logger.Entries)
        {
            Assert.Null(entry.Exception);
            foreach (var token in forbiddenTokens)
            {
                Assert.DoesNotContain(token, entry.Message, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    private sealed class FakeHostAddressResolver(IReadOnlyDictionary<string, IPAddress[]> addresses)
        : IHostAddressResolver
    {
        public Task<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<IPAddress>>(addresses.TryGetValue(host, out var resolved) ? resolved : []);
    }

    private sealed class SpyEndpointPolicy(Func<string, AiEndpointPolicyResult> validate) : IAiEndpointPolicy
    {
        public int CallCount { get; private set; }

        public Task<AiEndpointPolicyResult> ValidateAsync(string endpoint, CancellationToken cancellationToken)
        {
            CallCount++;
            return Task.FromResult(validate(endpoint));
        }
    }

    private sealed class FakeHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public string? LastClientName { get; private set; }

        public HttpClient CreateClient(string name)
        {
            LastClientName = name;
            return new HttpClient(handler, disposeHandler: false);
        }
    }

    private sealed class RecordingHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder) : HttpMessageHandler
    {
        public int CallCount { get; private set; }

        public HttpRequestMessage? LastRequest { get; private set; }

        public string? LastRequestBody { get; private set; }

        public MediaTypeHeaderValue? LastRequestContentType { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            CallCount++;
            LastRequest = request;
            LastRequestContentType = request.Content?.Headers.ContentType;
            LastRequestBody = request.Content is null
                ? null
                : await request.Content.ReadAsStringAsync(cancellationToken);
            return await responder(request, cancellationToken);
        }
    }

    private sealed class RecordingLogger : ILogger<AiCompletionGateway>
    {
        public List<(LogLevel Level, string Message, Exception? Exception)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Entries.Add((logLevel, formatter(state, exception), exception));
        }
    }

    private sealed class UnknownLengthStreamContent(Stream stream) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream targetStream, TransportContext? context) =>
            stream.CopyToAsync(targetStream);

        protected override Task<Stream> CreateContentReadStreamAsync() =>
            Task.FromResult(stream);

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    private sealed class TrackingChunkedStream(int totalBytes, int chunkSize) : Stream
    {
        private int _remaining = totalBytes;

        public int BytesRead { get; private set; }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_remaining <= 0)
            {
                return 0;
            }

            var toCopy = Math.Min(Math.Min(count, chunkSize), _remaining);
            Array.Fill(buffer, (byte)'x', offset, toCopy);
            _remaining -= toCopy;
            BytesRead += toCopy;
            return toCopy;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class FixedBytesChunkedStream(byte[] payload, int chunkSize) : Stream
    {
        private int _offset;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var remaining = payload.Length - _offset;
            if (remaining <= 0)
            {
                return 0;
            }

            var toCopy = Math.Min(Math.Min(count, chunkSize), remaining);
            Buffer.BlockCopy(payload, _offset, buffer, offset, toCopy);
            _offset += toCopy;
            return toCopy;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class ThrowingStream(string message) : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            throw new IOException(message);

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
