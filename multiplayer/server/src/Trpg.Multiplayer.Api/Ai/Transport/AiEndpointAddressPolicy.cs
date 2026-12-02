using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace Trpg.Multiplayer.Api.Ai.Transport;

internal static class AiEndpointAddressPolicy
{
    private static readonly string[] ProhibitedHostSuffixes =
    [
        ".localhost",
        ".local",
        ".localdomain",
        ".internal",
        ".home.arpa"
    ];

    private static readonly string[] ProhibitedExactHosts =
    [
        "localhost",
        "local",
        "localdomain",
        "internal",
        "home.arpa"
    ];

    internal static bool IsSupportedAddressFamily(AddressFamily addressFamily) =>
        addressFamily is AddressFamily.InterNetwork or AddressFamily.InterNetworkV6;

    internal static bool IsAllowedPublicAddress(IPAddress? address)
    {
        if (address is null || !IsSupportedAddressFamily(address.AddressFamily))
        {
            return false;
        }

        return address.AddressFamily switch
        {
            AddressFamily.InterNetwork => IsAllowedPublicIpv4(address),
            AddressFamily.InterNetworkV6 => IsAllowedPublicIpv6(address),
            _ => false
        };
    }

    internal static bool AreAllAllowedPublicAddresses(IReadOnlyList<IPAddress>? addresses)
    {
        if (addresses is null || addresses.Count == 0)
        {
            return false;
        }

        foreach (var address in addresses)
        {
            if (!IsAllowedPublicAddress(address))
            {
                return false;
            }
        }

        return true;
    }

    internal static bool TryValidateEndpointUri(
        string? endpoint,
        [NotNullWhen(true)] out Uri? uri,
        out string normalizedHost)
    {
        uri = null;
        normalizedHost = string.Empty;

        if (string.IsNullOrWhiteSpace(endpoint))
        {
            return false;
        }

        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var parsed))
        {
            return false;
        }

        if (!TryValidateRequestUri(parsed, out normalizedHost))
        {
            return false;
        }

        uri = parsed;
        return true;
    }

    internal static bool TryValidateRequestUri(Uri? uri, out string normalizedHost)
    {
        normalizedHost = string.Empty;

        if (uri is null
            || !uri.IsAbsoluteUri
            || !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            || !string.IsNullOrEmpty(uri.UserInfo)
            || uri.Port is < 1 or > 65535
            || HasUnsafeRawAuthority(uri))
        {
            return false;
        }

        var candidateHost = uri.HostNameType == UriHostNameType.IPv6
            ? uri.DnsSafeHost
            : uri.IdnHost;

        if (string.IsNullOrWhiteSpace(candidateHost)
            || uri.Host.Contains('%', StringComparison.Ordinal)
            || uri.DnsSafeHost.Contains('%', StringComparison.Ordinal))
        {
            return false;
        }

        return TryNormalizeConnectHost(candidateHost, out normalizedHost);
    }

    internal static bool TryNormalizeConnectHost(string? host, out string normalizedHost)
    {
        normalizedHost = string.Empty;

        if (string.IsNullOrWhiteSpace(host))
        {
            return false;
        }

        foreach (var ch in host)
        {
            if (char.IsWhiteSpace(ch)
                || char.IsControl(ch)
                || ch is '%' or '@' or '/' or '\\')
            {
                return false;
            }
        }

        var candidate = host;
        var wasBracketed = false;
        if (candidate[0] == '[' || candidate[^1] == ']')
        {
            if (candidate.Length < 3 || candidate[0] != '[' || candidate[^1] != ']')
            {
                return false;
            }

            candidate = candidate[1..^1];
            wasBracketed = true;
        }

        if (candidate.Contains('[', StringComparison.Ordinal)
            || candidate.Contains(']', StringComparison.Ordinal))
        {
            return false;
        }

        if (wasBracketed)
        {
            if (!TryParseStrictIpLiteral(candidate, out var bracketedIp)
                || bracketedIp.AddressFamily != AddressFamily.InterNetworkV6
                || !IsAllowedPublicAddress(bracketedIp))
            {
                return false;
            }

            normalizedHost = bracketedIp.ToString();
            return true;
        }

        if (TryParseStrictIpLiteral(candidate, out var literalIp))
        {
            if (!IsAllowedPublicAddress(literalIp))
            {
                return false;
            }

            normalizedHost = literalIp.ToString();
            return true;
        }

        if (candidate.EndsWith('.'))
        {
            candidate = candidate[..^1];
            if (TryParseStrictIpLiteral(candidate, out _))
            {
                return false;
            }
        }

        if (string.IsNullOrEmpty(candidate))
        {
            return false;
        }

        if (candidate.Contains(':', StringComparison.Ordinal)
            || candidate.StartsWith('.')
            || candidate.EndsWith('.')
            || candidate.Contains("..", StringComparison.Ordinal))
        {
            return false;
        }

        if (IsProhibitedHostName(candidate))
        {
            return false;
        }

        normalizedHost = candidate.ToLowerInvariant();
        return true;
    }

    internal static bool TryParseStrictIpLiteral(string? host, [NotNullWhen(true)] out IPAddress? address)
    {
        address = null;

        if (string.IsNullOrWhiteSpace(host) || host.Contains('%', StringComparison.Ordinal))
        {
            return false;
        }

        var candidate = host;
        if (candidate.Length >= 3 && candidate[0] == '[' && candidate[^1] == ']')
        {
            candidate = candidate[1..^1];
        }

        if (!IPAddress.TryParse(candidate, out var parsed))
        {
            return false;
        }

        if (parsed.AddressFamily == AddressFamily.InterNetworkV6 && parsed.ScopeId != 0)
        {
            return false;
        }

        address = parsed;
        return true;
    }

    internal static bool HostsMatch(string leftNormalizedHost, string rightNormalizedHost)
    {
        if (TryParseStrictIpLiteral(leftNormalizedHost, out var leftIp)
            && TryParseStrictIpLiteral(rightNormalizedHost, out var rightIp)
            && leftIp is not null
            && rightIp is not null)
        {
            return leftIp.Equals(rightIp);
        }

        return string.Equals(leftNormalizedHost, rightNormalizedHost, StringComparison.OrdinalIgnoreCase);
    }

    internal static bool ValidateRequestHostHeader(
        HttpRequestMessage request,
        Uri requestUri,
        string normalizedRequestHost)
    {
        var hostHeader = request.Headers.Host;
        if (string.IsNullOrEmpty(hostHeader))
        {
            return true;
        }

        if (!TryParseHostHeader(hostHeader, out var headerHost, out var headerPort))
        {
            return false;
        }

        if (!HostsMatch(normalizedRequestHost, headerHost))
        {
            return false;
        }

        if (headerPort.HasValue)
        {
            return headerPort.Value == requestUri.Port;
        }

        return requestUri.Port == 443;
    }

    private static bool TryParseHostHeader(
        string hostHeader,
        out string normalizedHost,
        out int? port)
    {
        normalizedHost = string.Empty;
        port = null;

        if (string.IsNullOrWhiteSpace(hostHeader))
        {
            return false;
        }

        foreach (var ch in hostHeader)
        {
            if (char.IsWhiteSpace(ch) || char.IsControl(ch))
            {
                return false;
            }
        }

        string rawHost;
        if (hostHeader[0] == '[')
        {
            var closingIndex = hostHeader.IndexOf(']');
            if (closingIndex <= 1)
            {
                return false;
            }

            rawHost = hostHeader[..(closingIndex + 1)];
            if (closingIndex + 1 < hostHeader.Length)
            {
                if (hostHeader[closingIndex + 1] != ':'
                    || !TryParsePort(hostHeader[(closingIndex + 2)..], out var parsedPort))
                {
                    return false;
                }

                port = parsedPort;
            }
        }
        else
        {
            var colonIndex = hostHeader.IndexOf(':');
            if (colonIndex < 0)
            {
                rawHost = hostHeader;
            }
            else
            {
                if (hostHeader.IndexOf(':', colonIndex + 1) >= 0
                    || !TryParsePort(hostHeader[(colonIndex + 1)..], out var parsedPort))
                {
                    return false;
                }

                rawHost = hostHeader[..colonIndex];
                port = parsedPort;
            }
        }

        return TryNormalizeConnectHost(rawHost, out normalizedHost);
    }

    private static bool TryParsePort(string value, out int port)
    {
        port = 0;
        return !string.IsNullOrEmpty(value)
            && int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out port)
            && port is >= 1 and <= 65535;
    }

    private static bool HasUnsafeRawAuthority(Uri uri)
    {
        var raw = uri.OriginalString;
        if (string.IsNullOrEmpty(raw))
        {
            return false;
        }

        var schemeEnd = raw.IndexOf("://", StringComparison.Ordinal);
        if (schemeEnd < 0)
        {
            return true;
        }

        var authorityStart = schemeEnd + 3;
        var authorityEnd = raw.IndexOfAny(['/', '?', '#'], authorityStart);
        var authority = authorityEnd < 0
            ? raw.AsSpan(authorityStart)
            : raw.AsSpan(authorityStart, authorityEnd - authorityStart);

        if (authority.IsEmpty)
        {
            return true;
        }

        foreach (var ch in authority)
        {
            if (ch is '@' or '%' or '\\' || char.IsWhiteSpace(ch) || char.IsControl(ch))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsProhibitedHostName(string host)
    {
        if (!host.Contains('.', StringComparison.Ordinal))
        {
            return true;
        }

        foreach (var exact in ProhibitedExactHosts)
        {
            if (host.Equals(exact, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        foreach (var suffix in ProhibitedHostSuffixes)
        {
            if (host.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsAllowedPublicIpv4(IPAddress address)
    {
        if (IPAddress.IsLoopback(address))
        {
            return false;
        }

        Span<byte> bytes = stackalloc byte[4];
        if (!address.TryWriteBytes(bytes, out var written) || written != 4)
        {
            return false;
        }

        var b0 = bytes[0];
        var b1 = bytes[1];
        var b2 = bytes[2];

        // Allowlist outer unicast boundary: 1.0.0.0 - 223.255.255.255.
        // Rejects 0.0.0.0/8 ("this network"), 224.0.0.0/4 (multicast),
        // 240.0.0.0/4 (reserved for future use), and 255.255.255.255/32 (broadcast).
        if (b0 is < 1 or > 223)
        {
            return false;
        }

        // Reject all IANA non-public special-purpose IPv4 unicast allocations (RFC 6890 + updates):
        // 10.0.0.0/8 (private), 100.64.0.0/10 (CGNAT), 127.0.0.0/8 (loopback),
        // 169.254.0.0/16 (link-local/metadata), 172.16.0.0/12 (private),
        // 192.0.0.0/24 (IETF protocol assignments), 192.0.2.0/24 (TEST-NET-1 documentation),
        // 192.31.196.0/24 (AS112-v4), 192.52.193.0/24 (AMT),
        // 192.88.99.0/24 (6to4 relay anycast transition), 192.168.0.0/16 (private),
        // 192.175.48.0/24 (Direct Delegation AS112), 198.18.0.0/15 (benchmarking),
        // 198.51.100.0/24 (TEST-NET-2 documentation), 203.0.113.0/24 (TEST-NET-3 documentation).
        if (b0 == 10
            || (b0 == 100 && (b1 & 0xC0) == 64)
            || b0 == 127
            || (b0 == 169 && b1 == 254)
            || (b0 == 172 && (b1 & 0xF0) == 16)
            || (b0 == 192 && b1 == 0 && b2 == 0)
            || (b0 == 192 && b1 == 0 && b2 == 2)
            || (b0 == 192 && b1 == 31 && b2 == 196)
            || (b0 == 192 && b1 == 52 && b2 == 193)
            || (b0 == 192 && b1 == 88 && b2 == 99)
            || (b0 == 192 && b1 == 168)
            || (b0 == 192 && b1 == 175 && b2 == 48)
            || (b0 == 198 && (b1 & 0xFE) == 18)
            || (b0 == 198 && b1 == 51 && b2 == 100)
            || (b0 == 203 && b1 == 0 && b2 == 113))
        {
            return false;
        }

        return true;
    }

    private static bool IsAllowedPublicIpv6(IPAddress address)
    {
        if (address.ScopeId != 0
            || address.IsIPv4MappedToIPv6
            || IPAddress.IsLoopback(address))
        {
            return false;
        }

        Span<byte> bytes = stackalloc byte[16];
        if (!address.TryWriteBytes(bytes, out var written) || written != 16)
        {
            return false;
        }

        // Allowlist outer boundary: IANA Global Unicast 2000::/3 only.
        // Automatically rejects ::/128, ::1/128, ::ffff:0:0/96 (IPv4-mapped),
        // ::ffff:0:0:0/96 (IPv4-translated), ::/96 (deprecated IPv4-compatible),
        // 64:ff9b::/96 & 64:ff9b:1::/48 (NAT64 transition), 100::/64 (discard),
        // fc00::/7 (ULA private), fe80::/10 (link-local), fec0::/10 (site-local),
        // ff00::/8 (multicast), and all unallocated space.
        if ((bytes[0] & 0xE0) != 0x20)
        {
            return false;
        }

        // Reject special-purpose / transition / documentation / benchmark blocks inside 2000::/3:
        // 2001::/23 (IETF protocol assignments: Teredo 2001::/32, Benchmarking 2001:2::/48,
        //            AMT 2001:3::/32, AS112-v6 2001:4:112::/48, ORCHID 2001:10::/28,
        //            ORCHIDv2 2001:20::/28, DRIP 2001:30::/28),
        // 2001:db8::/32 (documentation),
        // 2002::/16 (6to4 transition),
        // 2620:4f:8000::/48 (Direct Delegation AS112),
        // 3fff::/20 (RFC 9637 documentation).
        if ((bytes[0] == 0x20 && bytes[1] == 0x01 && (bytes[2] & 0xFE) == 0x00)
            || (bytes[0] == 0x20 && bytes[1] == 0x01 && bytes[2] == 0x0D && bytes[3] == 0xB8)
            || (bytes[0] == 0x20 && bytes[1] == 0x02)
            || (bytes[0] == 0x26 && bytes[1] == 0x20 && bytes[2] == 0x00 && bytes[3] == 0x4F && bytes[4] == 0x80 && bytes[5] == 0x00)
            || (bytes[0] == 0x3F && bytes[1] == 0xFF && (bytes[2] & 0xF0) == 0x00))
        {
            return false;
        }

        return true;
    }
}
