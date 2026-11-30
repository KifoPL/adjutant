using System.Text.Json;
using Adjutant.Core.Configuration;
using Adjutant.Core.Models;
using Spectre.Console;

namespace Adjutant.Cli.Commands;

internal static class AccountConfigurationEntry
{
    /// <summary>
    /// Reads an account entry. Hand-edited numbers and booleans are read as text, so one account's
    /// settings never make a command about another account fail.
    /// </summary>
    public static AccountInfo Read(Dictionary<string, JsonElement> account) => AccountConfigJson.ReadAccount(account);

    public static void AddOrReplace(List<Dictionary<string, object>> accounts, string accountId, Dictionary<string, object> account)
    {
        var index = accounts.FindIndex(a =>
            (a.TryGetValue("Id", out var id) || a.TryGetValue("id", out id)) &&
            string.Equals(id?.ToString(), accountId, StringComparison.OrdinalIgnoreCase));

        if (index < 0)
        {
            AnsiConsole.MarkupLine($"[green]Adding new account '{accountId}'...[/]");
            accounts.Add(account);
            return;
        }

        var previous = accounts[index];
        var existingId = (previous.TryGetValue("Id", out var id) ? id : previous["id"]).ToString();
        if (!string.Equals(existingId, accountId, StringComparison.Ordinal))
            throw new InvalidOperationException($"Use the existing account ID '{existingId}' exactly as written.");

        foreach (var property in new[] { "Owner", "owner", "OrganizationId", "organizationId" })
        {
            if (previous.TryGetValue(property, out var value))
                account[property] = value;
        }

        AnsiConsole.MarkupLine($"[yellow]Account '{accountId}' already exists. Updating...[/]");
        accounts[index] = account;
    }
}
