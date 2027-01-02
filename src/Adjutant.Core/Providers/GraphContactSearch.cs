using Microsoft.Graph;
using Microsoft.Graph.Models;
using Microsoft.Graph.Models.ODataErrors;

namespace Adjutant.Core.Providers;

/// <summary>
/// Contact search over Microsoft Graph, shared by the Microsoft 365 and Outlook.com providers.
/// </summary>
internal static class GraphContactSearch
{
    private static readonly string[] Select =
        ["id", "displayName", "givenName", "surname", "emailAddresses", "mobilePhone", "businessPhones", "homePhones", "jobTitle", "companyName", "department", "homeAddress", "businessAddress", "otherAddress", "birthday", "personalNotes", "createdDateTime", "lastModifiedDateTime"];

    /// <summary>
    /// Finds contacts whose name or company starts with the query, or that have it as an email
    /// address. Graph matches a contact's address only as a whole (<c>eq</c>).
    /// </summary>
    public static async Task<List<Contact>> FindAsync(
        GraphServiceClient graph, string query, int count, CancellationToken ct)
    {
        var text = query.Trim().Replace("'", "''");
        var found = new List<Contact>();

        if (text.Contains('@'))
            found.AddRange(await TryGetAsync($"emailAddresses/any(a:a/address eq '{text}')"));

        found.AddRange(await GetAsync(
            $"startswith(displayName,'{text}') or startswith(givenName,'{text}') or startswith(surname,'{text}')",
            orderBy: ["displayName"]));
        found.AddRange(await TryGetAsync($"startswith(companyName,'{text}')"));

        return found.DistinctBy(c => c.Id).Take(count).ToList();

        // Requests of their own: Graph doesn't document these filters combined with others. If it
        // refuses one, the search by name still works.
        async Task<List<Contact>> TryGetAsync(string filter)
        {
            try
            {
                return await GetAsync(filter);
            }
            catch (ODataError ex) when (ex.ResponseStatusCode == 400)
            {
                return [];
            }
        }

        async Task<List<Contact>> GetAsync(string filter, string[]? orderBy = null)
        {
            var page = await graph.Me.Contacts.GetAsync(config =>
            {
                config.QueryParameters.Top = count;
                config.QueryParameters.Filter = filter;
                config.QueryParameters.Orderby = orderBy;
                config.QueryParameters.Select = Select;
            }, ct);
            return page?.Value ?? [];
        }
    }
}
