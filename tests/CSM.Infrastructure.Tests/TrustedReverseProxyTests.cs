using System.Net;
using CSM.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CSM.Infrastructure.Tests;

public sealed class TrustedReverseProxyTests
{
    private static IConfiguration Config(params (string Key, string? Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(
            values.ToDictionary(x => x.Key, x => x.Value)).Build();

    private static ForwardedHeadersOptions Options(string proxies = "10.0.0.2",
        string? networks = null, string limit = "1") =>
        TrustedReverseProxy.CreateOptions(Config(
            ("ReverseProxy:Enabled", "true"),
            ("ReverseProxy:KnownProxies", proxies),
            ("ReverseProxy:KnownNetworks", networks),
            ("ReverseProxy:ForwardLimit", limit)))!;

    [Fact]
    public void DisabledByDefault() => Assert.Null(TrustedReverseProxy.CreateOptions(Config()));

    [Fact]
    public void ExplicitlyDisabled() => Assert.Null(TrustedReverseProxy.CreateOptions(
        Config(("ReverseProxy:Enabled", "false"))));

    [Theory]
    [InlineData("ReverseProxy:Enabled", "maybe")]
    [InlineData("ASPNETCORE_FORWARDEDHEADERS_ENABLED", "true")]
    [InlineData("FORWARDEDHEADERS_ENABLED", "True")]
    public void RejectsUnsafeActivation(string key, string value) =>
        Assert.Throws<InvalidOperationException>(() => TrustedReverseProxy.CreateOptions(Config((key, value))));

    [Fact]
    public void EnabledWithoutAllowlistIsRejected() => Assert.Throws<InvalidOperationException>(() =>
        TrustedReverseProxy.CreateOptions(Config(("ReverseProxy:Enabled", "true"))));

    [Theory]
    [InlineData("0")]
    [InlineData("6")]
    [InlineData("unlimited")]
    public void RejectsInvalidForwardLimit(string limit) => Assert.Throws<InvalidOperationException>(() => Options(limit: limit));

    [Theory]
    [InlineData("*")]
    [InlineData("proxy.example.test")]
    [InlineData("0.0.0.0")]
    [InlineData("::")]
    [InlineData("255.255.255.255")]
    [InlineData("224.0.0.1")]
    [InlineData("10.0.0.2;")]
    public void RejectsInvalidProxyAddresses(string proxy) => Assert.Throws<InvalidOperationException>(() => Options(proxy));

    [Theory]
    [InlineData("0.0.0.0/0")]
    [InlineData("::/0")]
    [InlineData("10.0.0.1/24")]
    [InlineData("10.0.0.129/25")]
    [InlineData("2001:db8::1/64")]
    [InlineData("::ffff:10.0.0.0/120")]
    [InlineData("not-a-network")]
    public void RejectsInvalidNetworks(string network) => Assert.Throws<InvalidOperationException>(() => Options("", network));

    [Theory]
    [InlineData("10.0.0.128/25")]
    [InlineData("2001:db8::/64")]
    public void AcceptsCanonicalNetworks(string network) =>
        Assert.Single(Options("", network).KnownIPNetworks);

    [Fact]
    public void ExplicitAllowlistReplacesDefaults()
    {
        var options = Options("10.0.0.2;::ffff:10.0.0.2", "192.0.2.0/28");
        Assert.Equal(IPAddress.Parse("10.0.0.2"), Assert.Single(options.KnownProxies));
        Assert.Single(options.KnownIPNetworks);
        Assert.Equal(1, options.ForwardLimit);
        Assert.True(options.RequireHeaderSymmetry);
        Assert.Equal(ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto, options.ForwardedHeaders);
    }

    // Execute the real ASP.NET Core forwarded-headers middleware, not a mock.
    private static async Task CheckAsync(ForwardedHeadersOptions? options, string? peer,
        string forwardedFor, string forwardedProto, string? expectedPeer, string expectedScheme)
    {
        using var services = new ServiceCollection().AddLogging().BuildServiceProvider();
        var app = new ApplicationBuilder(services);
        app.UseTrustedReverseProxy(options);
        var reached = false;
        app.Run(context =>
        {
            reached = true;
            Assert.Equal(expectedPeer is null ? null : IPAddress.Parse(expectedPeer), context.Connection.RemoteIpAddress);
            Assert.Equal(expectedScheme, context.Request.Scheme);
            Assert.Equal("api.example.test", context.Request.Host.Value);
            Assert.Equal(string.Empty, context.Request.PathBase.Value ?? string.Empty);
            return Task.CompletedTask;
        });

        var request = new DefaultHttpContext { RequestServices = services };
        request.Connection.RemoteIpAddress = peer is null ? null : IPAddress.Parse(peer);
        request.Request.Scheme = "http";
        request.Request.Host = new HostString("api.example.test");
        request.Request.Headers["X-Forwarded-For"] = forwardedFor;
        request.Request.Headers["X-Forwarded-Proto"] = forwardedProto;
        request.Request.Headers["X-Forwarded-Host"] = "untrusted.example.test";
        request.Request.Headers["X-Forwarded-Prefix"] = "/spoofed";
        await app.Build()(request);
        Assert.True(reached);
    }

    [Fact]
    public Task DirectModeIgnoresForwardedHeaders() => CheckAsync(null,
        "10.0.0.2", "203.0.113.7", "https", "10.0.0.2", "http");

    [Fact]
    public Task TrustedProxySetsClientAndSchemeButNotHostOrPrefix() => CheckAsync(Options(),
        "10.0.0.2", "203.0.113.7", "https", "203.0.113.7", "https");

    [Fact]
    public Task UntrustedPeerCannotSpoofClientOrScheme() => CheckAsync(Options(),
        "198.51.100.2", "203.0.113.7", "https", "198.51.100.2", "http");

    [Fact]
    public Task LoopbackIsNotImplicitlyTrusted() => CheckAsync(Options(),
        "127.0.0.1", "203.0.113.7", "https", "127.0.0.1", "http");

    [Fact]
    public Task MissingPeerCannotForward() => CheckAsync(Options(),
        null, "203.0.113.7", "https", null, "http");

    [Fact]
    public Task TrustedNetworkCanForward() => CheckAsync(Options("", "192.0.2.0/28"),
        "192.0.2.4", "203.0.113.7", "https", "203.0.113.7", "https");

    [Fact]
    public Task OutsideTrustedNetworkCannotForward() => CheckAsync(Options("", "192.0.2.0/28"),
        "192.0.2.20", "203.0.113.7", "https", "192.0.2.20", "http");

    [Fact]
    public Task MappedIpv4PeerCanMatchTrustedIpv4Proxy() => CheckAsync(Options(),
        "::ffff:10.0.0.2", "203.0.113.7", "https", "203.0.113.7", "https");

    [Fact]
    public Task DefaultHopLimitStopsAtRightmostEntry() => CheckAsync(Options("10.0.0.2;10.0.0.3"),
        "10.0.0.2", "203.0.113.7, 10.0.0.3", "https, http", "10.0.0.3", "http");

    [Fact]
    public Task TwoTrustedHopsCanResolveClient() => CheckAsync(Options("10.0.0.2;10.0.0.3", limit: "2"),
        "10.0.0.2", "203.0.113.7, 10.0.0.3", "https, http", "203.0.113.7", "https");

    [Fact]
    public Task StopsAtUntrustedIntermediateHop() => CheckAsync(Options(limit: "2"),
        "10.0.0.2", "203.0.113.7, 198.51.100.3", "https, http", "198.51.100.3", "http");

    [Fact]
    public Task MismatchedHeaderCountsAreIgnored() => CheckAsync(Options(limit: "2"),
        "10.0.0.2", "203.0.113.7, 10.0.0.3", "https", "10.0.0.2", "http");
}
