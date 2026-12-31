using System.Net;
using Adjutant.Core.Configuration;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Options;

namespace Adjutant.HttpServer.Security;

/// <summary>
/// Reads the client address, the scheme and the host from <c>X-Forwarded-For</c>,
/// <c>X-Forwarded-Proto</c> and <c>X-Forwarded-Host</c>, but only when the request comes from this host or from
/// <see cref="NetworkConfiguration.TrustedProxies"/>. From anyone else the headers are the client's
/// own claim: a client could take a new address for each guess and never reach a rate limit.
/// </summary>
internal static class ForwardedHeadersSetup
{
    public static IApplicationBuilder UseTrustedForwardedHeaders(this IApplicationBuilder app)
    {
        var logger = app.ApplicationServices.GetRequiredService<ILoggerFactory>().CreateLogger("Adjutant.ForwardedHeaders");
        var proxies = app.ApplicationServices.GetRequiredService<IOptions<AdjutantConfiguration>>().Value.Network.TrustedProxies;
        app.UseForwardedHeaders(BuildOptions(proxies, logger));

        // The middleware above removes the header that it used, so one that is still here was ignored.
        var warned = 0;
        return app.Use((context, next) =>
        {
            if (context.Request.Headers.ContainsKey(ForwardedHeadersDefaults.XForwardedForHeaderName) &&
                !context.Request.Headers.ContainsKey(ForwardedHeadersDefaults.XOriginalForHeaderName) &&
                Interlocked.Exchange(ref warned, 1) == 0)
            {
                logger.LogWarning(
                    "Ignored X-Forwarded-For from {RemoteIp}, which is not a trusted proxy. If it is your reverse proxy, " +
                    "add it to Adjutant:Network:TrustedProxies and restart (logged once)", context.Connection.RemoteIpAddress);
            }
            return next(context);
        });
    }

    /// <summary>Loopback (the framework's default) plus the given IP addresses and CIDR networks.</summary>
    internal static ForwardedHeadersOptions BuildOptions(IEnumerable<string> trustedProxies, ILogger logger)
    {
        var options = new ForwardedHeadersOptions
        {
            ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost
        };
        foreach (var entry in trustedProxies.Select(e => e?.Trim()).Where(e => !string.IsNullOrEmpty(e)))
        {
            if (IPAddress.TryParse(entry, out var address))
                options.KnownProxies.Add(address);
            else if (System.Net.IPNetwork.TryParse(entry, out var network))
                options.KnownIPNetworks.Add(network);
            else
                logger.LogWarning("Adjutant:Network:TrustedProxies has an entry that is not an IP address or a CIDR network: '{Entry}'", entry);
        }
        return options;
    }
}
