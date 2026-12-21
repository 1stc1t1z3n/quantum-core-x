using System.Net;
using System.Security.Cryptography;
using System.Text;
using QuantumCore.API;

namespace QuantumCore.Core.Networking;

/// <summary>
/// S2-09: wrong logins, counted in the shared cache so the auth and every game core see the same counts: per IP
/// address (IPv6 by /64, as <see cref="ConnectionLimiter"/>) and per account. Each failure sets the key's TTL to
/// <see cref="HostingOptions.LoginLockout"/> again, in the same step as the count.
/// </summary>
public static class LoginFailures
{
    public static string IpKey(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        var (prefix, v6) = ConnectionLimiter.KeyOf(address);
        return v6 ? $"login:failed:ip6:{prefix:x16}" : $"login:failed:ip:{prefix:x8}";
    }

    public static string AccountKey(Guid account) => $"login:failed:account:{account}";

    /// <summary>The key of a name without an account: counted like one, so both get the same answers</summary>
    public static string NameKey(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(name.Trim().ToUpperInvariant()));
        return AccountKey(new Guid(hash.AsSpan(0, 16)));
    }

    /// <summary>The failures under <paramref name="key"/>; 0 without reading when <paramref name="limit"/> is 0 (no limit)</summary>
    public static async ValueTask<int> FailuresAsync(IRedisStore store, string key, int limit)
    {
        ArgumentNullException.ThrowIfNull(store);
        return limit > 0 ? await store.GetAsync<int>(key) : 0;
    }

    /// <summary>Counts a failure (not when <paramref name="limit"/> is 0, no limit); true when it reached the limit</summary>
    public static async ValueTask<bool> CountAsync(IRedisStore store, string key, int limit, TimeSpan lockout)
    {
        ArgumentNullException.ThrowIfNull(store);
        return limit > 0 && await store.IncrAsync(key, lockout) >= limit;
    }
}
