namespace QuantumCore.API;

/// <summary>
/// Tells whether an account belongs to staff (a character of it has command permissions). The login server uses it to keep such accounts out of
/// the site's password changes. <c>null</c> is "not known": the answer cannot be given now, and whoever asks must refuse.
/// </summary>
public interface IStaffAccounts
{
    /// <summary>The shared-cache key where the game server publishes the staff account ids, with an expiry, for a login server that runs apart from it</summary>
    public const string CacheKey = "staff:accounts";

    Task<bool?> IsStaffAsync(Guid accountId, CancellationToken token = default);
}
