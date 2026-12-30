using Adjutant.Core.Configuration;
using Adjutant.Core.Models;
using Adjutant.Core.Providers;
using Adjutant.Core.Security;
using Adjutant.Core.Services;
using Adjutant.Tests.Helpers;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging.Abstractions;
using MimeKit;

namespace Adjutant.Tests.Providers;

/// <summary>
/// Where an IMAP account's deleted messages and sent copies go. The default names are Gmail's, so
/// other servers need the folder that they mark themselves.
/// </summary>
[TestClass]
public class ImapSentAndTrashFolderTests
{
    private static ImapProviderService CreateProvider(ScriptedImapServer server, params (string Key, string Value)[] settings)
    {
        var config = new Dictionary<string, string> { ["username"] = "user@example.com", ["password"] = "secret" };
        foreach (var (key, value) in settings)
            config[key] = value;
        var account = TestData.CreateAccount(id: "acc-1", provider: "imap", providerConfig: config);

        var registry = new IAccountRegistryCreateExpectations();
        registry.Setups.GetAccountAsync("acc-1").ReturnValue(Task.FromResult<AccountInfo?>(account));
        return new ImapProviderService(registry.Instance(),
            new PasswordProtector(new EphemeralDataProtectionProvider()),
            new TestOptionsMonitor<AdjutantConfiguration>(new AdjutantConfiguration()),
            NullLogger<ImapProviderService>.Instance)
        {
            OpenImap = (_, ct) => server.ConnectAsync(ct)
        };
    }

    private static async Task FileSentCopyAsync(ImapProviderService provider)
    {
        var message = new MimeMessage { Subject = "Hi", Body = new TextPart("plain") { Text = "Text" } };
        await provider.FileSentCopyAsync(await provider.ResolveConfigAsync("acc-1"), message, CancellationToken.None);
    }

    [TestMethod]
    public async Task WithoutGmailsFolders_UsesTheOnesTheServerMarks()
    {
        using var server = new ScriptedImapServer(
            [("Gesendet", "\\Sent"), ("Papierkorb", "\\Trash")], specialUse: true);
        var provider = CreateProvider(server);

        await provider.DeleteEmailAsync("acc-1", "INBOX/1/7");
        await FileSentCopyAsync(provider);

        CollectionAssert.AreEqual(new[] { "Papierkorb" }, server.Copied);
        CollectionAssert.AreEqual(new[] { "Gesendet" }, server.Appended);

        server.Opened.Clear();
        await provider.GetEmailsAsync("acc-1", folder: "trash");
        await provider.GetEmailsAsync("acc-1", folder: "sentitems");
        CollectionAssert.AreEqual(new[] { "Papierkorb", "Gesendet" }, server.Opened);
    }

    [TestMethod]
    public async Task ConfiguredFolders_WinOverTheOnesTheServerMarks()
    {
        using var server = new ScriptedImapServer(
            [("Gesendet", "\\Sent"), ("Papierkorb", "\\Trash"), ("Outgoing", ""), ("Bin", "")], specialUse: true);
        var provider = CreateProvider(server, ("sentFolder", "Outgoing"), ("trashFolder", "Bin"));

        await provider.DeleteEmailAsync("acc-1", "INBOX/1/7");
        await FileSentCopyAsync(provider);

        CollectionAssert.AreEqual(new[] { "Bin" }, server.Copied);
        CollectionAssert.AreEqual(new[] { "Outgoing" }, server.Appended);
    }

    [TestMethod]
    public async Task WithNeither_TheErrorNamesTheSetting()
    {
        using var server = new ScriptedImapServer([("Other", "")], specialUse: true);
        var provider = CreateProvider(server);

        var delete = await Assert.ThrowsExactlyAsync<ProviderOperationException>(
            () => provider.DeleteEmailAsync("acc-1", "INBOX/1/7"));
        var file = await Assert.ThrowsExactlyAsync<ProviderOperationException>(() => FileSentCopyAsync(provider));

        StringAssert.Contains(delete.Message, "'trashFolder'");
        StringAssert.Contains(file.Message, "'sentFolder'");
        Assert.AreEqual(0, server.Copied.Count + server.Appended.Count);
    }
}
