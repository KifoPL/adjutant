using Adjutant.Core.Utilities;
using Microsoft.Graph;
using Microsoft.Graph.Models;

namespace Adjutant.Core.Providers;

/// <summary>
/// Text search over messages in Microsoft Graph, shared by the Microsoft 365 and Outlook.com
/// providers.
/// </summary>
internal static class GraphMailSearch
{
    private static readonly string[] Select =
        ["id", "subject", "from", "toRecipients", "ccRecipients", "receivedDateTime", "isRead", "hasAttachments", "bodyPreview", "isDraft", "flag"];

    /// <summary>
    /// Finds up to <paramref name="count"/> messages, newest first. Graph can't combine
    /// <c>$search</c> with <c>$filter</c> or <c>$orderby</c>, so the dates and
    /// <paramref name="wanted"/> are checked here, over as many pages as it takes. Without a
    /// folder it searches the whole mailbox, except Deleted Items: pass that folder to search it.
    /// </summary>
    public static async Task<List<Message>> FindAsync(
        GraphServiceClient graph, string query, string? folderId, int count,
        DateTime? fromDate, DateTime? toDate, Func<Message, bool>? wanted, CancellationToken ct)
    {
        var pickOut = wanted is not null || fromDate.HasValue || toDate.HasValue;
        var top = pickOut ? GraphMailFlags.SearchPageSize : count;
        var search = GraphSearchQueryBuilder.Build(query);

        var page = folderId is null
            ? await graph.Me.Messages.GetAsync(config =>
            {
                config.QueryParameters.Top = top;
                config.QueryParameters.Select = Select;
                config.QueryParameters.Search = search;
            }, ct)
            : await graph.Me.MailFolders[folderId].Messages.GetAsync(config =>
            {
                config.QueryParameters.Top = top;
                config.QueryParameters.Select = Select;
                config.QueryParameters.Search = search;
            }, ct);

        return pickOut
            ? await GraphMailFlags.CollectAsync(graph, page, count, fromDate, toDate, wanted ?? (_ => true), ct)
            : page?.Value?.Take(count).ToList() ?? [];
    }
}
