using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Configuration;
using IPNetwork = System.Net.IPNetwork;

namespace CSM.Infrastructure;

/// <summary>Explicit, bounded trust for TCP reverse proxies.</summary>
public static class TrustedReverseProxy
{
    public static ForwardedHeadersOptions? CreateOptions(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        // Do not combine our allowlist with the framework's unrestricted
        // environment-variable shortcut or a second forwarding middleware.
        if (IsTrue(configuration["ASPNETCORE_FORWARDEDHEADERS_ENABLED"]) ||
            IsTrue(configuration["FORWARDEDHEADERS_ENABLED"]))
        {
            throw new InvalidOperationException(
                "Disable ASPNETCORE_FORWARDEDHEADERS_ENABLED; use ReverseProxy settings instead.");
        }

        var rawEnabled = configuration["ReverseProxy:Enabled"];
        if (rawEnabled is null)
            return null;
        if (!bool.TryParse(rawEnabled, out var enabled))
            throw new InvalidOperationException("ReverseProxy:Enabled must be true or false.");
        if (!enabled)
            return null;

        var rawLimit = configuration["ReverseProxy:ForwardLimit"];
        var limit = 1;
        if ((rawLimit is not null && !int.TryParse(rawLimit, out limit)) ||
            limit is < 1 or > 5)
        {
            throw new InvalidOperationException("ReverseProxy:ForwardLimit must be between 1 and 5.");
        }

        var options = new ForwardedHeadersOptions
        {
            ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
            ForwardLimit = limit,
            RequireHeaderSymmetry = true
        };

        // No implicit loopback trust. Never run the middleware with both
        // collections empty (that would allow forwarding from any peer).
        options.KnownProxies.Clear();
        options.KnownIPNetworks.Clear();

        foreach (var entry in Entries(configuration, "ReverseProxy:KnownProxies"))
        {
            if (!IPAddress.TryParse(entry, out var address))
                throw new InvalidOperationException("ReverseProxy:KnownProxies must contain IP addresses.");
            if (address.IsIPv4MappedToIPv6)
                address = address.MapToIPv4();
            if (address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any) ||
                address.Equals(IPAddress.Broadcast) || address.IsIPv6Multicast ||
                (address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork &&
                    address.GetAddressBytes()[0] is >= 224 and <= 239))
            {
                throw new InvalidOperationException("ReverseProxy:KnownProxies must contain specific unicast IP addresses.");
            }
            if (!options.KnownProxies.Contains(address))
                options.KnownProxies.Add(address);
        }

        foreach (var entry in Entries(configuration, "ReverseProxy:KnownNetworks"))
        {
            var separator = entry.IndexOf('/');
            if (separator <= 0 ||
                !IPAddress.TryParse(entry.AsSpan(0, separator), out var suppliedAddress) ||
                !IPNetwork.TryParse(entry, out var network) || network.PrefixLength == 0 ||
                network.BaseAddress.IsIPv4MappedToIPv6 || suppliedAddress.IsIPv4MappedToIPv6 ||
                HasHostBits(suppliedAddress, network.PrefixLength))
            {
                throw new InvalidOperationException(
                    "ReverseProxy:KnownNetworks must contain canonical, non-universal IPv4 or IPv6 CIDR networks.");
            }
            if (!options.KnownIPNetworks.Contains(network))
                options.KnownIPNetworks.Add(network);
        }

        if (options.KnownProxies.Count == 0 && options.KnownIPNetworks.Count == 0)
            throw new InvalidOperationException("ReverseProxy requires at least one explicitly trusted IP address or network.");

        return options;
    }

    public static IApplicationBuilder UseTrustedReverseProxy(this IApplicationBuilder app,
        ForwardedHeadersOptions? options)
    {
        if (options is null)
            return app;

        // .NET 10 may process forwarded headers when the transport supplies no
        // remote IP. A TCP allowlist cannot authenticate such a peer.
        return app.UseWhen(context => context.Connection.RemoteIpAddress is not null,
            branch => branch.UseForwardedHeaders(options));
    }

    // Validate the supplied address before trusting the parsed network.
    // Do not depend on whether a framework version normalizes host bits.
    private static bool HasHostBits(IPAddress address, int prefixLength)
    {
        var bytes = address.GetAddressBytes();
        if (prefixLength < 0 || prefixLength > bytes.Length * 8)
            return true;

        for (var bit = prefixLength; bit < bytes.Length * 8; bit++)
        {
            if ((bytes[bit / 8] & (1 << (7 - bit % 8))) != 0)
                return true;
        }

        return false;
    }

    private static bool IsTrue(string? value) =>
        string.Equals(value, "true", StringComparison.OrdinalIgnoreCase) || value == "1";

    private static IEnumerable<string> Entries(IConfiguration configuration, string key)
    {
        var value = configuration[key];
        if (string.IsNullOrWhiteSpace(value))
            yield break;
        foreach (var entry in value.Split(';', StringSplitOptions.TrimEntries))
        {
            if (entry.Length == 0)
                throw new InvalidOperationException($"{key} must contain semicolon-separated entries without empty elements.");
            yield return entry;
        }
    }
}
