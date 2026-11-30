namespace Adjutant.Core.Services;

/// <summary>
/// Reports accounts that the configuration removed, or changed so that they connect in a
/// different way (another owner, provider or provider setting). Providers drop the connections
/// and data that they cached for such an account.
/// </summary>
public interface IAccountChangeNotifier
{
    /// <summary>Raised with the ID of each removed or changed account.</summary>
    event Action<string>? AccountChanged;
}

public static class AccountChangeNotifierExtensions
{
    /// <summary>
    /// Calls <paramref name="invalidate"/> with the ID of each account that the registry removes
    /// or changes. Does nothing when the registry does not report changes (for example a test double).
    /// </summary>
    public static void OnAccountChanged(this IAccountRegistry registry, Action<string> invalidate)
    {
        if (registry is IAccountChangeNotifier notifier)
            notifier.AccountChanged += invalidate;
    }
}
