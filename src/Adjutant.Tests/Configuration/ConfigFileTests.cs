using Adjutant.Auth;
using Adjutant.Core.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Primitives;

namespace Adjutant.Tests.Configuration;

/// <summary>
/// appsettings.json holds every account and console setting, so no writer may lose what another
/// one saved, and no failed write may damage the file.
/// </summary>
[TestClass]
[DoNotParallelize]
public class ConfigFileTests
{
    private string _tempDir = "";
    private string? _originalEnv;

    private string ConfigPath => Path.Combine(_tempDir, "appsettings.json");

    [TestInitialize]
    public void Setup()
    {
        _originalEnv = Environment.GetEnvironmentVariable(ConfigurationPaths.ConfigEnvVariable);
        _tempDir = Path.Combine(Path.GetTempPath(), "adjutant-configfile-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        Environment.SetEnvironmentVariable(ConfigurationPaths.ConfigEnvVariable, _tempDir);
    }

    [TestCleanup]
    public void Cleanup()
    {
        Environment.SetEnvironmentVariable(ConfigurationPaths.ConfigEnvVariable, _originalEnv);
        Directory.Delete(_tempDir, recursive: true);
    }

    [TestMethod]
    public async Task AccountsAndAllowList_SavedAtTheSameTime_AreAllKept()
    {
        var accounts = new AccountConfigurationService(NullLogger<AccountConfigurationService>.Instance);
        var allowList = new AdminAuthConfigurationService(NullLogger<AdminAuthConfigurationService>.Instance);

        const int count = 25;
        await Task.WhenAll(Enumerable.Range(0, count).SelectMany(i => new[]
        {
            Task.Run(() => accounts.AddAccountAsync(Helpers.TestData.CreateAccount(id: $"acc-{i}", provider: "ics",
                providerConfig: new() { ["icsUrl"] = "https://example.com/feed.ics" }))),
            Task.Run(() => allowList.AddAllowedEmailAsync($"user{i}@example.com"))
        }));

        Assert.HasCount(count, (await accounts.GetAllAccountsFromConfigAsync()).ToList());
        Assert.HasCount(count, (await allowList.GetAllowedEmailsAsync()).ToList());
    }

    [TestMethod]
    public async Task Write_ThatFails_KeepsTheOldFileAndLeavesNothingBehind()
    {
        await File.WriteAllTextAsync(ConfigPath, "old");

        await Assert.ThrowsAsync<OperationCanceledException>(
            () => ConfigFile.WriteAsync(ConfigPath, "new", new CancellationToken(canceled: true)));

        Assert.AreEqual("old", await File.ReadAllTextAsync(ConfigPath));
        CollectionAssert.AreEqual(new[] { ConfigPath }, Directory.GetFiles(_tempDir));
    }

    [TestMethod]
    [OSCondition(ConditionMode.Exclude, OperatingSystems.Windows)]
    public async Task Write_KeepsAccessRightsAndSymbolicLink()
    {
        var target = Path.Combine(_tempDir, "real.json");
        await File.WriteAllTextAsync(target, "old");
        const UnixFileMode mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.GroupWrite;
#pragma warning disable CA1416 // Excluded on Windows above
        File.SetUnixFileMode(target, mode);
        File.CreateSymbolicLink(ConfigPath, target);

        await ConfigFile.WriteAsync(ConfigPath, "new");

        Assert.AreEqual("new", await File.ReadAllTextAsync(target));
        Assert.AreEqual(mode, File.GetUnixFileMode(target));
#pragma warning restore CA1416
        Assert.IsNotNull(new FileInfo(ConfigPath).LinkTarget);
    }

    [TestMethod]
    public async Task Write_IsSeenByReloadOnChange()
    {
        await File.WriteAllTextAsync(ConfigPath, """{ "Value": "old" }""");
        using var configuration = (ConfigurationRoot)new ConfigurationBuilder()
            .AddJsonFile(ConfigPath, optional: false, reloadOnChange: true).Build();
        var reloaded = new TaskCompletionSource();
        using var registration = ChangeToken.OnChange(configuration.GetReloadToken, () => reloaded.TrySetResult());

        await ConfigFile.WriteAsync(ConfigPath, """{ "Value": "new" }""");

        await reloaded.Task.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.AreEqual("new", configuration["Value"]);
    }
}
