using System.Text.Json;
using Adjutant.Core.Models;

namespace Adjutant.Core.Configuration;

/// <summary>
/// Reads account entries from the raw JSON of appsettings.json, as the CLI does. Values are read
/// the way the server's configuration binder reads them, so a hand-edited number or boolean
/// (<c>"imapPort": 993</c>, <c>"useSsl": true</c>) never makes one account break a command about another.
/// </summary>
public static class AccountConfigJson
{
    /// <summary>
    /// A setting as text: strings as written, numbers as their JSON text, booleans as "True" or "False"
    /// (as the configuration binder stores them). Null for null, objects and arrays.
    /// </summary>
    public static string? AsString(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Number => value.GetRawText(),
        JsonValueKind.True => bool.TrueString,
        JsonValueKind.False => bool.FalseString,
        _ => null
    };

    /// <summary>
    /// A ProviderConfig object as a case-insensitive map. Entries with an object, array or null
    /// value are left out.
    /// </summary>
    public static Dictionary<string, string> ReadProviderConfig(JsonElement config)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (config.ValueKind != JsonValueKind.Object)
            return result;

        foreach (var property in config.EnumerateObject())
        {
            if (AsString(property.Value) is { } value)
                result[property.Name] = value;
        }
        return result;
    }

    /// <summary>Reads the first of the given property names that the entry has, as text.</summary>
    public static string? ReadString(IReadOnlyDictionary<string, JsonElement> account, params string[] names)
    {
        foreach (var name in names)
        {
            if (account.TryGetValue(name, out var value))
                return AsString(value);
        }
        return null;
    }

    /// <summary>Reads one entry of the Accounts array (PascalCase or camelCase property names).</summary>
    public static AccountInfo ReadAccount(IReadOnlyDictionary<string, JsonElement> account)
    {
        var providerConfig = account.TryGetValue("ProviderConfig", out var config) || account.TryGetValue("providerConfig", out config)
            ? ReadProviderConfig(config)
            : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var enabled = !(account.TryGetValue("Enabled", out var value) || account.TryGetValue("enabled", out value)) ||
            value.ValueKind != JsonValueKind.False;

        return new AccountInfo
        {
            Id = ReadString(account, "Id", "id") ?? "",
            DisplayName = ReadString(account, "DisplayName", "displayName") ?? "",
            Provider = ReadString(account, "Provider", "provider") ?? "",
            Owner = ReadString(account, "Owner", "owner"),
            OrganizationId = ReadString(account, "OrganizationId", "organizationId") ?? AccountInfo.DefaultOrganizationId,
            Enabled = enabled,
            ProviderConfig = providerConfig
        };
    }
}
