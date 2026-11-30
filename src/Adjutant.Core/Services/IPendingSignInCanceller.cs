namespace Adjutant.Core.Services;

/// <summary>
/// Cancels provider sign-ins that are still running for an account (a device-code flow, a
/// pending OAuth consent). Credentials are cleared only after this, so a sign-in that finishes
/// late cannot store tokens again.
/// </summary>
public interface IPendingSignInCanceller
{
    void CancelPendingSignIns(string accountId);
}
