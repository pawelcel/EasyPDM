using System.Net;
using Microsoft.AspNetCore.HttpOverrides;

static class TrustedProxies
{
    // Loopback is trusted by default. An entry that is not an address stops the start: left out
    // quietly, it would look as if the proxy were trusted.
    public static void Configure(ForwardedHeadersOptions options, string? proxies)
    {
        options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
        foreach (var entry in (proxies ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (IPAddress.TryParse(entry, out var address))
                options.KnownProxies.Add(address);
            else if (System.Net.IPNetwork.TryParse(entry, out var network))
                options.KnownIPNetworks.Add(network);
            else
                throw new InvalidOperationException($"TrustedProxies: \"{entry}\" is neither an IP address nor a network such as 172.16.0.0/12.");
        }
    }
}
