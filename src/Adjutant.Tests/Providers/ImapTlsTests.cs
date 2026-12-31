using System.Net;
using System.Net.Sockets;
using System.Text;
using Adjutant.Core.Configuration;
using Adjutant.Core.Providers;
using Adjutant.Core.Security;
using Adjutant.Core.Services;
using Adjutant.Tests.Helpers;
using MailKit.Security;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Adjutant.Tests.Providers;

/// <summary>
/// The IMAP provider must never log in over an unencrypted connection, also when the server (or
/// someone on the network path) doesn't offer STARTTLS.
/// </summary>
[TestClass]
public class ImapTlsTests
{
    [TestMethod]
    [DataRow(993, SecureSocketOptions.SslOnConnect)]
    [DataRow(465, SecureSocketOptions.SslOnConnect)]
    [DataRow(143, SecureSocketOptions.StartTls)]
    [DataRow(587, SecureSocketOptions.StartTls)]
    [DataRow(25, SecureSocketOptions.StartTls)]
    [DataRow(1143, SecureSocketOptions.StartTls)]
    public void EveryPortRequiresTls(int port, SecureSocketOptions expected) =>
        Assert.AreEqual(expected, ImapProviderService.TlsModeFor(port));

    [TestMethod]
    [Timeout(30_000)]
    public async Task Imap_WithoutAStartTlsOffer_FailsBeforeTheLogin()
    {
        using var server = new PlaintextServer("* OK ready", command =>
        {
            var tag = command.Split(' ')[0];
            return command.Contains("CAPABILITY")
                ? $"* CAPABILITY IMAP4rev1 AUTH=PLAIN\r\n{tag} OK done"
                : $"{tag} OK done";
        });
        var provider = CreateProvider(server.Port);
        var cfg = await provider.ResolveConfigAsync("mail");

        var ex = await Assert.ThrowsExactlyAsync<ProviderOperationException>(() => provider.OpenImap(cfg, CancellationToken.None));

        StringAssert.Contains(ex.Message, "STARTTLS");
        AssertNoCredentials(await server.StopAsync());
    }

    [TestMethod]
    [Timeout(30_000)]
    public async Task Smtp_WithoutAStartTlsOffer_FailsBeforeTheLogin()
    {
        using var server = new PlaintextServer("220 ready", command =>
            command.StartsWith("EHLO") ? "250-localhost\r\n250 AUTH PLAIN LOGIN" : "250 OK");
        var provider = CreateProvider(server.Port);

        var ex = await Assert.ThrowsExactlyAsync<ProviderOperationException>(() =>
            provider.SendEmailAsync("mail", "bob@example.com", "Hi", "Hello"));

        StringAssert.Contains(ex.Message, "STARTTLS");
        AssertNoCredentials(await server.StopAsync());
    }

    private static void AssertNoCredentials(List<string> received)
    {
        Assert.AreNotEqual(0, received.Count, "the client should have asked for the server's capabilities");
        Assert.IsFalse(received.Any(line => line.Contains("AUTH") || line.Contains("LOGIN")),
            "no login may be sent in clear text: " + string.Join(" | ", received));
    }

    private static ImapProviderService CreateProvider(int port)
    {
        var account = TestData.CreateAccount(id: "mail", provider: "imap", providerConfig: new()
        {
            ["imapHost"] = "127.0.0.1", ["imapPort"] = port.ToString(),
            ["smtpHost"] = "127.0.0.1", ["smtpPort"] = port.ToString(),
            ["username"] = "alice@example.com", ["password"] = "secret"
        });
        var configuration = new TestOptionsMonitor<AdjutantConfiguration>(new AdjutantConfiguration
        {
            Accounts = [account],
            Network = new() { AllowedPrivateHosts = ["127.0.0.1"] }
        });
        return new ImapProviderService(
            new AccountRegistry(configuration, NullLogger<AccountRegistry>.Instance),
            new PasswordProtector(new EphemeralDataProtectionProvider()),
            configuration,
            NullLogger<ImapProviderService>.Instance);
    }

    /// <summary>A line-based server without TLS that answers one client and keeps every line it received.</summary>
    private sealed class PlaintextServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly List<string> _received = [];
        private readonly Task _serving;

        public PlaintextServer(string greeting, Func<string, string> reply)
        {
            _listener.Start();
            _serving = ServeAsync(greeting, reply);
        }

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        /// <summary>Waits until the client has disconnected, then returns what it sent.</summary>
        public async Task<List<string>> StopAsync()
        {
            await _serving;
            return _received;
        }

        private async Task ServeAsync(string greeting, Func<string, string> reply)
        {
            using var client = await _listener.AcceptTcpClientAsync();
            using var reader = new StreamReader(client.GetStream(), Encoding.ASCII);
            using var writer = new StreamWriter(client.GetStream(), Encoding.ASCII) { NewLine = "\r\n", AutoFlush = true };
            try
            {
                await writer.WriteLineAsync(greeting);
                while (await reader.ReadLineAsync() is { } line)
                {
                    _received.Add(line);
                    await writer.WriteLineAsync(reply(line));
                }
            }
            catch (IOException)
            {
                // The client closed the connection.
            }
        }

        public void Dispose() => _listener.Dispose();
    }
}
