using System.Security.Cryptography;
using QuantumCore.Networking.Cipher;
using QuantumCore.Networking.Manifest;

namespace QuantumCore.HeadlessClient;

/// <summary>
/// What the client knows of a realm that has the cipher (ADR-005): in production it comes from the signed manifest.
/// The keys are the servers' public signing keys; the client accepts a server only if it signs with one of them.
/// </summary>
/// <param name="Realm">The realm, as the servers sign it</param>
/// <param name="Required">The realm's servers are in <c>Required</c> mode (the manifest says so): the hello says the client
/// does not talk without the cipher. In <c>Optional</c> mode it is not set</param>
/// <param name="AuthKey">Public key of the auth server</param>
/// <param name="GameKey">Public key of the game server</param>
public sealed record CipherClientOptions(string Realm, bool Required, ECDsa AuthKey, ECDsa GameKey)
{
    /// <summary>The next key of the auth server, if the manifest has one (rotation)</summary>
    public ECDsa? AuthNextKey { get; init; }

    /// <summary>The next key of the game server, if the manifest has one (rotation)</summary>
    public ECDsa? GameNextKey { get; init; }

    /// <summary>The key of <paramref name="service"/> whose fingerprint is <paramref name="fingerprint"/> (the one the server named
    /// in its accept), or null if the client knows none like it</summary>
    public ECDsa? FindKey(CipherService service, ReadOnlySpan<byte> fingerprint)
    {
        foreach (var key in service == CipherService.Auth ? new[] { AuthKey, AuthNextKey } : [GameKey, GameNextKey])
        {
            if (key is not null && CipherSigning.KeyFingerprint(key).AsSpan().SequenceEqual(fingerprint)) return key;
        }

        return null;
    }

    /// <summary>The keys and the mode of a realm of a manifest that <see cref="ManifestSigning.TryOpen"/> has verified (ADR-006)</summary>
    public static CipherClientOptions FromManifest(VerifiedManifest manifest, string realm)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        var r = manifest.Manifest.FindRealm(realm) ?? throw new ArgumentException("The manifest has no such realm", nameof(realm));
        return new CipherClientOptions(r.Id, r.CipherRequired, r.Auth.Keys[0].Import(), r.Game.Keys[0].Import())
        {
            AuthNextKey = r.Auth.Keys.Count > 1 ? r.Auth.Keys[1].Import() : null,
            GameNextKey = r.Game.Keys.Count > 1 ? r.Game.Keys[1].Import() : null,
        };
    }
}
