using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Threading.RateLimiting;
using Adjutant.HttpServer.Admin;
using Microsoft.AspNetCore.RateLimiting;

namespace Adjutant.HttpServer.Security;

/// <summary>
/// Rate limits the endpoints worth guessing at: console sign-in, the MCP endpoint, and the MCP
/// OAuth endpoints (where client registration is open to anyone).
///
/// Implemented as a partitioned global limiter rather than per-endpoint policies because the
/// sign-in and claim pages are Razor components served by a single <c>MapRazorComponents</c>
/// endpoint — there is nothing to attach a per-page policy to. Partitioning by path gives the
/// pages and the minimal-API endpoints one consistent rule.
/// </summary>
public static class AdminRateLimiting
{
    /// <summary>Sign-in attempts allowed per client per window. Generous for a person, useless for a script.</summary>
    private const int SignInPermitLimit = 10;

    /// <summary>MCP calls allowed per credential per window. An assistant session is bursty but nowhere near this.</summary>
    private const int McpPermitLimit = 240;

    /// <summary>
    /// Dynamic client registrations allowed per client per hour. Anyone can register an MCP client,
    /// and a real one registers once per install.
    /// </summary>
    private const int ClientRegistrationPermitLimit = 10;

    /// <summary>
    /// Other OAuth requests (authorize, consent, token, discovery) per client per window. Connecting
    /// an app takes a handful; refreshing a token takes one an hour.
    /// </summary>
    private const int OAuthPermitLimit = 60;

    /// <summary>Wrong admin tokens allowed on the REST API per client address per window, as for the console sign-in.</summary>
    internal const int FailedAdminTokenLimit = 10;

    /// <summary>
    /// Wrong MCP credentials allowed per client address per window. Higher, because several clients
    /// can share an address, and one with a wrong key must not lock out the others at once.
    /// </summary>
    internal const int FailedMcpCredentialLimit = 30;

    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    public static IServiceCollection AddAdminRateLimiting(this IServiceCollection services)
    {
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

            options.OnRejected = (context, cancellationToken) =>
                new ValueTask(WriteRejectionAsync(context.HttpContext, context.Lease, cancellationToken));

            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
            {
                if (IsSignInPath(context.Request.Path))
                {
                    return RateLimitPartition.GetFixedWindowLimiter(
                        $"signin:{ClientKey(context)}",
                        _ => new FixedWindowRateLimiterOptions
                        {
                            PermitLimit = SignInPermitLimit,
                            Window = Window,
                            QueueLimit = 0
                        });
                }

                if (context.Request.Path.StartsWithSegments("/connect/register"))
                {
                    return RateLimitPartition.GetFixedWindowLimiter(
                        $"register:{ClientKey(context)}",
                        _ => new FixedWindowRateLimiterOptions
                        {
                            PermitLimit = ClientRegistrationPermitLimit,
                            Window = TimeSpan.FromHours(1),
                            QueueLimit = 0
                        });
                }

                if (IsOAuthPath(context.Request.Path))
                {
                    return RateLimitPartition.GetFixedWindowLimiter(
                        $"oauth:{ClientKey(context)}",
                        _ => new FixedWindowRateLimiterOptions
                        {
                            PermitLimit = OAuthPermitLimit,
                            Window = Window,
                            QueueLimit = 0
                        });
                }

                if (IsMcpPath(context.Request.Path))
                {
                    return RateLimitPartition.GetFixedWindowLimiter(
                        $"mcp:{McpClientKey(context)}",
                        _ => new FixedWindowRateLimiterOptions
                        {
                            PermitLimit = McpPermitLimit,
                            Window = Window,
                            QueueLimit = 0
                        });
                }

                return RateLimitPartition.GetNoLimiter("unlimited");
            });
        });

        return services;
    }

    /// <summary>
    /// Limits wrong admin tokens on the REST API and wrong MCP credentials per client address. The
    /// limiter above can't: it counts requests, and it counts MCP requests per presented key, so
    /// each wrong key would get a fresh limit. Only refused credentials count here, so clients with
    /// a valid one share an address without slowing each other down. Once an address is over the
    /// limit, every credential from it is refused unchecked until the window ends, or the answer
    /// would still tell a right guess from a wrong one.
    /// </summary>
    public static IApplicationBuilder UseFailedCredentialLimit(this IApplicationBuilder app)
    {
        var failures = PartitionedRateLimiter.Create<HttpContext, string>(context =>
        {
            var admin = IsAdminApiPath(context.Request.Path);
            return RateLimitPartition.GetFixedWindowLimiter(
                $"{(admin ? "admin" : "mcp")}:{ClientKey(context)}",
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = admin ? FailedAdminTokenLimit : FailedMcpCredentialLimit,
                    Window = Window,
                    QueueLimit = 0
                });
        });
        // Repeating the same wrong credential is no guess, so it counts once per window. A client that
        // keeps retrying a revoked key then doesn't lock out the others at its address.
        var repeats = PartitionedRateLimiter.Create<HttpContext, string>(context =>
            RateLimitPartition.GetFixedWindowLimiter(
                $"{(IsAdminApiPath(context.Request.Path) ? "admin" : "mcp")}:{ClientKey(context)}:{CredentialsKey(context)}",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = 1, Window = Window, QueueLimit = 0 }));
        var stopped = app.ApplicationServices.GetRequiredService<IHostApplicationLifetime>().ApplicationStopped;
        stopped.Register(failures.Dispose);
        stopped.Register(repeats.Dispose);

        return app.Use(async (context, next) =>
        {
            if (!PresentsCredential(context))
            {
                await next(context);
                return;
            }

            // Zero permits: asks whether any are left without using one.
            using (var lease = failures.AttemptAcquire(context, 0))
            {
                if (!lease.IsAcquired)
                {
                    await WriteRejectionAsync(context, lease, context.RequestAborted);
                    return;
                }
            }

            await next(context);

            if (context.Response.StatusCode == StatusCodes.Status401Unauthorized)
            {
                using var first = repeats.AttemptAcquire(context);
                if (first.IsAcquired)
                    failures.AttemptAcquire(context).Dispose();
            }
        });
    }

    /// <summary>
    /// True for a request whose credential the server is about to check. A request without one is
    /// no guess: OAuth clients start with it. Over Funnel the admin API is closed before the token
    /// is read, so internet scanners must not use up the limit of the administrator.
    /// </summary>
    private static bool PresentsCredential(HttpContext context)
    {
        if (IsAdminApiPath(context.Request.Path))
            return !FunnelRequest.IsFunnel(context) && !string.IsNullOrEmpty(AdminAuthMiddleware.PresentedToken(context.Request));

        return IsMcpPath(context.Request.Path) &&
               (context.Request.Headers.Authorization.Count > 0 ||
                context.Request.Headers.ContainsKey(McpApiKeyHandler.ApiKeyHeader));
    }

    private static async Task WriteRejectionAsync(HttpContext context, RateLimitLease lease, CancellationToken cancellationToken)
    {
        context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        if (lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
            context.Response.Headers.RetryAfter = ((int)retryAfter.TotalSeconds).ToString(NumberFormatInfo.InvariantInfo);

        context.RequestServices
            .GetRequiredService<ILoggerFactory>()
            .CreateLogger("Adjutant.RateLimit")
            .LogWarning("Rate limited {Method} {Path} from {RemoteIp}",
                context.Request.Method, context.Request.Path, context.Connection.RemoteIpAddress);

        await context.Response.WriteAsJsonAsync(
            new { error = "Too many requests. Slow down and try again shortly." }, cancellationToken);
    }

    /// <summary>The admin REST API: everything under /admin except the console and its sign-in endpoints.</summary>
    private static bool IsAdminApiPath(PathString path) =>
        path.StartsWithSegments("/admin") &&
        !path.StartsWithSegments("/admin/ui") &&
        !path.StartsWithSegments("/admin/auth");

    /// <summary>
    /// Pages and endpoints where a wrong answer is worth retrying: the console login, the claim
    /// page, and the endpoints that start or complete a provider sign-in.
    /// </summary>
    private static bool IsSignInPath(PathString path) =>
        path.StartsWithSegments("/admin/ui/login") ||
        path.StartsWithSegments("/admin/ui/claim") ||
        path.StartsWithSegments("/admin/auth");

    /// <summary>The MCP OAuth authorization server's endpoints and discovery documents.</summary>
    private static bool IsOAuthPath(PathString path) =>
        path.StartsWithSegments("/connect") || path.StartsWithSegments("/.well-known");

    /// <summary>
    /// The MCP surface: the protocol endpoints at the root plus the attachment endpoints.
    /// </summary>
    private static bool IsMcpPath(PathString path) =>
        path == "/" ||
        path.StartsWithSegments("/sse") ||
        path.StartsWithSegments("/message") ||
        path.StartsWithSegments("/attachments");

    /// <summary>
    /// Partition key for sign-in attempts. The remote IP is the address of the connection, or the
    /// one that a trusted proxy reported (<see cref="ForwardedHeadersSetup"/>), so a client can't choose it.
    /// An IPv6 client usually has a whole /64 network to choose from, so that counts as one address.
    /// The exception is Tailscale, which assigns each device one address out of a shared network.
    /// </summary>
    private static string ClientKey(HttpContext context) => ClientKey(context.Connection.RemoteIpAddress);

    internal static string ClientKey(IPAddress? address)
    {
        if (address is null)
            return "unknown";
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();
        if (address.AddressFamily != AddressFamily.InterNetworkV6 || TailscaleNetwork.Contains(address))
            return address.ToString();

        var bytes = address.GetAddressBytes();
        bytes.AsSpan(8).Clear();
        return $"{new IPAddress(bytes)}/64";
    }

    /// <summary>The IPv6 network of every tailnet.</summary>
    private static readonly System.Net.IPNetwork TailscaleNetwork = System.Net.IPNetwork.Parse("fd7a:115c:a1e0::/48");

    /// <summary>All credentials of the request, whichever of them the server checks. Hashed, never kept as they are.</summary>
    private static string CredentialsKey(HttpContext context) =>
        Hash(string.Join('\n',
            context.Request.Headers.Authorization.ToString(),
            context.Request.Headers[McpApiKeyHandler.ApiKeyHeader].ToString(),
            context.Request.Headers["X-Admin-Token"].ToString()));

    /// <summary>
    /// Partition key for MCP calls: the presented API key when there is one, so a single noisy
    /// client cannot exhaust the budget of every other client behind the same address. Requests
    /// with no credential fall back to the address — they are about to be rejected anyway, and
    /// limiting them is the point.
    /// </summary>
    private static string McpClientKey(HttpContext context)
    {
        var presented = context.Request.Headers.Authorization.FirstOrDefault()
            ?? context.Request.Headers[McpApiKeyHandler.ApiKeyHeader].FirstOrDefault();

        if (string.IsNullOrWhiteSpace(presented))
            return $"anon:{ClientKey(context)}";

        // Hashed so the credential is never used as a dictionary key or written to a log line.
        return "key:" + Hash(presented);
    }

    private static string Hash(string value) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(value)))[..16];
}
