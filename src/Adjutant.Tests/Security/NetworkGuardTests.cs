using System.Net;
using System.Net.Sockets;
using Adjutant.Core.Configuration;
using Adjutant.Core.Providers;
using Adjutant.Core.Providers.Dav;
using Adjutant.Core.Security;
using Adjutant.Core.Services;
using Adjutant.Core.Tools;
using Adjutant.Tests.Helpers;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Adjutant.Tests.Security;

/// <summary>
/// The SSRF guard: outbound connections reach only public addresses, unless the operator allows a
/// private host, address or network in Adjutant:Network:AllowedPrivateHosts.
/// </summary>
[TestClass]
public class NetworkGuardTests
{
    private const string LoopbackBlocked =
        "Connection blocked: the host resolves to a private or reserved address. " +
        "To allow it, add the host to Adjutant:Network:AllowedPrivateHosts. Host: '127.0.0.1'.";

    [TestMethod]
    [DataRow("160.79.104.10")]
    [DataRow("8.8.8.8")]
    [DataRow("2606:4700::1")]
    [DataRow("2001:4860:4860::8888", DisplayName = "2001:4860::/32 is not Teredo")]
    [DataRow("2001:200::1", DisplayName = "2001:200::/23 is allocated, not an IETF assignment")]
    [DataRow("::ffff:8.8.8.8")]
    [DataRow("64:ff9b::8.8.8.8", DisplayName = "NAT64 to a public IPv4")]
    public void PublicAddresses_AreAllowed(string address) =>
        Assert.IsTrue(NetworkGuard.IsPublicAddress(IPAddress.Parse(address)));

    [TestMethod]
    [DataRow("0.0.0.0")]
    [DataRow("10.1.2.3")]
    [DataRow("100.100.1.1")]
    [DataRow("127.0.0.1")]
    [DataRow("169.254.169.254")]
    [DataRow("172.16.0.1")]
    [DataRow("192.0.0.8")]
    [DataRow("192.168.1.1")]
    [DataRow("198.18.0.1")]
    [DataRow("224.0.0.1")]
    [DataRow("255.255.255.255")]
    [DataRow("::ffff:10.0.0.1", DisplayName = "IPv4-mapped")]
    [DataRow("::")]
    [DataRow("::1")]
    [DataRow("::10.0.0.1", DisplayName = "IPv4-compatible")]
    [DataRow("64:ff9b::a00:1", DisplayName = "NAT64 to 10.0.0.1")]
    [DataRow("64:ff9b::192.168.1.1", DisplayName = "NAT64 to a private IPv4")]
    [DataRow("64:ff9b::127.0.0.1", DisplayName = "NAT64 to loopback")]
    [DataRow("64:ff9b:1::1", DisplayName = "local-use NAT64")]
    [DataRow("2002:c0a8:101::1", DisplayName = "6to4")]
    [DataRow("2001:0:4136:e378::1", DisplayName = "Teredo")]
    [DataRow("2001:2::1", DisplayName = "benchmarking")]
    [DataRow("2001:20::1", DisplayName = "ORCHIDv2")]
    [DataRow("2001:db8::1")]
    [DataRow("100::1", DisplayName = "discard-only")]
    [DataRow("3fff::1", DisplayName = "documentation (3fff::/20)")]
    [DataRow("5f00::1", DisplayName = "SRv6 SIDs")]
    [DataRow("192.88.99.1", DisplayName = "6to4 relay anycast")]
    [DataRow("fd00::1")]
    [DataRow("fe80::1")]
    [DataRow("fec0::1")]
    [DataRow("ff02::1")]
    public void NonPublicAddresses_AreBlocked(string address) =>
        Assert.IsFalse(NetworkGuard.IsPublicAddress(IPAddress.Parse(address)), address);

    [TestMethod]
    [DataRow("nextcloud.lan", "192.168.1.5", "NextCloud.LAN", DisplayName = "Host name, any case")]
    [DataRow("nextcloud.lan", "192.168.1.5", "192.168.1.0/24", DisplayName = "CIDR network")]
    [DataRow("nextcloud.lan", "192.168.1.5", " 192.168.1.5 ", DisplayName = "IP address")]
    [DataRow("nextcloud.lan", "::ffff:192.168.1.5", "192.168.1.0/24", DisplayName = "IPv4-mapped in CIDR")]
    [DataRow("nas.lan", "fd00::5", "fd00::/8", DisplayName = "IPv6 CIDR")]
    [DataRow("mail.example.com", "8.8.8.8", "other.lan", DisplayName = "Public address")]
    public void AllowList_AllowsMatchingHosts(string host, string address, string entry) =>
        Assert.IsTrue(NetworkGuard.IsAllowed(host, IPAddress.Parse(address), [entry]));

    [TestMethod]
    [DataRow("nextcloud.lan", "192.168.1.5", "other.lan")]
    [DataRow("nextcloud.lan", "192.168.1.5", "192.168.2.0/24")]
    [DataRow("nextcloud.lan", "192.168.1.5", "192.168.1.6")]
    [DataRow("cloud.lan", "192.168.1.5", "nextcloud.lan")]
    public void AllowList_BlocksOtherHosts(string host, string address, string entry) =>
        Assert.IsFalse(NetworkGuard.IsAllowed(host, IPAddress.Parse(address), [entry]));

    [TestMethod]
    public void WithoutAllowList_OnlyPublicAddressesAreAllowed()
    {
        Assert.IsFalse(NetworkGuard.IsAllowed("nextcloud.lan", IPAddress.Parse("192.168.1.5"), null));
        Assert.IsTrue(NetworkGuard.IsAllowed("mail.example.com", IPAddress.Parse("8.8.8.8"), null));
    }

    [TestMethod]
    public async Task Connect_ToBlockedAddress_FailsBeforeConnecting()
    {
        // Port 1 has no listener: a connection attempt would fail with a SocketException instead.
        var ex = await Assert.ThrowsExactlyAsync<ProviderOperationException>(() =>
            NetworkGuard.ConnectAsync("127.0.0.1", 1, [], CancellationToken.None));
        Assert.AreEqual(LoopbackBlocked, ex.Message);
    }

    [TestMethod]
    public async Task Connect_WithoutAllowList_DoesNotOfferTheSetting()
    {
        var ex = await Assert.ThrowsExactlyAsync<ProviderOperationException>(() =>
            NetworkGuard.ConnectAsync("127.0.0.1", 1, null, CancellationToken.None));
        Assert.IsFalse(ex.Message.Contains("AllowedPrivateHosts"), ex.Message);
    }

    [TestMethod]
    public async Task Connect_Blocked_LogsTheResolvedAddressesButLeavesThemOutOfTheMessage()
    {
        // A user who can set an account's host must not learn what an internal name resolves to.
        var logger = new ListLogger();

        var ex = await Assert.ThrowsExactlyAsync<ProviderOperationException>(() =>
            NetworkGuard.ConnectAsync("localhost", 1, [], CancellationToken.None, logger: logger));

        Assert.IsFalse(ex.Message.Contains("127.0.0.1") || ex.Message.Contains("::1"), ex.Message);
        StringAssert.Contains(ex.Message, "'localhost'");
        Assert.AreEqual(1, logger.Messages.Count);
        StringAssert.Contains(logger.Messages[0], "localhost");
        Assert.IsTrue(logger.Messages[0].Contains("127.0.0.1") || logger.Messages[0].Contains("::1"), logger.Messages[0]);
    }

    [TestMethod]
    public void BlockedMessage_WithALongHost_StillNamesTheSettingAfterTruncation()
    {
        // Error details are capped at 300 characters; the setting must survive the cap.
        var host = string.Join('.', Enumerable.Repeat(new string('a', 60), 4)) + ".lan";

        var message = ProviderErrorFormatter.Format(new ProviderOperationException(NetworkGuard.BlockedMessage(host, canAllow: true)));

        StringAssert.Contains(message, "Adjutant:Network:AllowedPrivateHosts");
    }

    [TestMethod]
    public async Task Connect_PastTheTimeout_ThrowsTimeoutException()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        await Assert.ThrowsExactlyAsync<TimeoutException>(() =>
            NetworkGuard.ConnectAsync("127.0.0.1", port, ["127.0.0.1"], CancellationToken.None, TimeSpan.Zero));
    }

    [TestMethod]
    public async Task Connect_CancelledByTheCaller_StaysCancelled()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            NetworkGuard.ConnectAsync("127.0.0.1", port, ["127.0.0.1"], cancelled.Token, TimeSpan.FromMinutes(1)));
    }

    [TestMethod]
    public async Task UnsubscribeClient_IgnoresTheAllowList()
    {
        // The sender picks the unsubscribe URL, so the operator's private hosts stay out of reach.
        using var services = new ServiceCollection().AddLogging().AddAdjutantCore()
            .Configure<AdjutantConfiguration>(c => c.Network.AllowedPrivateHosts.Add("127.0.0.1"))
            .BuildServiceProvider();
        var http = services.GetRequiredService<IHttpClientFactory>().CreateClient("Unsubscribe");

        var ex = await Assert.ThrowsExactlyAsync<HttpRequestException>(() => http.PostAsync("https://127.0.0.1:1/u", null));

        var message = ProviderErrorFormatter.Format(ex);
        StringAssert.Contains(message, "was blocked");
        Assert.IsFalse(message.Contains("AllowedPrivateHosts"), message);
    }

    [TestMethod]
    [DataRow("IcsProvider")]
    [DataRow(ExchangeEwsProviderService.ClientName)]
    [DataRow(DavHttpClient.HttpClientName)]
    [DataRow("Unsubscribe")]
    public void NamedHttpClients_UseTheGuardedHandler(string clientName)
    {
        using var services = new ServiceCollection().AddLogging().AddAdjutantCore().BuildServiceProvider();
        HttpMessageHandler? handler = services.GetRequiredService<IHttpMessageHandlerFactory>().CreateHandler(clientName);
        while (handler is DelegatingHandler delegating)
            handler = delegating.InnerHandler;

        var primary = handler as SocketsHttpHandler;
        Assert.IsNotNull(primary);
        Assert.IsFalse(primary.UseProxy, "A proxy would hide the target from the SSRF guard.");
        Assert.IsNotNull(primary.ConnectCallback);
    }

    [TestMethod]
    [DataRow("127.0.0.0/8")]
    [DataRow("127.0.0.1")]
    public async Task Connect_ToAllowedAddress_Connects(string entry)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        using var socket = await NetworkGuard.ConnectAsync("127.0.0.1", port, [entry], CancellationToken.None);

        Assert.IsTrue(socket.Connected);
    }

    [TestMethod]
    public async Task GuardedHttpHandler_ReportsTheSettingToTheClient()
    {
        using var http = new HttpClient(NetworkGuard.CreateHandler(() => []));

        var ex = await Assert.ThrowsExactlyAsync<HttpRequestException>(() => http.GetAsync("http://127.0.0.1:1/calendar.ics"));

        Assert.AreEqual(LoopbackBlocked, ProviderErrorFormatter.Format(ex));
    }

    [TestMethod]
    public async Task GuardedHttpHandler_ReadsTheAllowListOnEachConnection()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var url = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/";
        List<string> allowed = [];
        using var http = new HttpClient(NetworkGuard.CreateHandler(() => allowed)) { Timeout = TimeSpan.FromSeconds(5) };

        await Assert.ThrowsExactlyAsync<HttpRequestException>(() => http.GetAsync(url));

        allowed.Add("127.0.0.1");
        var serve = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            var stream = client.GetStream();
            _ = await stream.ReadAsync(new byte[4096]);
            await stream.WriteAsync("HTTP/1.1 204 No Content\r\nConnection: close\r\n\r\n"u8.ToArray());
        });
        using var response = await http.GetAsync(url);

        Assert.AreEqual(HttpStatusCode.NoContent, response.StatusCode);
        await serve;
    }

    [TestMethod]
    public async Task Imap_ToPrivateHost_IsBlocked()
    {
        var provider = CreateImapProvider();
        var cfg = await provider.ResolveConfigAsync("lan-mail");

        var ex = await Assert.ThrowsExactlyAsync<ProviderOperationException>(() => provider.OpenImap(cfg, CancellationToken.None));

        Assert.AreEqual(LoopbackBlocked, ex.Message);
    }

    [TestMethod]
    public async Task Smtp_ToPrivateHost_IsBlocked()
    {
        var provider = CreateImapProvider();

        var ex = await Assert.ThrowsExactlyAsync<ProviderOperationException>(() =>
            provider.SendEmailAsync("lan-mail", "bob@example.com", "Hi", "Hello"));

        Assert.AreEqual(LoopbackBlocked, ex.Message);
    }

    private static ImapProviderService CreateImapProvider()
    {
        var account = TestData.CreateAccount(id: "lan-mail", provider: "imap", providerConfig: new()
        {
            ["imapHost"] = "127.0.0.1",
            ["imapPort"] = "1",
            ["smtpHost"] = "127.0.0.1",
            ["smtpPort"] = "1",
            ["username"] = "alice@example.com",
            ["password"] = "secret"
        });
        var configuration = new TestOptionsMonitor<AdjutantConfiguration>(new AdjutantConfiguration { Accounts = [account] });
        return new ImapProviderService(
            new AccountRegistry(configuration, NullLogger<AccountRegistry>.Instance),
            new PasswordProtector(new EphemeralDataProtectionProvider()),
            configuration,
            NullLogger<ImapProviderService>.Instance);
    }

    private sealed class ListLogger : ILogger
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Messages.Add(formatter(state, exception));
    }
}
