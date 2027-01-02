using System.Net;
using System.Text;
using Adjutant.Core.Models;
using Adjutant.Core.Providers;
using Adjutant.Core.Services;
using Adjutant.Tests.Helpers;
using MailKit.Search;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Graph;

namespace Adjutant.Tests.Providers;

/// <summary>
/// How each provider applies the date range of a search. The last day belongs to the range, which
/// <c>search_emails</c> passes as the last moment of that day.
/// </summary>
[TestClass]
public class EmailSearchDateTests
{
    private const string SecondPage = "https://graph.microsoft.com/v1.0/me/messages?$skiptoken=p2";

    private static readonly DateTime From = new(2026, 12, 1);
    private static readonly DateTime EndOfTo = new DateTime(2026, 12, 4).AddTicks(-1);

    /// <summary>Returns the given pages in order.</summary>
    private sealed class Pages(params string[] pages) : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request.RequestUri!);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(pages[Requests.Count - 1], Encoding.UTF8, "application/json")
            });
        }
    }

    private static GraphServiceClient Client(Pages pages) =>
        new(new HttpClient(pages), new BearerTokenAuthenticationProvider("token"));

    private static string Page(string? next, params (string Id, string Received)[] messages)
    {
        var value = string.Join(",", messages.Select(m => $$"""{"id":"{{m.Id}}","receivedDateTime":"{{m.Received}}"}"""));
        return next is null ? $$"""{"value":[{{value}}]}""" : $$"""{"value":[{{value}}],"@odata.nextLink":"{{next}}"}""";
    }

    [TestMethod]
    public async Task Graph_WithDates_ReadsOnUntilTheRangeIsFilled()
    {
        var pages = new Pages(
            Page(SecondPage, ("late", "2026-12-20T12:00:00Z"), ("next-day", "2026-12-04T00:00:00Z")),
            Page(null, ("last-day", "2026-12-03T18:00:00Z"), ("first-day", "2026-12-01T00:00:00Z"), ("early", "2026-11-30T23:59:59Z")));

        var found = await GraphMailSearch.FindAsync(Client(pages), "invoice", null, 20, From, EndOfTo, null, CancellationToken.None);

        CollectionAssert.AreEqual(new[] { "last-day", "first-day" }, found.Select(m => m.Id).ToArray());
        Assert.AreEqual(2, pages.Requests.Count);
    }

    [TestMethod]
    public async Task Graph_WithoutDates_AsksForOnePageOfCount()
    {
        var pages = new Pages(Page(SecondPage, ("a", "2026-12-20T12:00:00Z")));

        var found = await GraphMailSearch.FindAsync(Client(pages), "invoice", "inbox", 5, null, null, null, CancellationToken.None);

        Assert.AreEqual("a", found.Single().Id);
        var request = Uri.UnescapeDataString(pages.Requests.Single().ToString());
        StringAssert.Contains(request, "/mailFolders/inbox/messages?");
        StringAssert.Contains(request, "$top=5");
    }

    [TestMethod]
    public void Gmail_AsksForEverythingBeforeTheDayAfter() =>
        Assert.AreEqual("invoice after:2026/12/01 before:2026/12/04",
            GoogleProviderService.BuildSearchQuery("invoice", false, From, EndOfTo));

    [TestMethod]
    public void Imap_AsksForEverythingBeforeTheDayAfter()
    {
        var query = (BinarySearchQuery)ImapProviderService.BuildSearchQuery("", false, From, EndOfTo);

        Assert.AreEqual(SearchTerm.DeliveredBefore, query.Right.Term);
        Assert.AreEqual(new DateTime(2026, 12, 4), ((DateSearchQuery)query.Right).Date);
        var after = (DateSearchQuery)((BinarySearchQuery)query.Left).Right;
        Assert.AreEqual(SearchTerm.DeliveredAfter, after.Term);
        Assert.AreEqual(From, after.Date);
    }

    [TestMethod]
    public async Task Json_IncludesTheLastDay()
    {
        var path = Path.Combine(Path.GetTempPath(), $"adjutant-dates-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(path, """
            [{"id":"early","subject":"plan","receivedDateTime":"2026-11-30T23:59:59Z"},
             {"id":"last-day","subject":"plan","receivedDateTime":"2026-12-03T18:00:00Z"},
             {"id":"next-day","subject":"plan","receivedDateTime":"2026-12-04T00:00:00Z"}]
            """);
        try
        {
            var account = TestData.CreateAccount(id: "json", provider: "json", domains: [],
                providerConfig: new() { ["source"] = "local", ["emailsFilePath"] = path });
            var registry = new IAccountRegistryCreateExpectations();
            registry.Setups.GetAccountAsync("json").ReturnValue(Task.FromResult<AccountInfo?>(account));
            var provider = new JsonCalendarProviderService(NullLogger<JsonCalendarProviderService>.Instance,
                registry.Instance(), new IM365AuthenticationServiceCreateExpectations().Instance(),
                httpClientFactory: null!);

            var found = await provider.SearchEmailsAsync("json", "plan", fromDate: From, toDate: EndOfTo);

            Assert.AreEqual("last-day", found.Single().Id);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
