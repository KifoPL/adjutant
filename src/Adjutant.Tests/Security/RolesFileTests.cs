using Adjutant.Core.Security;
using Microsoft.Extensions.Logging.Abstractions;

namespace Adjutant.Tests.Security;

/// <summary>
/// The roles file next to the user store keeps the roles and disables when a build from before
/// roles rewrites the store (a downgrade) or the store is removed. Without it the one-time
/// upgrade would run again and make every listed address, members included, an instance
/// administrator.
/// </summary>
[TestClass]
public class RolesFileTests
{
    private string _directory = "";
    private string _file = "";

    [TestInitialize]
    public void CreateTempDirectory()
    {
        _directory = Path.Combine(Path.GetTempPath(), "adjutant-roles-file-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
        _file = Path.Combine(_directory, "admin-users.json");
    }

    [TestCleanup]
    public void RemoveTempDirectory()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);
    }

    private AdminUserStore CreateStore() => new(NullLogger<AdminUserStore>.Instance, _file);

    /// <summary>An upgraded store: one administrator, one member added later, one disabled member.</summary>
    private AdminUserStore UpgradedStore()
    {
        var store = CreateStore();
        Assert.IsTrue(store.MigrateRoles(["admin@example.com"]));
        store.RecordSignIn("admin@example.com", "google", "a");
        store.RecordSignIn("member@example.com", "google", "m");
        store.RecordSignIn("off@example.com", "google", "o");
        store.SetEnabled("off@example.com", false);
        return store;
    }

    /// <summary>What a build from before roles writes: the users, without version, role or enabled.</summary>
    private void RewriteAsAnOlderBuild() => File.WriteAllText(_file, """
        { "users": [
          { "email": "admin@example.com", "provider": "google", "subject": "a",
            "firstSeenUtc": "2026-01-01T00:00:00Z", "lastSeenUtc": "2026-01-01T00:00:00Z" },
          { "email": "member@example.com", "provider": "google", "subject": "m",
            "firstSeenUtc": "2026-01-01T00:00:00Z", "lastSeenUtc": "2026-01-01T00:00:00Z" },
          { "email": "off@example.com", "provider": "google", "subject": "o",
            "firstSeenUtc": "2026-01-01T00:00:00Z", "lastSeenUtc": "2026-01-01T00:00:00Z" }
        ] }
        """);

    [TestMethod]
    public void AfterADowngrade_TheRolesAndDisablesAreRestored_AndTheUpgradeDoesNotRunAgain()
    {
        UpgradedStore();
        RewriteAsAnOlderBuild();

        var store = CreateStore();
        var ranAgain = store.MigrateRoles(["admin@example.com", "member@example.com", "off@example.com"]);

        Assert.IsFalse(ranAgain, "the upgrade must not promote the members again");
        Assert.AreEqual(UserRole.InstanceAdmin, store.GetRole("admin@example.com"));
        Assert.AreEqual(UserRole.Member, store.GetRole("member@example.com"));
        Assert.IsFalse(store.IsEnabled("off@example.com"), "a disabled user stays disabled");
        Assert.AreEqual("a", store.Find("admin@example.com")!.Subject, "the subject binding of the file is kept");
    }

    [TestMethod]
    public void AfterTheStoreIsRemoved_TheRolesAreRestored()
    {
        UpgradedStore();
        File.Delete(_file);

        var store = CreateStore();

        Assert.IsFalse(store.MigrateRoles(["admin@example.com", "member@example.com"]));
        Assert.AreEqual(UserRole.InstanceAdmin, store.GetRole("admin@example.com"));
        Assert.AreEqual(UserRole.Member, store.GetRole("member@example.com"));
        Assert.IsFalse(store.IsEnabled("off@example.com"));
        Assert.IsFalse(store.Find("admin@example.com")!.HasSignedIn, "the subject binds again at the next sign-in");
    }

    [TestMethod]
    public void BeforeTheUpgrade_NoRolesFileIsWritten()
    {
        // A sign-in recorded before the upgrade ran must not leave a roles file behind: the next
        // start would then restore "everyone is a member" instead of upgrading.
        var store = CreateStore();
        store.RecordSignIn("admin@example.com", "google", "a");

        Assert.IsFalse(File.Exists(store.RolesFilePath));
        Assert.IsTrue(CreateStore().MigrateRoles(["admin@example.com"]));
        Assert.IsTrue(File.Exists(store.RolesFilePath));
    }

    [TestMethod]
    public void AStoreOfThisVersionWithoutARolesFile_GetsOneAtStart()
    {
        UpgradedStore();
        File.Delete(CreateStore().RolesFilePath);

        Assert.IsFalse(CreateStore().MigrateRoles(["admin@example.com"]));

        Assert.IsTrue(File.Exists(CreateStore().RolesFilePath));
    }

    [TestMethod]
    public void ADamagedRolesFile_StopsTheStart_InsteadOfUpgradingAgain()
    {
        var store = UpgradedStore();
        RewriteAsAnOlderBuild();
        File.WriteAllText(store.RolesFilePath, "{ not json");

        Assert.ThrowsExactly<InvalidOperationException>(() => { CreateStore(); });
    }
}
