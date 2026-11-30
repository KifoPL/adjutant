using Adjutant.Core.Providers;

namespace Adjutant.Tests;

[TestClass]
public static class TestAssemblySetup
{
    [AssemblyInitialize]
    public static void Initialize(TestContext context)
    {
        // The macOS Keychain is shared with real Adjutant installs. Tests that add or remove
        // accounts must not read or delete Microsoft tokens there.
        M365TokenCacheStorage.UsePlainFileForTests = true;
    }
}
