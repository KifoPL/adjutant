using System.Net;
using System.Text;
using Adjutant.Core.Providers;
using Microsoft.Graph;

namespace Adjutant.Tests.Providers;

/// <summary>
/// The filters that a contact search sends to Microsoft Graph.
/// </summary>
[TestClass]
public class GraphContactSearchTests
{
    /// <summary>Has one contact found by its address, and that one plus another found by name.</summary>
    private sealed class Handler(bool refuseExtraFilters) : HttpMessageHandler
    {
        public List<string> Filters { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var filter = System.Web.HttpUtility.ParseQueryString(request.RequestUri!.Query)["$filter"]!;
            Filters.Add(filter);
            if (refuseExtraFilters && !filter.Contains("displayName"))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)
                {
                    Content = new StringContent("""{"error":{"code":"ErrorInvalidUrlQueryFilter","message":"No."}}""",
                        Encoding.UTF8, "application/json")
                });
            }
            var value = filter.StartsWith("emailAddresses") ? """{"id":"c1"}""" : """{"id":"c1"},{"id":"c2"}""";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($$"""{"value":[{{value}}]}""", Encoding.UTF8, "application/json")
            });
        }
    }

    private static async Task<(string[] Ids, List<string> Filters)> FindAsync(
        string query, int count = 50, bool refuseExtraFilters = false)
    {
        var handler = new Handler(refuseExtraFilters);
        var graph = new GraphServiceClient(new HttpClient(handler), new BearerTokenAuthenticationProvider("token"));
        var found = await GraphContactSearch.FindAsync(graph, query, count, CancellationToken.None);
        return (found.Select(c => c.Id!).ToArray(), handler.Filters);
    }

    [TestMethod]
    public async Task AName_SearchesNamesAndCompany_WithTheApostropheEscaped()
    {
        var (_, filters) = await FindAsync("O'Brien");

        CollectionAssert.AreEqual(
            new[]
            {
                "startswith(displayName,'O''Brien') or startswith(givenName,'O''Brien') or startswith(surname,'O''Brien')",
                "startswith(companyName,'O''Brien')"
            },
            filters);
    }

    [TestMethod]
    public async Task AnAddress_IsAlsoLookedUpAsAnAddress()
    {
        var (ids, filters) = await FindAsync("pat.o'brien@example.com");

        Assert.AreEqual("emailAddresses/any(a:a/address eq 'pat.o''brien@example.com')", filters[0]);
        Assert.HasCount(3, filters);
        CollectionAssert.AreEqual(new[] { "c1", "c2" }, ids);
    }

    [TestMethod]
    public async Task ARefusedCompanyOrAddressFilter_DoesNotFailTheSearchByName() =>
        CollectionAssert.AreEqual(new[] { "c1", "c2" }, (await FindAsync("a@example.com", refuseExtraFilters: true)).Ids);

    [TestMethod]
    public async Task TheResults_StayWithinCount() =>
        CollectionAssert.AreEqual(new[] { "c1" }, (await FindAsync("a@example.com", count: 1)).Ids);
}
