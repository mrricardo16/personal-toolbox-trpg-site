using System.Net;
using System.Net.Sockets;
using Trpg.Multiplayer.Api.Ai;
using Trpg.Multiplayer.Api.Ai.Transport;
using Xunit;

namespace Trpg.Multiplayer.Api.Tests.Ai.Transport;

public sealed class AiEndpointAddressPolicyTests
{
    [Theory]
    [InlineData("1.1.1.1")]
    [InlineData("8.8.8.8")]
    [InlineData("93.184.216.34")]
    [InlineData("100.63.255.255")]
    [InlineData("100.128.0.0")]
    [InlineData("172.15.255.255")]
    [InlineData("172.32.0.0")]
    [InlineData("198.17.255.255")]
    [InlineData("198.20.0.0")]
    [InlineData("223.255.255.255")]
    [InlineData("2001:4860:4860::8888")]
    [InlineData("2400:cb00:2048:1::c629:d7a2")]
    [InlineData("2606:4700:4700::1111")]
    [InlineData("2a00:1450:4001:808::200e")]
    public void IsAllowedPublicAddress_AllowsPublicUnicastIpv4AndIpv6(string ipText)
    {
        var address = IPAddress.Parse(ipText);

        Assert.True(AiEndpointAddressPolicy.IsAllowedPublicAddress(address));
    }

    [Theory]
    // IPv4 unspecified, private, CGNAT, loopback, link-local/metadata, protocol, doc, transition, benchmark, multicast, reserved
    [InlineData("0.0.0.0")]
    [InlineData("0.1.2.3")]
    [InlineData("10.0.0.1")]
    [InlineData("10.255.255.254")]
    [InlineData("100.64.0.1")]
    [InlineData("100.127.255.254")]
    [InlineData("127.0.0.1")]
    [InlineData("127.255.255.254")]
    [InlineData("169.254.0.1")]
    [InlineData("169.254.169.254")]
    [InlineData("172.16.0.1")]
    [InlineData("172.31.255.254")]
    [InlineData("192.0.0.1")]
    [InlineData("192.0.2.1")]
    [InlineData("192.31.196.1")]
    [InlineData("192.52.193.1")]
    [InlineData("192.88.99.1")]
    [InlineData("192.168.0.1")]
    [InlineData("192.168.255.254")]
    [InlineData("192.175.48.1")]
    [InlineData("198.18.0.1")]
    [InlineData("198.19.255.254")]
    [InlineData("198.51.100.1")]
    [InlineData("203.0.113.1")]
    [InlineData("224.0.0.1")]
    [InlineData("239.255.255.255")]
    [InlineData("240.0.0.1")]
    [InlineData("255.255.255.255")]
    // IPv6 unspecified, loopback, IPv4-mapped (private & public), IPv4-translated, NAT64, discard,
    // Teredo, benchmark, AMT, ORCHID/ORCHIDv2, documentation, 6to4, ULA, link-local, site-local, multicast, unallocated
    [InlineData("::")]
    [InlineData("::1")]
    [InlineData("::ffff:127.0.0.1")]
    [InlineData("::ffff:10.0.0.1")]
    [InlineData("::ffff:169.254.169.254")]
    [InlineData("::ffff:93.184.216.34")]
    [InlineData("::ffff:0:93.184.216.34")]
    [InlineData("64:ff9b::93.184.216.34")]
    [InlineData("64:ff9b:1::1")]
    [InlineData("100::1")]
    [InlineData("2001::1")]
    [InlineData("2001:0:4136:e378::1")]
    [InlineData("2001:2::1")]
    [InlineData("2001:3::1")]
    [InlineData("2001:10::1")]
    [InlineData("2001:20::1")]
    [InlineData("2001:30::1")]
    [InlineData("2001:db8::1")]
    [InlineData("2002:5db8:d822::1")]
    [InlineData("2620:4f:8000::1")]
    [InlineData("3fff::1")]
    [InlineData("fc00::1")]
    [InlineData("fd00::1")]
    [InlineData("fe80::1")]
    [InlineData("fec0::1")]
    [InlineData("ff02::1")]
    [InlineData("5000::1")]
    public void IsAllowedPublicAddress_RejectsNonPublicAndSpecialPurposeAddresses(string ipText)
    {
        var address = IPAddress.Parse(ipText);

        Assert.False(AiEndpointAddressPolicy.IsAllowedPublicAddress(address));
    }

    [Fact]
    public void IsAllowedPublicAddress_RejectsNullScopedAddressesAndUnsupportedAddressFamilies()
    {
        Assert.False(AiEndpointAddressPolicy.IsAllowedPublicAddress(null));

        var scopedLinkLocal = IPAddress.Parse("fe80::1%1");
        Assert.NotEqual(0L, scopedLinkLocal.ScopeId);
        Assert.False(AiEndpointAddressPolicy.IsAllowedPublicAddress(scopedLinkLocal));

        var scopedGlobal = IPAddress.Parse("2606:4700:4700::1111%1");
        Assert.NotEqual(0L, scopedGlobal.ScopeId);
        Assert.False(AiEndpointAddressPolicy.IsAllowedPublicAddress(scopedGlobal));

        Assert.True(AiEndpointAddressPolicy.IsSupportedAddressFamily(AddressFamily.InterNetwork));
        Assert.True(AiEndpointAddressPolicy.IsSupportedAddressFamily(AddressFamily.InterNetworkV6));
        Assert.False(AiEndpointAddressPolicy.IsSupportedAddressFamily(AddressFamily.Unix));
        Assert.False(AiEndpointAddressPolicy.IsSupportedAddressFamily(AddressFamily.Unspecified));
        Assert.False(AiEndpointAddressPolicy.IsSupportedAddressFamily(AddressFamily.Unknown));
        Assert.False(AiEndpointAddressPolicy.IsSupportedAddressFamily(AddressFamily.NetBios));
    }

    [Fact]
    public void AreAllAllowedPublicAddresses_RejectsNullEmptyAndMixedLists()
    {
        Assert.False(AiEndpointAddressPolicy.AreAllAllowedPublicAddresses(null));
        Assert.False(AiEndpointAddressPolicy.AreAllAllowedPublicAddresses([]));
        Assert.False(AiEndpointAddressPolicy.AreAllAllowedPublicAddresses(
            [IPAddress.Parse("93.184.216.34"), IPAddress.Parse("10.0.0.5")]));
        Assert.False(AiEndpointAddressPolicy.AreAllAllowedPublicAddresses(
            [IPAddress.Parse("93.184.216.34"), IPAddress.Parse("::ffff:93.184.216.34")]));
        Assert.False(AiEndpointAddressPolicy.AreAllAllowedPublicAddresses(
            [IPAddress.Parse("2606:4700:4700::1111"), IPAddress.Parse("2001:db8::1")]));
        Assert.True(AiEndpointAddressPolicy.AreAllAllowedPublicAddresses(
            [IPAddress.Parse("93.184.216.34"), IPAddress.Parse("2606:4700:4700::1111")]));
    }

    [Theory]
    [InlineData("http://api.example.test/v1/chat/completions")]
    [InlineData("https://user:pass@api.example.test/v1/chat/completions")]
    [InlineData("https://@api.example.test/v1/chat/completions")]
    [InlineData("https://localhost/v1/chat/completions")]
    [InlineData("https://localhost./v1/chat/completions")]
    [InlineData("https://sub.localhost/v1/chat/completions")]
    [InlineData("https://service.local/v1/chat/completions")]
    [InlineData("https://metadata.google.internal/v1/chat/completions")]
    [InlineData("https://box.localdomain/v1/chat/completions")]
    [InlineData("https://router.home.arpa/v1/chat/completions")]
    [InlineData("https://metadata/v1/chat/completions")]
    [InlineData("https://[2606:4700:4700::1111%251]/v1/chat/completions")]
    [InlineData("https://[fe80::1%25eth0]/v1/chat/completions")]
    [InlineData("https://[::ffff:93.184.216.34]/v1/chat/completions")]
    [InlineData("https://[::ffff:127.0.0.1]/v1/chat/completions")]
    [InlineData("https://127.1/v1/chat/completions")]
    [InlineData("https://2130706433/v1/chat/completions")]
    [InlineData("https://100.64.0.1/v1/chat/completions")]
    [InlineData("https://192.0.2.1/v1/chat/completions")]
    [InlineData("https://198.18.0.1/v1/chat/completions")]
    [InlineData("https://[2001:db8::1]/v1/chat/completions")]
    [InlineData("https://[2002:5db8:d822::1]/v1/chat/completions")]
    [InlineData("https://[64:ff9b::93.184.216.34]/v1/chat/completions")]
    public async Task AiEndpointPolicy_PreflightRejectsUnsafeEndpointsBeforeDns(string endpoint)
    {
        var resolver = new CountingResolver(_ => [IPAddress.Parse("93.184.216.34")]);
        var policy = new AiEndpointPolicy(resolver);

        var result = await policy.ValidateAsync(endpoint, CancellationToken.None);

        Assert.False(result.IsAllowed);
        Assert.Equal(AiConnectionTestCodes.EndpointRejected, result.Code);
        Assert.Null(result.Uri);
        Assert.Equal(0, resolver.CallCount);
    }

    [Fact]
    public async Task AiEndpointPolicy_PreflightRejectsMixedAndEmptyDnsAndAllowsPublicTargets()
    {
        var resolver = new CountingResolver(host => host switch
        {
            "mixed.example.test" => [IPAddress.Parse("93.184.216.34"), IPAddress.Parse("10.0.0.5")],
            "mapped.example.test" => [IPAddress.Parse("::ffff:93.184.216.34")],
            "empty.example.test" => [],
            "public-v4.example.test" => [IPAddress.Parse("93.184.216.34")],
            "public-v6.example.test" => [IPAddress.Parse("2606:4700:4700::1111")],
            "public-dual.example.test" => [IPAddress.Parse("93.184.216.34"), IPAddress.Parse("2606:4700:4700::1111")],
            _ => []
        });
        var policy = new AiEndpointPolicy(resolver);

        var mixed = await policy.ValidateAsync("https://mixed.example.test/v1/chat/completions", CancellationToken.None);
        Assert.False(mixed.IsAllowed);
        Assert.Equal(AiConnectionTestCodes.EndpointRejected, mixed.Code);

        var mapped = await policy.ValidateAsync("https://mapped.example.test/v1/chat/completions", CancellationToken.None);
        Assert.False(mapped.IsAllowed);
        Assert.Equal(AiConnectionTestCodes.EndpointRejected, mapped.Code);

        var empty = await policy.ValidateAsync("https://empty.example.test/v1/chat/completions", CancellationToken.None);
        Assert.False(empty.IsAllowed);
        Assert.Equal(AiConnectionTestCodes.DnsResolutionFailed, empty.Code);

        var publicV4 = await policy.ValidateAsync("https://public-v4.example.test/v1/chat/completions", CancellationToken.None);
        Assert.True(publicV4.IsAllowed);
        Assert.NotNull(publicV4.Uri);

        var publicV6 = await policy.ValidateAsync("https://public-v6.example.test/v1/chat/completions", CancellationToken.None);
        Assert.True(publicV6.IsAllowed);
        Assert.NotNull(publicV6.Uri);

        var publicDual = await policy.ValidateAsync("https://public-dual.example.test/v1/chat/completions", CancellationToken.None);
        Assert.True(publicDual.IsAllowed);
        Assert.NotNull(publicDual.Uri);

        var literalV4 = await policy.ValidateAsync("https://93.184.216.34/v1/chat/completions", CancellationToken.None);
        Assert.True(literalV4.IsAllowed);

        var literalV6 = await policy.ValidateAsync("https://[2606:4700:4700::1111]:8443/v1/chat/completions", CancellationToken.None);
        Assert.True(literalV6.IsAllowed);
    }

    private sealed class CountingResolver(Func<string, IReadOnlyList<IPAddress>> resolve) : IHostAddressResolver
    {
        public int CallCount { get; private set; }

        public Task<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken cancellationToken)
        {
            CallCount++;
            return Task.FromResult(resolve(host));
        }
    }
}
