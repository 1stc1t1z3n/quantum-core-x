using QuantumCore.API;
using QuantumCore.Cache;
using QuantumCore.Caching;
using QuantumCore.Networking;

namespace QuantumCore.Game;

public static class SessionKeys
{
    /// <summary>
    /// The client answers a <c>Warp</c> by reconnecting with the same key that <c>TokenLogin</c> consumed, right away
    /// and before the old connection's close has run. Issue it again before sending the Warp: 30 s, single use.
    /// </summary>
    public static async Task ReissueSessionKeyForWarpAsync(this ICacheManager cacheManager, IGameConnection connection)
    {
        ArgumentNullException.ThrowIfNull(cacheManager);
        ArgumentNullException.ThrowIfNull(connection);
        connection.WarpPending = true;
        if (connection.AccountId is not { } accountId || connection.SessionKey == 0)
        {
            return;
        }

        var key = $"token:{connection.SessionKey}";
        // with its TTL in one command: a crash in between left a reusable key forever
        await cacheManager.Server.SetAsync(key, new Token
        {
            Username = connection.Username, AccountId = accountId, Ip = connection.RemoteIpAddress.ToString(),
            Language = connection.Locale,
        }, ExpiresIn.ThirtySeconds);
    }

    /// <summary>
    /// The account key is what makes auth answer ALREADY, on every core, and the pongs keep it alive, for
    /// <see cref="NetworkingConstants.PingIntervalInSeconds"/> + 1 s each. While a player leaves, its save may take
    /// longer than that without a pong: the key is kept until the save ended and the session is closed (or goes on in
    /// the character selection, where the pongs take over again). During a warp the pongs still come: each renews this
    /// hold.
    /// </summary>
    internal static async Task HoldSessionDuringSaveAsync(this ICacheManager cacheManager, IGameConnection connection)
    {
        if (connection.AccountId is not { } accountId || connection.SessionKey == 0)
        {
            return;
        }

        // ponytail: without pongs, a save longer than this (database down) lets the key expire, and a core that dies while
        // saving locks the account for as long; a renewing lease if either ever matters
        // compare-and-expire in one step: a key that expired and was issued again for a new login is not ours
        await cacheManager.Shared.ExpireIfEqualsAsync($"account:token:{accountId}", connection.SessionKey,
            ExpiresIn.FiveMinutes);
        await cacheManager.Shared.ExpireIfEqualsAsync(SessionManager.OwnerKey(accountId),
            SessionManager.Owner(connection.Server, connection.SessionKey), ExpiresIn.FiveMinutes);
    }
}
