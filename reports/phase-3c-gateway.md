# Phase 3C Delivery Report — Isolated AI Completion Gateway Adapter

- **Date**: 2026-12-01
- **Branch**: `delivery/phase-3c-gateway`
- **Scope**: Phase 3C isolated AI completion gateway adapter only (independent of Phase 3B and Phase 3D).
- **Validation Status**: **Pending parent validation** (build, test execution, `dotnet format --verify-no-changes`, and diff/scope audit have not been executed in this isolated authoring pass; no PASS claimed).

## Owned New Files Added

Only new files under the authorized Phase 3C paths were created. No existing files (`Program.cs`, gameplay, state, HTTP routes, client, shared docs, `.csproj`, or existing tests) were modified.

### Server (`multiplayer/server/src/Trpg.Multiplayer.Api/Ai/Gateway/`)
- `AiCompletionGatewayContracts.cs`
  - Defines internal allowlisted fixed failure codes (`AiCompletionFailureCodes` + `All` + `IsAllowlisted`).
  - Defines internal typed message roles (`AiCompletionMessageRole`: `System`, `User`, `Assistant`), `AiCompletionMessage`, `AiCompletionRequest`, `AiCompletionResult`, bounded `AiCompletionGatewayOptions`, and `IAiCompletionGateway`.
  - Redacts `AiCompletionRequest.ToString()` and `AiCompletionResult.ToString()` so neither secrets nor raw completion payloads leak through string formatting.
- `AiCompletionGatewayHttpClientFactory.cs`
  - Defines dedicated named client constant `HttpClientName = "ai-completion-gateway"` (separate from `AiConnectionTester.HttpClientName`).
  - Provides internal `CreatePrimaryHandler()` configuring `SocketsHttpHandler` with `AllowAutoRedirect = false`, `UseProxy = false`, `Proxy = null`, `UseCookies = false`, `PreAuthenticate = false`, `UseDefaultCredentials = false`, `Credentials = null`, `DefaultProxyCredentials = null`, `AutomaticDecompression = DecompressionMethods.None`, and bounded `ConnectTimeout`.
  - Provides internal `ConfigureHttpClient()` applying bounded `Timeout`, `MaxResponseContentBufferSize`, cleared default headers, and `Accept: application/json`.
- `AiCompletionGateway.cs`
  - Internal implementation of `IAiCompletionGateway` with zero gameplay DTO or proposal parser dependencies; returned completion text remains raw, untrusted, and private until Phase 3D validation.
  - Validates inputs before policy or HTTP execution: non-null `RoomAiConfiguration`, exact ordinal provider (`deepseek` or `openai-compatible`), ASCII printable non-whitespace bounded model ID, `CredentialPresent == true` and header-safe non-empty ephemeral credential, bounded message count/UTF-8 byte limits, non-empty prompts with at least one `User` message, optional bounded `MaxTokens`/`Temperature`, and serialized UTF-8 request payload cap.
  - Invokes existing `IAiEndpointPolicy.ValidateAsync` before creating an `HttpClient` or sending HTTP, maps policy failures through the fixed allowlist, and enforces defense-in-depth absolute HTTPS URI validation without `UserInfo`.
  - Sends a single non-streaming OpenAI/DeepSeek-compatible JSON `POST` request (`model`, `messages`, `"stream": false`, optional `max_tokens`/`temperature`, no `tools`/`tool_choice`/`functions`/`function_call`, no credential in body, `Authorization: Bearer <credential>` header only, no automatic retry).
  - Enforces linked bounded timeout and distinguishes caller cancellation (`REQUEST_CANCELLED`) from timeout (`TIMEOUT`), maps `3xx` (`REDIRECT_REJECTED`), `401`/`403` (`PROVIDER_UNAUTHORIZED`), `429` (`PROVIDER_RATE_LIMITED`), other non-2xx (`PROVIDER_HTTP_ERROR`), and network/stream errors (`NETWORK_ERROR`) without exposing raw provider error text, response headers, endpoint, or exception details.
  - Enforces response size caps for both declared `Content-Length` and chunked/unknown-length streams (`RESPONSE_TOO_LARGE`), rejects non-JSON or non-UTF-8 `Content-Type`, validates strict UTF-8 (no BOM, no invalid byte sequences), parses strict JSON (no comments, trailing commas, trailing tokens, or duplicate keys on root/choice/message), requires exactly one choice with non-empty string `message.content`, rejects `delta`, legacy `text`, non-`assistant` role, tool/function calls (`TOOL_CALLS_REJECTED`), truncation `finish_reason: "length"` (`RESPONSE_TRUNCATED`), and other non-`stop` `finish_reason` values when present (`INVALID_RESPONSE`).
  - Rejects responses echoing the credential (exact, case-shifted, JSON-unescaped, or URL-escaped) with `SECRET_LEAK_DETECTED` and `Content = null`, and logs only fixed codes and latency when an optional `ILogger<AiCompletionGateway>` is supplied.

### Tests (`multiplayer/server/tests/Trpg.Multiplayer.Api.Tests/Ai/Gateway/`)
- `AiCompletionGatewayTests.cs` (injected fake `HttpMessageHandler`, `IHttpClientFactory`, `IHostAddressResolver`/`IAiEndpointPolicy`, and recording `ILogger<AiCompletionGateway>`; zero real network, zero real credentials, zero `IRoomCredentialStore` access):
  1. `CompleteAsync_SendsNonStreamingOpenAiCompatibleRequestAndReturnsContent` (Theory: `deepseek`, `openai-compatible` — request headers, dedicated client name, non-streaming JSON body without tools or credential, typed roles, raw content return, redacted `ToString()`, safe logs)
  2. `CompleteAsync_AcceptsValidOptionalProviderFields` (Theory: `finish_reason: "stop"` with `tool_calls: null`/`[]`, `refusal: null`, or omitted optional fields)
  3. `HttpClientFactory_ConfiguresHardenedHandlerAndBoundedClient` (Fact: verifies `SocketsHttpHandler` and `HttpClient` hardening flags and bounds)
  4. `CompleteAsync_RejectsInvalidConfigurationProviderModelAndCredentialBeforePolicyOrHttp` (Theory: unsupported providers, invalid models, missing/blank/header-unsafe credentials rejected with zero policy/HTTP calls)
  5. `CompleteAsync_RejectsOversizedModelAndCredentialBeforePolicyOrHttp` (Fact: null config/request and oversized model/credential rejected before policy/HTTP)
  6. `CompleteAsync_RejectsInvalidOrOversizedMessagesBeforePolicyOrHttp` (Fact: empty list, blank content, invalid role, missing user prompt, invalid `MaxTokens`/`Temperature`, message count/UTF-8 byte/total byte/JSON expansion caps)
  7. `CompleteAsync_RejectsDeniedEndpointBeforeHttpSend` (Theory: `http://`, localhost, loopback/private/link-local/ULA IPs, `UserInfo`, DNS resolving to private IP, DNS failure — zero HTTP calls)
  8. `CompleteAsync_EnforcesHttpsAndSanitizesCustomPolicyResultsBeforeHttpSend` (Fact: rejects non-HTTPS or `UserInfo` URI even from custom policy; sanitizes raw custom policy rejection codes)
  9. `CompleteAsync_MapsAuthRateLimitHttpAndRedirectErrorsWithoutRetryOrLeak` (Theory: `401`, `403`, `429`, `500`, `502`, `503`, `301`, `302`, `307`, `308` — single call/no retry and zero leak of secret, raw error body, response headers, or endpoint)
  10. `CompleteAsync_MapsNetworkTimeoutAndCancellationWithoutRetryOrExceptionLeak` (Fact: `HttpRequestException`, mid-stream `IOException`, real bounded timeout, pre-canceled token, mid-flight cancellation — no retry, zero exception/secret leak)
  11. `CompleteAsync_RejectsMalformedNonStopAndToolCallResponsesWithoutRetry` (Theory: malformed JSON, non-object, 0/2 choices, legacy `text`, streaming `delta`, null/empty/array content, wrong role, refusal, duplicate keys, trailing tokens/commas, comments, `length` truncation, `tool_calls`/`function_call` — single call/no retry)
  12. `CompleteAsync_RejectsInvalidUtf8BomAndNonJsonContentTypes` (Fact: invalid UTF-8 bytes, UTF-8 BOM, `text/event-stream`, non-UTF-8 charset)
  13. `CompleteAsync_EnforcesResponseSizeCapForDeclaredLengthChunkedAndExactBoundary` (Fact: declared oversized `Content-Length` rejected without stream read, oversized chunked stream stops early with `RESPONSE_TOO_LARGE`, exact boundary chunked payload succeeds)
  14. `CompleteAsync_RejectsCredentialEchoInReturnedContentWithoutLeak` (Theory: exact, case-shifted, JSON `\u`-escaped, and URL-escaped credential echoes rejected with `SECRET_LEAK_DETECTED` and `Content = null`)

## Residual Security Gate Before Runtime Wiring (Intentional Isolation)

`IAiCompletionGateway` and `AiCompletionGateway` are **intentionally NOT registered in `Program.cs`** and remain completely unreachable from runtime, HTTP routes, SignalR hubs, and gameplay flows in Phase 3C.

Before final integration wires this gateway into DI or invokes it from any runtime coordinator:
1. **Connection-time endpoint protection (DNS rebinding defense)**: Pre-request `IAiEndpointPolicy.ValidateAsync` resolves DNS before `HttpClient.SendAsync`, which does **not** by itself prevent DNS rebinding (TOCTOU window where DNS resolves to a public IP during policy validation and rebinds to a loopback/private/link-local IP when `SocketsHttpHandler` opens the TCP socket). Final integration MUST attach a `SocketsHttpHandler.ConnectCallback` that resolves and validates the target IP address(es) against the blocked-address policy immediately before connecting the socket (and connects directly to the validated IP while preserving TLS SNI/certificate hostname validation).
2. **Secure DI registration**: Register the dedicated named client `AiCompletionGatewayHttpClientFactory.HttpClientName` (`"ai-completion-gateway"`) using `AiCompletionGatewayHttpClientFactory.ConfigureHttpClient` and the connection-time-protected primary handler from `AiCompletionGatewayHttpClientFactory.CreatePrimaryHandler`, plus `IAiCompletionGateway -> AiCompletionGateway`.
3. **Caller-side boundaries (Phase 3B/3D)**: Callers must source `RoomAiConfiguration` and ephemeral credentials solely from server-owned stores, treat returned `Content` as untrusted private text until Phase 3D validation succeeds, and enforce per-room concurrency/rate controls outside this transport adapter.

## Pending Parent Validation

- `dotnet build` (`multiplayer/server`) — **pending parent validation**
- `dotnet test` (`multiplayer/server`, including `Trpg.Multiplayer.Api.Tests.Ai.Gateway.AiCompletionGatewayTests`) — **pending parent validation**
- `dotnet format --verify-no-changes` (`multiplayer/server`) — **pending parent validation**
- Scope/diff/UTF-8 audit confirming only the 4 new files above exist and no existing files changed — **pending parent validation**

## Independent lane verification (2026-12-01)

Parent fixed CS0117: SocketsHttpHandler has no UseDefaultCredentials property; Credentials=null, DefaultProxyCredentials=null, PreAuthenticate=false, UseProxy=false and corresponding assertions remain. Build 0 warnings/errors, server 670/670 and format passed. All HTTP tests use fake handlers; no real provider call. No DI/runtime connection until connection-time DNS/IP protection, secure registration and caller-side boundaries are implemented.

Evidence: %LOCALAPPDATA%/trpg-phase3c-gateway-runs/20261201-171946-parent-regression.txt
