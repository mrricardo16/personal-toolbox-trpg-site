# Phase 3H Delivery Report — Secure Real-Model AI Transport Lane

- **Date**: 2026-12-02
- **Branch**: `delivery/phase-3h-transport`
- **Baseline**: `1efb5cd8a9a16f88e0287d0b0f55f1a7b21ff5f7`
- **Scope**: Isolated Phase 3H secure outbound AI transport lane (.NET 8 / C# 12) only.
- **Validation Status**: **Pending parent validation** (no shell commands, `dotnet build`, `dotnet test`, `dotnet format --verify-no-changes`, real provider/network calls, or Git commit/push were executed in this lane; no PASS claimed).

## Owned Files Modified & Added

Only authorized Phase 3H transport paths were created or updated. `Program.cs`, HTTP/SignalR APIs, runtime/gameplay/state/client code, fixtures, and `.csproj` dependencies were NOT modified.

### Server (`multiplayer/server/src/Trpg.Multiplayer.Api/`)
- `Ai/Transport/AiEndpointAddressPolicy.cs` (new)
  - Shared allowlist-style URI, host, `Host`-header, and IP address predicate used identically by preflight `AiEndpointPolicy` and connection-time `SecureAiTransportConnector`.
  - Enforces absolute `https` scheme only (no HTTP downgrade), empty `UserInfo`, clean raw authority (rejecting `@`, `%`, `\`, whitespace, and control characters to block empty-userinfo and percent/zone-ID smuggling), valid port (`1..65535`), and non-local hostnames (rejecting single-label hostnames, `localhost`, `*.localhost`, `local`/`*.local`, `localdomain`/`*.localdomain`, `internal`/`*.internal`, `home.arpa`/`*.home.arpa`, malformed brackets, and trailing-dot IP literals).
  - Enforces supported address family allowlist (`InterNetwork`, `InterNetworkV6` only), rejects scoped IPv6 addresses (`ScopeId != 0`), rejects IPv4-mapped IPv6 (`::ffff:0:0/96`), and allows only public unicast addresses:
    - **IPv4**: outer unicast allowlist `1.0.0.0`–`223.255.255.255` (excluding `0.0.0.0/8`, `224.0.0.0/4` multicast, `240.0.0.0/4` reserved, and `255.255.255.255/32`), minus RFC 6890 non-public allocations (`10.0.0.0/8`, `100.64.0.0/10` CGNAT, `127.0.0.0/8` loopback, `169.254.0.0/16` link-local/metadata, `172.16.0.0/12`, `192.0.0.0/24` IETF protocol, `192.0.2.0/24` TEST-NET-1 doc, `192.31.196.0/24` AS112, `192.52.193.0/24` AMT, `192.88.99.0/24` 6to4 relay transition, `192.168.0.0/16`, `192.175.48.0/24` Direct Delegation AS112, `198.18.0.0/15` benchmark, `198.51.100.0/24` TEST-NET-2 doc, and `203.0.113.0/24` TEST-NET-3 doc).
    - **IPv6**: outer IANA Global Unicast allowlist `2000::/3` (automatically rejecting `::/128`, `::1/128`, `::ffff:0:0/96` IPv4-mapped, `::ffff:0:0:0/96` IPv4-translated, `::/96` deprecated IPv4-compatible, `64:ff9b::/96` and `64:ff9b:1::/48` NAT64 transition, `100::/64` discard, `fc00::/7` ULA private, `fe80::/10` link-local, `fec0::/10` site-local, `ff00::/8` multicast, and unallocated space), minus special blocks inside `2000::/3`: `2001::/23` (Teredo `2001::/32`, Benchmarking `2001:2::/48`, AMT `2001:3::/32`, AS112-v6 `2001:4:112::/48`, ORCHID `2001:10::/28`, ORCHIDv2 `2001:20::/28`, DRIP `2001:30::/28`), `2001:db8::/32` documentation, `2002::/16` 6to4 transition, `2620:4f:8000::/48` AS112, and `3fff::/20` RFC 9637 documentation.
  - Rejects null, empty, or mixed public/private address sets via `AreAllAllowedPublicAddresses`.
- `Ai/Transport/SecureAiTransportConnector.cs` (new)
  - Defines internal test seam `ISecureSocketDialer` (`ValueTask<Stream> ConnectAsync(IPEndPoint remoteEndPoint, CancellationToken cancellationToken)`) taking only a validated literal `IPEndPoint` (making a second DNS lookup structurally impossible).
  - Implements `DefaultSecureSocketDialer` re-validating `IsAllowedPublicAddress(remoteEndPoint.Address)`, creating a TCP `Socket` with `NoDelay = true`, connecting only via `Socket.ConnectAsync(IPEndPoint, CancellationToken)`, disposing failed or canceled sockets unconditionally, and returning `new NetworkStream(socket, ownsSocket: true)`. Includes an internal socket/connect test seam for offline disposal proof.
  - Implements `AiTransportPolicyException : HttpRequestException` carrying only fixed sanitized failure codes (`ENDPOINT_REJECTED` / `DNS_RESOLUTION_FAILED`) and messages (zero host, IP, URL, or secret detail), with `TryFind` unwrapping `SocketsHttpHandler` wrapper exceptions.
  - Implements `SecureAiTransportConnector.ConnectAsync(SocketsHttpConnectionContext, CancellationToken)` / `ConnectCoreAsync(DnsEndPoint?, HttpRequestMessage?, CancellationToken)`:
    - Validates `InitialRequestMessage`, absolute HTTPS `RequestUri`, `Host`-header equality (preventing cross-host forwarding), and strict `DnsEndPoint` host/port binding to `RequestUri`.
    - Enforces linked bounded connect timeout and caller cancellation, disposing any returned stream on post-connect cancellation race.
    - For literal public IPv4/IPv6 endpoints, dials the validated literal `IPEndPoint` without DNS resolution.
    - For hostnames, resolves **exactly once per physical connect** via injectable `IHostAddressResolver`, rejects empty/failed results (`DNS_RESOLUTION_FAILED`) or any mixed/non-public IP (`ENDPOINT_REJECTED`) before dialing, deduplicates validated public IPs, and dials only literal `IPEndPoint` instances without re-resolving DNS.
    - Leaves `SocketsHttpHandler` TLS SNI and default certificate/hostname verification untouched (`SslOptions.RemoteCertificateValidationCallback == null`).
- `Ai/Transport/SecureAiTransportServiceCollectionExtensions.cs` (new)
  - Defines `internal static IServiceCollection AddSecureAiTransport(this IServiceCollection services)` in namespace `Trpg.Multiplayer.Api.Ai.Transport`.
  - Registers both named clients with hardened `SocketsHttpHandler` + `ConnectCallback` + `.RemoveAllLoggers()` (suppressing default `HttpClient` URL/header/exception logging):
    - `AiConnectionTester.HttpClientName` (`"ai-connection-test"`): `Timeout = AiConnectionTester.ConnectionTimeout` (10s), `MaxResponseContentBufferSize = AiConnectionTester.MaxResponseBytes` (64 KiB), `Accept: application/json`, `ConnectTimeout = AiConnectionTester.ConnectionTimeout`.
    - `AiCompletionGateway.HttpClientName` (`"ai-completion-gateway"`): configured via `AiCompletionGatewayHttpClientFactory.ConfigureHttpClient` (`RequestTimeout = 30s`, `MaxResponseBytes = 64 KiB`, `Accept: application/json`) and `ConnectTimeout = DefaultConnectTimeout` (10s).
  - Registers `IAiCompletionGateway` as singleton via explicit factory invoking the internal `AiCompletionGateway` constructor using existing singleton `IAiEndpointPolicy` and `IHostAddressResolver` from `Program.cs` (no duplicate `IAiEndpointPolicy` or `IHostAddressResolver` registration).
- `Ai/AiEndpointPolicy.cs` (modified)
  - Preserves public `DnsHostAddressResolver` and `AiEndpointPolicy(IHostAddressResolver)` signatures and delegates URI/host/IP checks to shared `AiEndpointAddressPolicy`.
- `Ai/Gateway/AiCompletionGatewayHttpClientFactory.cs` (modified)
  - Preserves `CreatePrimaryHandler(TimeSpan? connectTimeout = null)` with default secure `DnsHostAddressResolver` and `ConnectCallback`, and adds overload `CreatePrimaryHandler(IHostAddressResolver addressResolver, TimeSpan? connectTimeout = null, ISecureSocketDialer? socketDialer = null)`.
  - Maintains `AllowAutoRedirect = false`, `UseProxy = false`, `Proxy = null`, `UseCookies = false`, `PreAuthenticate = false`, `Credentials = null`, `DefaultProxyCredentials = null`, `AutomaticDecompression = DecompressionMethods.None`, bounded `ConnectTimeout`, bounded `PooledConnectionLifetime` (2 min), attached `ConnectCallback`, and untouched default `SslOptions`.
- `Ai/Gateway/AiCompletionGateway.cs` (modified)
  - Unwraps `AiTransportPolicyException` from `HttpRequestException` so connect-time policy/DNS blocks map cleanly to `ENDPOINT_REJECTED` / `DNS_RESOLUTION_FAILED` without logging exceptions, endpoints, or secrets.
  - Extends `ContainsCredentialEcho` to decode nested JSON string escapes (`\uXXXX`, `\/`, `\\`, `\"`, etc., up to two passes) and percent-encoded variants (`Uri.UnescapeDataString`) so nested JSON-escaped or percent-encoded secret echoes in `message.content` fail closed with `SECRET_LEAK_DETECTED`.

### Tests (`multiplayer/server/tests/Trpg.Multiplayer.Api.Tests/`)
- `Ai/Transport/AiEndpointAddressPolicyTests.cs` (new)
  1. `IsAllowedPublicAddress_AllowsPublicUnicastIpv4AndIpv6` (Theory: 14 public IPv4/IPv6 boundary and provider-space addresses)
  2. `IsAllowedPublicAddress_RejectsNonPublicAndSpecialPurposeAddresses` (Theory: 55 non-public/special-purpose IPv4 and IPv6 addresses covering unspecified, RFC 1918 private, CGNAT, loopback, link-local/metadata, IETF protocol, TEST-NET-1/2/3 documentation, AS112, AMT, 6to4 relay, benchmark, multicast, reserved/broadcast, IPv4-mapped IPv6 private and public, IPv4-translated, NAT64, discard, Teredo, ORCHID/ORCHIDv2/DRIP, IPv6 documentation `2001:db8::/32` and `3fff::/20`, 6to4 `2002::/16`, ULA, site-local, and unallocated space)
  3. `IsAllowedPublicAddress_RejectsNullScopedAddressesAndUnsupportedAddressFamilies` (Fact: null, scoped link-local and global IPv6 `ScopeId != 0`, and unsupported `AddressFamily` values)
  4. `AreAllAllowedPublicAddresses_RejectsNullEmptyAndMixedLists` (Fact: null, empty, mixed public+private, mixed public+IPv4-mapped, mixed public+documentation vs pure public dual-stack)
  5. `AiEndpointPolicy_PreflightRejectsUnsafeEndpointsBeforeDns` (Theory: 23 unsafe URIs — HTTP, userinfo, empty userinfo `@`, `localhost`/`*.localhost`/`localhost.`, `.local`, `.internal`, `.localdomain`, `.home.arpa`, single-label hosts, scoped `%25` IPv6, IPv4-mapped literals, shortened/decimal loopback `127.1`/`2130706433`, CGNAT, doc, benchmark, transition literals — asserting zero DNS calls)
  6. `AiEndpointPolicy_PreflightRejectsMixedAndEmptyDnsAndAllowsPublicTargets` (Fact: mixed/mapped/empty DNS rejections plus public IPv4, IPv6, dual-stack, and literal IPv4/IPv6 allowances)
- `Ai/Transport/SecureAiTransportTests.cs` (new — fake resolver and injectable dialer/stream only, zero real network)
  1. `GatewayWithSecureTransport_BlocksDnsRebindingToPrivateOrSpecialIpBeforeDialing` (Theory: 11 rebound targets including loopback, RFC 1918, metadata, CGNAT, `::1`, `::ffff:127.0.0.1`, `::ffff:93.184.216.34`, link-local, ULA, documentation, 6to4 — preflight passes on public IP, connect-time rebind blocks before dial with `ENDPOINT_REJECTED` and zero leaked logs)
  2. `GatewayWithSecureTransport_BlocksMixedPublicAndPrivateDnsRebindBeforeDialing` (Fact: mixed public + metadata IP at connect time rejected before dialing)
  3. `GatewayWithSecureTransport_BlocksEmptyDnsAtConnectTimeBeforeDialing` (Fact: empty connect-time DNS rejected with `DNS_RESOLUTION_FAILED` before dialing)
  4. `ConnectionTesterWithSecureTransport_BlocksDnsRebindingWithoutDialingOrLeakingSecret` (Fact: `AiConnectionTester` named client blocks DNS rebinding before dial, returns sanitized `NETWORK_ERROR`, leaks no secret/URL)
  5. `SocketsHttpHandler_ResolvesOnceAndPinsValidatedPublicIpv4OrIpv6Literal` (Theory: real `SocketsHttpHandler` resolves once and dials pinned public IPv4 `:443` and IPv6 `:8443` literal `IPEndPoint`)
  6. `SocketsHttpHandler_RejectsHttpDowngradeUserInfoAndCrossHostHeaderBeforeDnsOrDial` (Fact: HTTP scheme, `UserInfo`, mismatched `Host` header host, and mismatched `Host` header port all rejected with zero DNS/dial calls)
  7. `Connector_EnforcesHostPortBindingSingleResolutionFailoverAndLiteralIps` (Fact: multi-IP failover after a single DNS lookup without second lookup; rejects mismatched `DnsEndPoint` host/port or null `InitialRequestMessage`; pins public IPv6 literal without DNS)
  8. `Connector_RespectsCancellationTimeoutAndDisposesStreamOnPostConnectCancellationRace` (Fact: pre-canceled token, bounded connect timeout, and immediate stream disposal on post-connect cancellation race)
  9. `DefaultSecureSocketDialer_DisposesSocketOnFailureAndCancellationAndRejectsNonPublicIp` (Fact: rejects non-public IP before socket creation; verifies `Socket.SafeHandle.IsClosed` on both `SocketException` and `OperationCanceledException` without real network)
  10. `CreatePrimaryHandler_AttachesSecureConnectCallbackAndKeepsDefaultTlsValidation` (Fact: verifies `ConnectCallback != null`, `SslOptions.RemoteCertificateValidationCallback == null`, and all hardening flags)
  11. `AddSecureAiTransport_RegistersBothNamedClientsGatewayAndRemovesHttpClientLoggersWithoutDuplicatePolicy` (Fact: verifies both named clients, timeouts/buffer limits/headers, singleton `IAiCompletionGateway`, single `IAiEndpointPolicy`/`IHostAddressResolver` descriptors with no duplicates, and zero `System.Net.Http.HttpClient.*` or secret/URL log entries at `LogLevel.Trace`)
- `Ai/Gateway/AiCompletionGatewayTests.cs` (modified — additive only; all 14 existing fake-handler tests preserved)
  - Extended `HttpClientFactory_ConfiguresHardenedHandlerAndBoundedClient` to assert `ConnectCallback != null` and `SslOptions.RemoteCertificateValidationCallback == null`.
  - Extended `CompleteAsync_RejectsCredentialEchoInReturnedContentWithoutLeak` with nested JSON `\u0054` escape, nested JSON `\/` escaped slash, and `%54` percent-encoded unreserved-character secret echo cases.

## Parent Integration & Verification Checklist (Pending Parent Validation)

1. After merging this lane, parent removes the legacy `AddHttpClient(AiConnectionTester.HttpClientName, ...)` block from `Program.cs` and calls `builder.Services.AddSecureAiTransport();` (retaining existing singleton `IHostAddressResolver` and `IAiEndpointPolicy` registrations).
2. Run `dotnet build` in `multiplayer/server` (expect 0 warnings, 0 errors).
3. Run `dotnet test` in `multiplayer/server` (including `AiEndpointAddressPolicyTests`, `SecureAiTransportTests`, `AiCompletionGatewayTests`, `AiConnectionTestTests`, and full existing suite; zero real network / zero credentialed calls).
4. Run `dotnet format --verify-no-changes` in `multiplayer/server`.
5. Run UTF-8, diff/scope, and protected-file audit before committing/merging.

## Independent parent verification (2026-12-02)

Reviewed pinned-IP connector, resolver/address checks, default TLS validation, no redirects/proxy/cookies/default credentials, both named-client registrations and suppressed HTTP client logging. Parent replaced three filtered Assert.Single calls and one Assert.Empty filter with equivalent analyzer-approved assertions. Build 0 warnings/errors, server 985/985, format PASS. Evidence: %LOCALAPPDATA%/trpg-phase3h-transport-runs/20261202-110927-parent-regression.txt. Real provider and Program wiring remain unverified; this isolated branch is not the runtime release.
