using System.Net;
using Adjutant.Core.Configuration;
using Adjutant.HttpServer.Admin;
using Adjutant.HttpServer.Security;
using Adjutant.Tests.Identity;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;

namespace Adjutant.Tests.Security;

/// <summary>
/// Guessing the admin token or an MCP key is limited per client address on every path that checks
/// one, and a client can't get a new address by sending X-Forwarded-For.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class CredentialThrottlingTests
{
    private const string AdminToken = "test-admin-token";
    private const string Client = "203.0.113.7";
    private const string OtherClient = "203.0.113.8";
    private const string Proxy = "10.42.0.9";

    private AdjutantApp _app = null!;

    [TestInitialize]
    public void Start() => _app = new AdjutantApp(new
    {
        Adjutant = new
        {
            Accounts = Array.Empty<object>(),
            AdminToken,
            Network = new { TrustedProxies = new[] { "10.42.0.0/16" } }
        },
        AdminAuth = new { AllowedEmails = Array.Empty<string>() }
    });

    [TestCleanup]
    public void Stop() => _app.Dispose();

    private async Task<int> SendAsync(string path, string from, params (string Name, string Value)[] headers)
    {
        var context = await _app.Server.SendAsync(http =>
        {
            http.Connection.RemoteIpAddress = IPAddress.Parse(from);
            http.Request.Method = path == "/" ? "POST" : "GET"; // MCP is POST only
            http.Request.Scheme = "http";
            http.Request.Host = new HostString("localhost");
            http.Request.Path = path;
            foreach (var (name, value) in headers)
                http.Request.Headers[name] = value;
        });
        return context.Response.StatusCode;
    }

    private Task<int> AdminAsync(string from, string token) => SendAsync("/admin/accounts", from, ("X-Admin-Token", token));

    [TestMethod]
    public async Task WrongAdminTokens_AreLimitedPerAddress()
    {
        for (var i = 0; i < AdminRateLimiting.FailedAdminTokenLimit; i++)
            Assert.AreEqual(401, await AdminAsync(Client, $"guess-{i}"));

        Assert.AreEqual(429, await AdminAsync(Client, "one-more"));
        Assert.AreEqual(429, await AdminAsync(Client, AdminToken), "a right guess must not stand out once the limit is reached");
        Assert.AreEqual(200, await AdminAsync(OtherClient, AdminToken));
    }

    [TestMethod]
    [DataRow("X-Api-Key", "")]
    [DataRow("Authorization", "Bearer ")]
    public async Task WrongMcpKeys_AreLimitedPerAddress_ThoughEachKeyIsNew(string header, string prefix)
    {
        for (var i = 0; i < AdminRateLimiting.FailedMcpCredentialLimit; i++)
            Assert.AreEqual(401, await SendAsync("/", Client, (header, $"{prefix}guess-{i}")));

        Assert.AreEqual(429, await SendAsync("/", Client, (header, prefix + "one-more")));
        Assert.AreEqual(401, await SendAsync("/", OtherClient, (header, prefix + "guess")));
        Assert.AreEqual(200, await AdminAsync(Client, AdminToken), "a broken MCP client must not lock out the admin API");
    }

    [TestMethod]
    public async Task RepeatingTheSameWrongKey_CountsOnce_SoOthersAtTheAddressKeepWorking()
    {
        for (var i = 0; i < 2 * AdminRateLimiting.FailedMcpCredentialLimit; i++)
            Assert.AreEqual(401, await SendAsync("/", Client, ("X-Api-Key", "revoked")));

        Assert.AreEqual(401, await SendAsync("/", Client, ("X-Api-Key", "another")), "not 429: the limit is not used up");
    }

    [TestMethod]
    public async Task AFixedHeaderNextToTheGuess_DoesNotHideTheGuess()
    {
        for (var i = 0; i < AdminRateLimiting.FailedMcpCredentialLimit; i++)
            await SendAsync("/", Client, ("Authorization", "Basic same"), ("X-Api-Key", $"guess-{i}"));

        Assert.AreEqual(429, await SendAsync("/", Client, ("Authorization", "Basic same"), ("X-Api-Key", "one-more")));
    }

    [TestMethod]
    public async Task OneIPv6Network_CountsAsOneAddress()
    {
        for (var i = 0; i < AdminRateLimiting.FailedAdminTokenLimit; i++)
            Assert.AreEqual(401, await AdminAsync($"2001:db8:1:2::{i + 1:x}", $"guess-{i}"));

        Assert.AreEqual(429, await AdminAsync("2001:db8:1:2:ffff::1", "one-more"));
        Assert.AreEqual(200, await AdminAsync("2001:db8:1:3::1", AdminToken));
    }

    [TestMethod]
    [DataRow("203.0.113.7", "203.0.113.7")]
    [DataRow("::ffff:203.0.113.7", "203.0.113.7")]
    [DataRow("2001:db8:1:2:3:4:5:6", "2001:db8:1:2::/64")]
    [DataRow("fd7a:115c:a1e0::1234:5678", "fd7a:115c:a1e0::1234:5678", DisplayName = "Tailscale devices share a network")]
    public void ClientKey_IsTheAddressOrTheIPv6Network(string address, string expected) =>
        Assert.AreEqual(expected, AdminRateLimiting.ClientKey(IPAddress.Parse(address)));

    [TestMethod]
    [DataRow(Client, "http://localhost:8080/callback")]
    [DataRow(Proxy, "https://mail.example.com/callback")]
    public async Task OnlyATrustedProxy_ChoosesTheRedirectAddress(string from, string expected)
    {
        var context = await _app.Server.SendAsync(http =>
        {
            http.Connection.RemoteIpAddress = IPAddress.Parse(from);
            http.Request.Scheme = "http";
            http.Request.Host = new HostString("localhost", 8080);
            http.Request.Path = "/health";
            http.Request.Headers["X-Forwarded-For"] = OtherClient;
            http.Request.Headers["X-Forwarded-Proto"] = "https";
            http.Request.Headers["X-Forwarded-Host"] = "mail.example.com";
        });

        Assert.AreEqual(expected, AdminEndpoints.BuildRedirectUri(context.Request, "/callback", new AdjutantConfiguration()));
    }

    [TestMethod]
    [DataRow(Client, 400)]
    [DataRow(Proxy, 200)]
    public async Task OAuthBehindAProxy_NeedsTheProxyToBeTrusted(string from, int expected)
    {
        _app.Dispose();
        _app = new AdjutantApp(new
        {
            Adjutant = new
            {
                Accounts = Array.Empty<object>(),
                AdminToken,
                ExternalBaseUrl = "https://mail.example.com",
                Network = new { TrustedProxies = new[] { "10.42.0.0/16" } }
            },
            AdminAuth = new
            {
                AllowedEmails = new[] { AdjutantApp.Owner },
                Providers = new { google = new { Authority = "https://accounts.google.com", ClientId = "c", ClientSecret = "s" } }
            }
        });
        // Development, the test default, does not require HTTPS for OAuth.
        using var production = _app.WithWebHostBuilder(host => host.UseEnvironment("Production"));

        var context = await production.Server.SendAsync(http =>
        {
            http.Connection.RemoteIpAddress = IPAddress.Parse(from);
            http.Request.Scheme = "http";
            http.Request.Host = new HostString("mail.example.com");
            http.Request.Path = "/.well-known/oauth-authorization-server";
            http.Request.Headers["X-Forwarded-For"] = OtherClient;
            http.Request.Headers["X-Forwarded-Proto"] = "https";
        });

        Assert.AreEqual(expected, context.Response.StatusCode);
    }

    [TestMethod]
    public async Task ValidTokensAndRequestsWithoutACredential_DoNotCount()
    {
        for (var i = 0; i < 2 * AdminRateLimiting.FailedAdminTokenLimit; i++)
        {
            Assert.AreEqual(200, await AdminAsync(Client, AdminToken));
            Assert.AreEqual(401, await SendAsync("/admin/accounts", Client));
        }
    }

    [TestMethod]
    public async Task RequestsOverFunnel_DoNotUseUpTheAdministratorsLimit()
    {
        for (var i = 0; i < 2 * AdminRateLimiting.FailedAdminTokenLimit; i++)
            Assert.AreEqual(401, await SendAsync("/admin/accounts", Client, ("X-Admin-Token", "x"), (FunnelRequest.HeaderName, "?1")));

        Assert.AreEqual(200, await AdminAsync(Client, AdminToken));
    }

    [TestMethod]
    [DataRow("/admin/accounts")]
    [DataRow("/admin/ui/login")]
    public async Task AClientCannotChooseItsAddress(string path)
    {
        var statuses = new List<int>();
        for (var i = 0; i <= AdminRateLimiting.FailedAdminTokenLimit; i++)
            statuses.Add(await SendAsync(path, Client, ("X-Admin-Token", $"guess-{i}"), ("X-Forwarded-For", $"198.51.100.{i}")));

        Assert.AreEqual(429, statuses[^1]);
        Assert.IsFalse(statuses[..^1].Contains(429));
    }

    [TestMethod]
    public async Task BehindATrustedProxy_EachClientHasItsOwnLimit()
    {
        Task<int> Via(string client, string token) =>
            SendAsync("/admin/accounts", Proxy, ("X-Admin-Token", token), ("X-Forwarded-For", client));

        for (var i = 0; i < AdminRateLimiting.FailedAdminTokenLimit; i++)
            Assert.AreEqual(401, await Via(Client, $"guess-{i}"));

        Assert.AreEqual(429, await Via(Client, "one-more"));
        // The proxy appends the real address, so what the client put in front does not help.
        Assert.AreEqual(429, await Via($"198.51.100.1, {Client}", "one-more"));
        Assert.AreEqual(200, await Via(OtherClient, AdminToken));
    }

    [TestMethod]
    public void TrustedProxies_AreAddressesAndNetworks_AndABadEntryIsLeftOut()
    {
        var defaults = ForwardedHeadersSetup.BuildOptions([], NullLogger.Instance);
        var options = ForwardedHeadersSetup.BuildOptions(["172.18.0.5", " 10.42.0.0/16 ", "", "proxy.lan"], NullLogger.Instance);

        Assert.AreEqual(defaults.KnownProxies.Count + 1, options.KnownProxies.Count);
        Assert.AreEqual(defaults.KnownIPNetworks.Count + 1, options.KnownIPNetworks.Count);
        Assert.IsTrue(defaults.KnownProxies.All(IPAddress.IsLoopback));
    }
}
