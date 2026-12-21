using System.Security.Cryptography;
using System.Text.Json.Serialization;
using QuantumCore.Networking.Cipher;

namespace QuantumCore.Networking.Manifest;

/// <summary>A file of the release: path relative to the folder (forward slashes), SHA-256 in lower-case hex and size in bytes</summary>
public sealed record ManifestFile(
    [property: JsonRequired] string Path,
    [property: JsonRequired] string Sha256,
    [property: JsonRequired] long Size)
{
    /// <summary>Whether <paramref name="content"/> is this file: same size and same hash</summary>
    public bool Matches(ReadOnlySpan<byte> content) =>
        content.Length == Size && HashEquals(SHA256.HashData(content));

    /// <summary>The same for a stream; reads at most <see cref="Size"/> + 1 bytes</summary>
    public async Task<bool> MatchesAsync(Stream content, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = await content.ReadAsync(buffer, cancellationToken)) > 0)
        {
            total += read;
            if (total > Size) return false;
            hash.AppendData(buffer, 0, read);
        }

        return total == Size && HashEquals(hash.GetHashAndReset());
    }

    private bool HashEquals(byte[] actual) => CryptographicOperations.FixedTimeEquals(actual, Convert.FromHexString(Sha256));

    /// <summary>The path inside <paramref name="root"/>; throws if it would leave it (a manifest that passed the reader never does)</summary>
    public string Resolve(string root)
    {
        ArgumentNullException.ThrowIfNull(root);
        var full = System.IO.Path.GetFullPath(System.IO.Path.Combine(root, Path));
        var prefix = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(root)) + System.IO.Path.DirectorySeparatorChar;
        if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The path leaves the folder");
        return full;
    }
}

/// <summary>A public signing key of a server (SPKI, base64); <c>Fingerprint</c> is the first 8 bytes of the SHA-256 of that key in
/// hex (the same one the server sends in the <c>CipherAccept</c>)</summary>
public sealed record ManifestKey(
    [property: JsonRequired] string Fingerprint,
    [property: JsonRequired] string PublicKey)
{
    public static ManifestKey For(ECDsa publicKey)
    {
        ArgumentNullException.ThrowIfNull(publicKey);
        return new ManifestKey(Convert.ToHexStringLower(CipherSigning.KeyFingerprint(publicKey)),
            Convert.ToBase64String(publicKey.ExportSubjectPublicKeyInfo()));
    }

    /// <summary>The key; the caller disposes it</summary>
    public ECDsa Import()
    {
        var key = ECDsa.Create();
        try
        {
            key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(PublicKey), out _);
            return key;
        }
        catch
        {
            key.Dispose();
            throw;
        }
    }
}

/// <summary>A server of a realm: where it is and its keys, 1 or 2 (the current one and the next, for the rotation, ADR-005)</summary>
public sealed record ManifestEndpoint(
    [property: JsonRequired] string Address,
    [property: JsonRequired] IReadOnlyList<ManifestKey> Keys)
{
    public static ManifestEndpoint For(string address, ECDsa current, ECDsa? next = null)
    {
        ArgumentNullException.ThrowIfNull(current);
        return new ManifestEndpoint(address, next is null ? [ManifestKey.For(current)] : [ManifestKey.For(current), ManifestKey.For(next)]);
    }
}

/// <summary>A realm: its servers and whether the cipher is required there (the client takes the mode from here, ADR-005)</summary>
public sealed record ManifestRealm(
    [property: JsonRequired] string Id,
    [property: JsonRequired] bool CipherRequired,
    [property: JsonRequired] ManifestEndpoint Auth,
    [property: JsonRequired] ManifestEndpoint Game);

/// <summary>
/// The release manifest (ADR-006): what the client downloads, the realms and their keys. <c>Version</c> only goes up;
/// <c>NextSigningKey</c> (SPKI, base64) is the key that will sign after the current one, so the client can learn it.
/// </summary>
public sealed record ReleaseManifest(
    [property: JsonRequired] int Format,
    [property: JsonRequired] long Version,
    [property: JsonRequired] DateTimeOffset IssuedAt,
    [property: JsonRequired] DateTimeOffset ExpiresAt,
    [property: JsonRequired] IReadOnlyList<ManifestFile> Files,
    [property: JsonRequired] IReadOnlyList<ManifestRealm> Realms,
    string? NextSigningKey = null)
{
    public const int CurrentFormat = 1;

    public ManifestRealm? FindRealm(string id) => Realms.FirstOrDefault(r => r.Id == id);
}
