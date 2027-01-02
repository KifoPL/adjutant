using Adjutant.Auth;
using Adjutant.Core.Models;
using Adjutant.Core.Security;
using Adjutant.HttpServer.BlazorAdmin;
using Adjutant.Tests.Helpers;
using Microsoft.AspNetCore.DataProtection;

namespace Adjutant.Tests.BlazorAdmin;

/// <summary>
/// The account form never sends a stored password to the browser, keeps it when the field is empty,
/// and does not let it go to a server that the account did not use before.
/// </summary>
[TestClass]
public class EditFormPasswordTests
{
    private static readonly PasswordProtector Protector = new(new EphemeralDataProtectionProvider());

    private static Dictionary<string, string> Config(string provider, string password) => provider switch
    {
        "imap" => new()
        {
            ["imapHost"] = "imap.example.com", ["imapPort"] = "993", ["smtpHost"] = "smtp.example.com",
            ["smtpPort"] = "587", ["username"] = "me", ["password"] = password
        },
        "dav" => new()
        {
            ["preset"] = "generic", ["caldavUrl"] = "https://dav.example.com/cal/",
            ["carddavUrl"] = "https://dav.example.com/card/", ["username"] = "me", ["password"] = password
        },
        _ => new() { ["ewsUrl"] = "https://mail.example.com/EWS/Exchange.asmx", ["username"] = "me", ["password"] = password }
    };

    private static AccountInfo Account(string provider, string password) =>
        TestData.CreateAccount(id: "a", provider: provider, providerConfig: Config(provider, password));

    private static bool IsValid(AccountInfo account) =>
        AccountValidation.ValidateProviderConfig(account.Provider, account.ProviderConfig).Item1;

    [TestMethod]
    [DataRow("imap")]
    [DataRow("dav")]
    [DataRow("exchange")]
    public void TheStoredPassword_IsNotLoaded_AndAnEmptyFieldKeepsIt(string provider)
    {
        var stored = Protector.Protect("secret");
        var form = EditAccountFormModel.FromAccountInfo(Account(provider, stored));

        Assert.AreEqual("", form.Password, "the browser must not receive the stored password");
        Assert.IsTrue(form.HasStoredPassword);

        form.DisplayName = "Renamed";
        form.Password = "  ";
        var saved = form.ToAccountInfo(Protector);

        Assert.IsFalse(form.NeedsPasswordForNewServer);
        Assert.AreEqual(stored, saved.ProviderConfig["password"]);
        Assert.IsTrue(IsValid(saved));
    }

    [TestMethod]
    [DataRow("imap")]
    [DataRow("dav")]
    [DataRow("exchange")]
    public void ANewPassword_ReplacesTheStoredOne(string provider)
    {
        var form = EditAccountFormModel.FromAccountInfo(Account(provider, Protector.Protect("secret")));
        form.Password = "rotated";

        var saved = form.ToAccountInfo(Protector).ProviderConfig["password"];

        StringAssert.StartsWith(saved, PasswordProtector.EncryptedPrefix);
        Assert.AreEqual("rotated", Protector.Unprotect(saved));
    }

    [TestMethod]
    [DataRow("imap")]
    [DataRow("dav")]
    [DataRow("exchange")]
    public void APlaintextPassword_IsEncryptedByTheNextSave(string provider)
    {
        var saved = EditAccountFormModel.FromAccountInfo(Account(provider, "plain")).ToAccountInfo(Protector).ProviderConfig["password"];

        StringAssert.StartsWith(saved, PasswordProtector.EncryptedPrefix);
        Assert.AreEqual("plain", Protector.Unprotect(saved));
    }

    [TestMethod]
    [DataRow("imap", "ImapHost", "imap.attacker.example")]
    [DataRow("imap", "SmtpHost", "smtp.attacker.example")]
    [DataRow("dav", "CalDavUrl", "https://attacker.example/cal/")]
    [DataRow("dav", "CardDavUrl", "https://attacker.example/card/")]
    [DataRow("exchange", "EwsUrl", "https://attacker.example/EWS/Exchange.asmx")]
    public void AnotherServer_NeedsThePasswordAgain(string provider, string field, string value)
    {
        var form = EditAccountFormModel.FromAccountInfo(Account(provider, Protector.Protect("secret")));
        typeof(EditAccountFormModel).GetProperty(field)!.SetValue(form, value);

        Assert.IsTrue(form.NeedsPasswordForNewServer);
        var refused = form.ToAccountInfo(Protector);
        Assert.AreEqual("", refused.ProviderConfig["password"], "the stored password must not go to the new server");
        Assert.IsFalse(IsValid(refused));

        form.Password = "typed again";
        Assert.IsFalse(form.NeedsPasswordForNewServer);
        Assert.AreEqual("typed again", Protector.Unprotect(form.ToAccountInfo(Protector).ProviderConfig["password"]));
    }

    [TestMethod]
    public void TheSameServer_KeepsThePasswordWhenAPortOrPathChanges()
    {
        var imap = EditAccountFormModel.FromAccountInfo(Account("imap", Protector.Protect("secret")));
        imap.SmtpPort = 465;
        Assert.IsFalse(imap.NeedsPasswordForNewServer);

        var dav = EditAccountFormModel.FromAccountInfo(Account("dav", Protector.Protect("secret")));
        dav.CalDavUrl = "https://DAV.example.com/other/";
        Assert.IsFalse(dav.NeedsPasswordForNewServer);
    }

    [TestMethod]
    public void APresetsServers_CountAsTheAccountsServers()
    {
        var form = EditAccountFormModel.FromAccountInfo(TestData.CreateAccount(id: "a", provider: "dav",
            providerConfig: new() { ["preset"] = "icloud", ["enableContacts"] = "false", ["username"] = "me", ["password"] = "x" }));

        form.EnableContacts = true;
        Assert.IsFalse(form.NeedsPasswordForNewServer);

        form.DavPreset = "fastmail";
        form.ApplyDavPresetDefaults();
        Assert.IsTrue(form.NeedsPasswordForNewServer);
    }

    [TestMethod]
    public void AnotherProviderRecord_NeedsThePasswordAgain()
    {
        static ProviderDefinition Record(string id, string host) => new()
        {
            Id = id, DisplayName = id, Type = "imap",
            Settings = new() { ["imapHost"] = "imap." + host, ["smtpHost"] = "smtp." + host }
        };
        var stored = Protector.Protect("secret");
        var form = EditAccountFormModel.FromAccountInfo(TestData.CreateAccount(id: "a", provider: "imap",
            providerConfig: new() { ["username"] = "me", ["password"] = stored }));
        form.LoadProviderRecord(Record("work", "example.com"));

        Assert.IsFalse(form.NeedsPasswordForNewServer);
        Assert.AreEqual(stored, form.ToAccountInfo(Protector).ProviderConfig["password"]);

        form.SelectProviderRecord(Record("other", "attacker.example"));
        Assert.IsTrue(form.NeedsPasswordForNewServer);
        Assert.AreEqual("", form.ToAccountInfo(Protector).ProviderConfig["password"]);
    }
}

/// <summary>The same rule on the page that the server really sends.</summary>
[TestClass]
[DoNotParallelize]
public class EditAccountPagePasswordTests
{
    [TestMethod]
    [DataRow("imap", """{"imapHost":"imap.example.com","smtpHost":"smtp.example.com","username":"me","password":"stored-pass-1"}""")]
    [DataRow("dav", """{"preset":"generic","caldavUrl":"https://dav.example.com/","username":"me","password":"stored-pass-1"}""")]
    [DataRow("exchange", """{"ewsUrl":"https://mail.example.com/EWS/Exchange.asmx","username":"me","password":"stored-pass-1"}""")]
    public async Task TheEditPage_DoesNotContainTheStoredPassword(string provider, string config)
    {
        using var app = new Identity.AdjutantApp(new
        {
            Adjutant = new
            {
                Accounts = new[]
                {
                    new
                    {
                        Id = "mail", DisplayName = "Mail", Provider = provider, Enabled = true,
                        ProviderConfig = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(config)
                    }
                },
                AdminToken = "test-admin-token"
            },
            AdminAuth = new { AllowedEmails = Array.Empty<string>() }
        });
        var browser = app.CreateBrowser();
        await browser.Http.GetAsync($"{Identity.AdjutantApp.TestSignInPath}?provider={AdminSessionPolicy.TokenProvider}");

        var html = await browser.Http.GetStringAsync("/admin/ui/accounts/mail/edit");

        StringAssert.Contains(html, "Stored. Leave empty to keep it.");
        Assert.IsFalse(html.Contains("stored-pass-1"), "the page must not contain the stored password");
    }
}
