using Adjutant.Core.Configuration;
using Adjutant.Core.Models;
using Adjutant.Core.Providers;
using Adjutant.Core.Security;
using Adjutant.Core.Services;
using Adjutant.Tests.Helpers;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Adjutant.Tests.Providers;

/// <summary>
/// Which folder an IMAP account's drafts go to. The draft tools and the <c>drafts</c> alias must
/// agree on it, or drafts are saved where <c>get_emails(folder: "drafts")</c> does not look.
/// </summary>
[TestClass]
public class ImapDraftsFolderTests
{
    private static ImapProviderService CreateProvider(ScriptedImapServer server, string? draftsFolder = null)
    {
        var config = new Dictionary<string, string> { ["username"] = "user@example.com", ["password"] = "secret" };
        if (draftsFolder is not null)
            config["draftsFolder"] = draftsFolder;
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

    private static Task<DraftWriteResult> CreateDraftAsync(ImapProviderService provider) =>
        provider.CreateDraftAsync("acc-1", new DraftContent { To = ["to@example.com"], Subject = "Hi", Body = "Text" });

    /// <summary>Saves a draft and lists the <c>drafts</c> alias, and checks that both used this folder.</summary>
    private static async Task AssertDraftsFolderAsync(ScriptedImapServer server, string expected, string? draftsFolder = null)
    {
        var provider = CreateProvider(server, draftsFolder);

        var draft = await CreateDraftAsync(provider);
        Assert.AreEqual($"{expected}/1/1", draft.DraftId);
        CollectionAssert.AreEqual(new[] { expected }, server.Appended);

        server.Opened.Clear();
        await provider.GetEmailsAsync("acc-1", folder: "drafts");
        CollectionAssert.AreEqual(new[] { expected }, server.Opened);
    }

    [TestMethod]
    [DataRow("Drafts")]
    [DataRow("DRAFTS")]
    public async Task WithoutSpecialUse_UsesTheFolderNamedDrafts(string name)
    {
        using var server = new ScriptedImapServer([("Sent", ""), (name, "")]);

        await AssertDraftsFolderAsync(server, name);
    }

    [TestMethod]
    public async Task WithSpecialUseButNoMarkedFolder_UsesTheFolderNamedDrafts()
    {
        using var server = new ScriptedImapServer([("Drafts", "")], specialUse: true);

        await AssertDraftsFolderAsync(server, "Drafts");
    }

    [TestMethod]
    public async Task FoldersUnderInbox_AreSearchedByTheirOwnName()
    {
        using var server = new ScriptedImapServer([("INBOX.Drafts", "")], namespacePrefix: "INBOX.");

        await AssertDraftsFolderAsync(server, "INBOX.Drafts");
    }

    [TestMethod]
    public async Task TheFolderTheServerMarks_WinsOverTheName()
    {
        using var server = new ScriptedImapServer([("Drafts", ""), ("Entwurf", "\\Drafts")], specialUse: true);

        await AssertDraftsFolderAsync(server, "Entwurf");
    }

    [TestMethod]
    public async Task TheConfiguredFolder_WinsOverTheServerAndTheName()
    {
        using var server = new ScriptedImapServer(
            [("Drafts", ""), ("Entwurf", "\\Drafts"), ("Agent", "")], specialUse: true);

        await AssertDraftsFolderAsync(server, "Agent", draftsFolder: "Agent");
    }

    [TestMethod]
    public async Task AMissingConfiguredFolder_IsAnErrorAndNotReplacedByTheName()
    {
        using var server = new ScriptedImapServer([("Drafts", "")]);

        var ex = await Assert.ThrowsExceptionAsync<ProviderOperationException>(
            () => CreateDraftAsync(CreateProvider(server, draftsFolder: "Agent")));

        StringAssert.Contains(ex.Message, "'Agent'");
        Assert.AreEqual(0, server.Appended.Count);
    }

    [TestMethod]
    [DataRow("My Drafts", "", "Archive.Drafts", "", DisplayName = "Only similar or nested names")]
    [DataRow("Drafts", "", "drafts", "", DisplayName = "Two folders with the name")]
    [DataRow("Drafts", "\\Noselect", "Sent", "", DisplayName = "A folder that can't hold messages")]
    public async Task WithoutOneClearFolder_FailsAndNamesTheSetting(
        string first, string firstAttributes, string second, string secondAttributes)
    {
        using var server = new ScriptedImapServer([(first, firstAttributes), (second, secondAttributes)]);

        var ex = await Assert.ThrowsExceptionAsync<ProviderOperationException>(
            () => CreateDraftAsync(CreateProvider(server)));

        StringAssert.Contains(ex.Message, "'draftsFolder'");
        Assert.AreEqual(0, server.Appended.Count);
    }
}
