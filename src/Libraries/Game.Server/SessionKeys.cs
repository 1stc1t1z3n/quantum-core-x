using QuantumCore.API;
using QuantumCore.Cache;
using QuantumCore.Caching;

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
            Username = connection.Username, AccountId = accountId, Ip = connection.RemoteIpAddress.ToString()
        }, ExpiresIn.ThirtySeconds);
    }
}
