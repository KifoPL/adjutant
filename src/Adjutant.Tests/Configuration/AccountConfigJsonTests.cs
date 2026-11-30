using System.Text.Json;
using Adjutant.Core.Configuration;

namespace Adjutant.Tests.Configuration;

/// <summary>
/// The CLI reads every account entry when it looks for OneDrive borrowers. A hand-edited number or
/// boolean in another account must not make that fail.
/// </summary>
[TestClass]
public class AccountConfigJsonTests
{
    private static List<Dictionary<string, JsonElement>> Accounts(string json) =>
        JsonSerializer.Deserialize<List<Dictionary<string, JsonElement>>>(json)!;

    [TestMethod]
    public void ReadAccount_NumbersAndBooleans_AreReadAsTheConfigurationBinderReadsThem()
    {
        var accounts = Accounts("""
            [
              { "Id": "mail", "DisplayName": "Mail", "Provider": "imap",
                "ProviderConfig": { "imapHost": "imap.example.com", "imapPort": 993, "useSsl": true,
                                    "legacy": false, "ratio": 1.5, "nested": { "a": "b" }, "list": [1], "nothing": null } },
              { "id": 42, "displayName": "Numbered", "provider": "json", "owner": "owner@example.com",
                "providerConfig": { "authAccountId": "work" } }
            ]
            """);

        var mail = AccountConfigJson.ReadAccount(accounts[0]);
        Assert.AreEqual("mail", mail.Id);
        Assert.AreEqual("993", mail.ProviderConfig["imapPort"]);
        Assert.AreEqual("True", mail.ProviderConfig["useSsl"]);
        Assert.AreEqual("False", mail.ProviderConfig["LEGACY"]);
        Assert.AreEqual("1.5", mail.ProviderConfig["ratio"]);
        Assert.IsFalse(mail.ProviderConfig.ContainsKey("nested"));
        Assert.IsFalse(mail.ProviderConfig.ContainsKey("list"));
        Assert.IsFalse(mail.ProviderConfig.ContainsKey("nothing"));

        var numbered = AccountConfigJson.ReadAccount(accounts[1]);
        Assert.AreEqual("42", numbered.Id);
        Assert.AreEqual("owner@example.com", numbered.Owner);
        Assert.AreEqual("work", numbered.ProviderConfig["authAccountId"]);
    }

    [TestMethod]
    public void ReadAccount_NonStringOwnerOrProviderConfig_DoesNotThrow()
    {
        var account = AccountConfigJson.ReadAccount(Accounts("""
            [ { "Id": "odd", "Owner": { "email": "x" }, "Provider": true, "ProviderConfig": "not an object" } ]
            """)[0]);

        Assert.IsNull(account.Owner);
        Assert.AreEqual("True", account.Provider);
        Assert.AreEqual(0, account.ProviderConfig.Count);
    }
}
