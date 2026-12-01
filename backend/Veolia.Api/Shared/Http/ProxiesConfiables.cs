using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.HttpOverrides;

namespace Veolia.Api.Infrastructure.Http;

/// <summary>
/// Client IP behind the reverse proxy. In production the browser reaches IIS ARR (or nginx in docker),
/// which calls the API from its own address and adds the client IP in X-Forwarded-For. The forwarded
/// headers middleware replaces the remote address with that client IP only when the request comes from a
/// trusted proxy: loopback (127.0.0.1, ::1) by default, plus the addresses in
/// <c>ForwardedHeaders:KnownProxies</c> and the CIDR networks in <c>ForwardedHeaders:KnownNetworks</c>
/// (environment variables <c>ForwardedHeaders__KnownProxies__0</c>, <c>ForwardedHeaders__KnownNetworks__0</c>, ...).
/// From anyone else X-Forwarded-For is ignored, because a client can write it. The header is walked from
/// the right through every trusted hop (no ForwardLimit) and stops at the first untrusted address, which
/// becomes the client IP: with a load balancer in front of ARR, configuring the balancer reaches the user,
/// and client-sent entries further left never win. Only X-Forwarded-For is read: ARR does not send
/// X-Forwarded-Proto, so a client could set it.
/// </summary>
public static class ProxiesConfiables
{
    public const string KnownProxiesKey = "ForwardedHeaders:KnownProxies";
    public const string KnownNetworksKey = "ForwardedHeaders:KnownNetworks";

    /// <summary>Throws at startup on a value that is not an IP address or a CIDR network.</summary>
    public static ForwardedHeadersOptions Opciones(IConfiguration configuration)
    {
        var options = new ForwardedHeadersOptions
        {
            ForwardedHeaders = ForwardedHeaders.XForwardedFor,
            ForwardLimit = null
        };
        options.KnownProxies.Clear();
        options.KnownIPNetworks.Clear();
        options.KnownProxies.Add(IPAddress.Loopback);
        options.KnownProxies.Add(IPAddress.IPv6Loopback);

        foreach (var value in Valores(configuration, KnownProxiesKey))
        {
            // IPAddress.TryParse also accepts shortened IPv4 such as "10.1.2" (= 10.1.0.2): refuse it.
            if (!IPAddress.TryParse(value, out var address)
                || (address.AddressFamily == AddressFamily.InterNetwork && value.Split('.').Length != 4))
            {
                throw new InvalidOperationException($"{KnownProxiesKey} contains an invalid IP address: '{value}'.");
            }

            options.KnownProxies.Add(address);
        }

        foreach (var value in Valores(configuration, KnownNetworksKey))
        {
            if (!System.Net.IPNetwork.TryParse(value, out var network))
            {
                throw new InvalidOperationException(
                    $"{KnownNetworksKey} contains an invalid network (expected CIDR such as 10.0.0.0/8): '{value}'.");
            }

            options.KnownIPNetworks.Add(network);
        }

        return options;
    }

    private static IEnumerable<string> Valores(IConfiguration configuration, string key)
    {
        var section = configuration.GetSection(key);
        var children = section.GetChildren().ToList();
        // ForwardedHeaders__KnownProxies=10.0.0.5 (without __0) is a single value the list reading ignores.
        if (section.Value is not null && children.Count == 0)
        {
            var variable = key.Replace(":", "__", StringComparison.Ordinal);
            throw new InvalidOperationException(
                $"{key} must be a list: set {variable}__0, __1, ... (one value each), not {variable}.");
        }

        return children
            .Select(child => child.Value?.Trim())
            .Where(value => !string.IsNullOrEmpty(value))
            .Select(value => value!);
    }
}
