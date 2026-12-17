using Adjutant.Core.Models;

namespace Adjutant.Core.Providers;

/// <summary>
/// The OAuth scopes of a Microsoft account (Microsoft 365 or Outlook.com), as its effective
/// <see cref="AccountInfo.ProviderConfig"/> sets them in <c>scopes</c> (a comma-separated list,
/// from the account or from its provider record). Sign-in and token acquisition both read them
/// here, so a record that limits the scopes limits what the user consents to and what the
/// server asks for.
/// </summary>
public static class AccountScopes
{
    public const string Key = "scopes";

    /// <summary>The configured scopes, or null when the account sets none (use the provider's defaults).</summary>
    public static string[]? FromConfig(AccountInfo account)
    {
        if (!account.ProviderConfig.TryGetValue(Key, out var value) || string.IsNullOrWhiteSpace(value))
            return null;

        var scopes = value
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return scopes.Length > 0 ? scopes : null;
    }

    /// <summary>The configured scopes, or <paramref name="defaults"/> when the account sets none.</summary>
    public static string[] Resolve(AccountInfo account, string[] defaults) => FromConfig(account) ?? defaults;
}
