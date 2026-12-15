using System.Security.Claims;
using Adjutant.Core.Configuration;
using Adjutant.Core.Security;
using Adjutant.HttpServer.BlazorAdmin;
using Adjutant.Tests.Helpers;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;

namespace Adjutant.Tests.BlazorAdmin;

/// <summary>
/// The console always keeps a way in: while no instance administrator can sign in, the first new
/// user who signs in becomes one, and the store applies a checked change in one step.
/// </summary>
[TestClass]
public class ReachableAdminTests
{
    private string _directory = "";
    private AdminUserStore _users = null!;
    private TestOptionsMonitor<AdminAuthConfiguration> _config = null!;
    private AdminSignInProcessor _processor = null!;

    [TestInitialize]
    public void Setup()
    {
        _directory = Path.Combine(Path.GetTempPath(), "adjutant-reachable-admin", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
        _users = new AdminUserStore(NullLogger<AdminUserStore>.Instance, Path.Combine(_directory, "admin-users.json"));
        // A domain-only allow-list where nobody signed in before the upgrade: nobody became an administrator.
        _users.MigrateRoles(["@team.example"]);

        var config = new AdminAuthConfiguration { AllowedEmails = ["@team.example"] };
        config.Providers["google"] = new AdminAuthProviderConfiguration
        {
            Authority = "https://accounts.google.com",
            ClientId = "id",
            ClientSecret = "secret"
        };
        _config = new TestOptionsMonitor<AdminAuthConfiguration>(config);
        _processor = new AdminSignInProcessor(_config, _users, new NoClaimCode(), new PendingAdminSignInStore(),
            NullLogger<AdminSignInProcessor>.Instance);
    }

    [TestCleanup]
    public void Cleanup()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);
    }

    [TestMethod]
    public async Task TheFirstSignIn_WithNoAdmin_BecomesTheInstanceAdmin_AndTheNextIsAMember()
    {
        Assert.IsTrue(_config.CurrentValue.IsTokenLoginAllowed(_users), "no administrator yet, so the token stays");

        var first = await SignInAsync("first@team.example", "s1");
        var second = await SignInAsync("second@team.example", "s2");

        Assert.AreEqual(UserRole.InstanceAdmin, _users.GetRole("first@team.example"));
        Assert.IsTrue(first.IsInRole(nameof(UserRole.InstanceAdmin)), "the session starts with the new role");
        Assert.AreEqual(UserRole.Member, _users.GetRole("second@team.example"));
        Assert.IsTrue(second.IsInRole(nameof(UserRole.Member)));
        Assert.IsFalse(_config.CurrentValue.IsTokenLoginAllowed(_users), "an administrator can sign in now");
    }

    [TestMethod]
    public async Task AMemberThatAnAdministratorAdded_KeepsTheRole()
    {
        // The administrator added the user (a record exists) before the administrator signed in.
        _users.SetRole("added@team.example", UserRole.Member);

        await SignInAsync("added@team.example", "s1");

        Assert.AreEqual(UserRole.Member, _users.GetRole("added@team.example"));
    }

    [TestMethod]
    public async Task AMemberSignIn_DoesNotTurnTheTokenOff()
    {
        _users.SetRole("admin@team.example", UserRole.InstanceAdmin);
        _users.SetRole("member@team.example", UserRole.Member);

        await SignInAsync("member@team.example", "s1");

        Assert.IsTrue(_config.CurrentValue.IsTokenLoginAllowed(_users),
            "the administrator has not signed in, so the token is the only way to manage the server");
    }

    [TestMethod]
    public void TryUpdate_DoesNotApplyARefusedChange()
    {
        _users.SetRole("admin@team.example", UserRole.InstanceAdmin);
        IReadOnlyList<AdminUser>? seenAfter = null;

        Assert.IsFalse(_users.TryUpdate("admin@team.example", u => u with { Role = UserRole.Member },
            (_, after) => { seenAfter = after; return false; }));

        Assert.AreEqual(UserRole.Member, seenAfter!.Single(u => u.Email == "admin@team.example").Role,
            "the check sees the users as they would be after the change");
        Assert.AreEqual(UserRole.InstanceAdmin, _users.GetRole("admin@team.example"));
        var reloaded = new AdminUserStore(NullLogger<AdminUserStore>.Instance, Path.Combine(_directory, "admin-users.json"));
        Assert.AreEqual(UserRole.InstanceAdmin, reloaded.GetRole("admin@team.example"));
    }

    [TestMethod]
    public void TwoDemotionsAtTheSameTime_LeaveOneAdministrator()
    {
        var config = _config.CurrentValue;
        config.AllowTokenLogin = false;
        config.AllowedEmails = ["a@team.example", "b@team.example"];
        _users.RecordSignIn("a@team.example", "google", "a");
        _users.RecordSignIn("b@team.example", "google", "b");
        _users.SetRole("a@team.example", UserRole.InstanceAdmin);
        _users.SetRole("b@team.example", UserRole.InstanceAdmin);
        var consoleUsers = new ConsoleUsers(_users, null!, _config, null!, new ConsoleAudit(NullLogger<ConsoleAudit>.Instance));
        var actor = new ConsoleActor(null, UserRole.InstanceAdmin, IsTokenSession: true);

        for (var round = 0; round < 20; round++)
        {
            _users.SetRole("a@team.example", UserRole.InstanceAdmin);
            _users.SetRole("b@team.example", UserRole.InstanceAdmin);
            var results = new string?[2];
            Parallel.Invoke(
                () => results[0] = consoleUsers.SetRole(actor, "a@team.example", UserRole.Member),
                () => results[1] = consoleUsers.SetRole(actor, "b@team.example", UserRole.Member));

            Assert.AreEqual(1, results.Count(r => r is null), "only one of the two demotions can succeed");
            Assert.AreEqual(1, new[] { "a@team.example", "b@team.example" }.Count(_users.IsInstanceAdmin));
        }
    }

    private async Task<ClaimsPrincipal> SignInAsync(string email, string subject)
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.Email, email), new Claim("sub", subject)], "test"));
        var context = new TicketReceivedContext(
            new DefaultHttpContext(),
            new AuthenticationScheme("google", null, typeof(CookieAuthenticationHandler)),
            new OpenIdConnectOptions(),
            new AuthenticationTicket(principal, new AuthenticationProperties(), "google"));

        await _processor.OnTicketReceivedAsync(context, "google");

        Assert.IsNull(context.Result, "the sign-in is admitted");
        return context.Principal!;
    }

    private sealed class NoClaimCode : IAdminClaimCodeService
    {
        public bool IsActive => false;
        public string Issue() => throw new NotSupportedException();
        public bool Validate(string? presented) => false;
        public void Consume() { }
    }
}
