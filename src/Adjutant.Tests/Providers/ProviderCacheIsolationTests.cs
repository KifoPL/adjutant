using System.Net;
using Adjutant.Core.Configuration;
using Adjutant.Core.Models;
using Adjutant.Core.Providers;
using Adjutant.Core.Services;
using Adjutant.Tests.Helpers;
using Microsoft.Extensions.Logging.Abstractions;
using Rocks;

namespace Adjutant.Tests.Providers;

/// <summary>
/// Providers cache feeds and files per account ID. When an account is removed and another
/// owner adds an account with the same ID, the new account must never get the old one's data.
/// </summary>
[TestClass]
public class ProviderCacheIsolationTests
{
    private const string FeedUrl = "https://example.com/feed.ics";

    private static AccountInfo IcsAccount(string owner) =>
        TestData.CreateAccount(id: "shared-id", provider: "ics", owner: owner,
            providerConfig: new() { ["icsUrl"] = FeedUrl });

    private static readonly DateTime From = new(2026, 9, 20);
    private static readonly DateTime To = new(2026, 9, 30);

    [TestMethod]
    public async Task Ics_NewOwnerOfTheSameAccountId_DoesNotGetTheCachedFeed()
    {
        var registry = new SwitchableRegistry(IcsAccount("alice@example.com"));
        var feed = new FeedHandler();
        var provider = new IcsProviderService(NullLogger<IcsProviderService>.Instance, registry, new HandlerFactory(feed));

        Assert.AreEqual(1, (await provider.GetCalendarEventsAsync("shared-id", null, From, To)).Count());

        // Alice's account is replaced by Bob's under the same ID, and the feed is now unreachable:
        // neither the fresh cache nor the stale fallback may serve Alice's events.
        registry.Account = IcsAccount("bob@example.com");
        feed.Fail = true;
        await Assert.ThrowsExactlyAsync<HttpRequestException>(
            () => provider.GetCalendarEventsAsync("shared-id", null, From, To));
    }

    [TestMethod]
    public async Task Ics_AccountRemovedFromConfiguration_DropsItsCachedFeed()
    {
        var alice = IcsAccount("alice@example.com");
        var monitor = new TestOptionsMonitor<AdjutantConfiguration>(new AdjutantConfiguration { Accounts = [alice] });
        using var registry = new AccountRegistry(monitor, NullLogger<AccountRegistry>.Instance);
        var feed = new FeedHandler();
        var provider = new IcsProviderService(NullLogger<IcsProviderService>.Instance, registry, new HandlerFactory(feed));

        await provider.GetCalendarEventsAsync("shared-id", null, From, To);
        await provider.GetCalendarEventsAsync("shared-id", null, From, To);
        Assert.AreEqual(1, feed.Requests, "The second read uses the cache.");

        monitor.Set(new AdjutantConfiguration { Accounts = [] });
        monitor.Set(new AdjutantConfiguration { Accounts = [IcsAccount("alice@example.com")] });

        await provider.GetCalendarEventsAsync("shared-id", null, From, To);
        Assert.AreEqual(2, feed.Requests, "Removing the account dropped its cached feed.");
    }

    [TestMethod]
    public async Task Json_NewOwnerOfTheSameAccountId_DoesNotGetTheCachedFile()
    {
        var file = Path.Combine(Path.GetTempPath(), "adjutant-cache-" + Guid.NewGuid().ToString("N") + ".json");
        await File.WriteAllTextAsync(file, "[]");
        try
        {
            AccountInfo Account(string owner, string path) =>
                TestData.CreateAccount(id: "shared-id", provider: "json", owner: owner,
                    providerConfig: new() { ["source"] = "local", ["filePath"] = path });

            var registry = new SwitchableRegistry(Account("alice@example.com", file));
            var provider = new JsonCalendarProviderService(NullLogger<JsonCalendarProviderService>.Instance,
                registry, new IM365AuthenticationServiceCreateExpectations().Instance(), new HandlerFactory(new FeedHandler()));

            Assert.AreEqual(0, (await provider.GetCalendarEventsAsync("shared-id")).Count());

            // Bob's account points at a file that does not exist. Without the check, Alice's
            // cached file would answer instead.
            registry.Account = Account("bob@example.com", file + ".missing");
            await Assert.ThrowsExactlyAsync<FileNotFoundException>(() => provider.GetCalendarEventsAsync("shared-id"));
        }
        finally
        {
            File.Delete(file);
        }
    }

    /// <summary>A registry with one account that a test can replace between calls.</summary>
    private sealed class SwitchableRegistry(AccountInfo account) : IAccountRegistry
    {
        public AccountInfo Account { get; set; } = account;

        public Task<IEnumerable<AccountInfo>> GetAllAccountsAsync() => Task.FromResult<IEnumerable<AccountInfo>>([Account]);

        public Task<AccountInfo?> GetAccountAsync(string accountId) =>
            Task.FromResult(string.Equals(accountId, Account.Id, StringComparison.OrdinalIgnoreCase) ? Account : null);

        public IEnumerable<AccountInfo> GetEnabledAccounts() => [Account];

        public IEnumerable<AccountInfo> GetAccountsByProvider(string provider) => [Account];

        public IEnumerable<AccountInfo> GetAccountsByDomain(string domain) => [];
    }

    private sealed class FeedHandler : HttpMessageHandler
    {
        private const string Feed =
            "BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:-//test//EN\r\n" +
            "BEGIN:VEVENT\r\nUID:alice-1\r\nSUMMARY:Alice's appointment\r\n" +
            "DTSTART;VALUE=DATE:20260923\r\nDTEND;VALUE=DATE:20260924\r\nEND:VEVENT\r\n" +
            "END:VCALENDAR\r\n";

        public int Requests;
        public bool Fail;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Requests);
            if (Fail)
                throw new HttpRequestException("feed unreachable");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Feed) });
        }
    }

    private sealed class HandlerFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }
}
