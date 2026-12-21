using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using QuantumCore.Networking.Cipher;

namespace QuantumCore.Networking.Manifest;

public enum ManifestError
{
    None,
    TooLarge,
    BadSignature,
    Malformed,
    UnsupportedFormat,
    Expired,
    NotYetValid,
    ValidityTooLong,
    Older,
    BadFile,
    BadPath,
    DuplicatePath,
    BadRealm,
    BadKey,
    /// <summary>The same version as the last one seen, with other content</summary>
    SameVersionOtherContent,
    /// <summary>A path that is a file and also the folder of another</summary>
    FileAndFolder,
}

/// <summary>A manifest whose signature verified and whose content passed the reader; only <see cref="ManifestSigning.TryOpen"/> makes one</summary>
public sealed class VerifiedManifest
{
    internal VerifiedManifest(ReleaseManifest manifest, string contentHash)
    {
        Manifest = manifest;
        ContentHash = contentHash;
    }

    public ReleaseManifest Manifest { get; }

    /// <summary>SHA-256 of the bytes of the file, in lower-case hex: the client keeps it with the version</summary>
    public string ContentHash { get; }
}

/// <summary>
/// Signing and reading of the release manifest (ADR-006). The signature is ECDSA P-256 (r ‖ s, 64 bytes) over
/// SHA-256("QCX-MANIFEST-1", 0, the exact bytes of the file): a context of its own, so it cannot be mistaken for the
/// signature of the cipher (whose transcript starts with "QCX-CIPHER-1"). The content is only read after the signature verifies.
/// </summary>
public static class ManifestSigning
{
    public const int MaxManifestBytes = 4 * 1024 * 1024;
    public const int MaxFiles = 100_000;
    public const int MaxRealms = 64;
    public const int SignatureSize = CipherConstants.SignatureSize;
    public static readonly TimeSpan MaxValidity = TimeSpan.FromDays(14);
    public static readonly TimeSpan ClockSkew = TimeSpan.FromMinutes(10);

    private static readonly byte[] Label = "QCX-MANIFEST-1\0"u8.ToArray();
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = false,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 8,
        AllowTrailingCommas = false,
        ReadCommentHandling = JsonCommentHandling.Disallow,
        WriteIndented = true,
    };

    private static byte[] Digest(ReadOnlySpan<byte> manifest)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Label);
        hash.AppendData(manifest);
        return hash.GetHashAndReset();
    }

    public static byte[] Sign(ECDsa privateKey, ReadOnlySpan<byte> manifest)
    {
        ArgumentNullException.ThrowIfNull(privateKey);
        return privateKey.SignHash(Digest(manifest), DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
    }

    public static bool Verify(ECDsa publicKey, ReadOnlySpan<byte> manifest, ReadOnlySpan<byte> signature)
    {
        ArgumentNullException.ThrowIfNull(publicKey);
        if (signature.Length != SignatureSize) return false;
        try
        {
            return publicKey.VerifyHash(Digest(manifest), signature, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    /// <summary>The bytes of the manifest as the file is written (what gets signed)</summary>
    public static byte[] Serialize(ReleaseManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        return JsonSerializer.SerializeToUtf8Bytes(manifest, Json);
    }

    /// <summary>
    /// Verifies the signature (against any of <paramref name="trustedKeys"/>: the current and the next signing key) and only
    /// then reads the content and checks it: format, validity, version, paths, realms and keys.
    /// </summary>
    /// <param name="lastSeenVersion">The highest version this client has accepted so far (0 if none); an older one is refused.
    /// The same one is accepted only with the same content (<paramref name="lastSeenHash"/>, the <c>ContentHash</c> kept with it).
    /// The caller stores the version and the hash of the result when it takes the manifest into use</param>
    public static ManifestError TryOpen(ReadOnlySpan<byte> manifest, ReadOnlySpan<byte> signature,
        IReadOnlyList<ECDsa> trustedKeys, DateTimeOffset now, long lastSeenVersion, string? lastSeenHash,
        out VerifiedManifest? result)
    {
        ArgumentNullException.ThrowIfNull(trustedKeys);
        result = null;
        if (manifest.Length is 0 or > MaxManifestBytes) return ManifestError.TooLarge;
        var signed = false;
        foreach (var key in trustedKeys) signed |= Verify(key, manifest, signature);
        if (!signed) return ManifestError.BadSignature;

        ReleaseManifest? m;
        try
        {
            m = JsonSerializer.Deserialize<ReleaseManifest>(manifest, Json);
        }
        catch (Exception e) when (e is JsonException or NotSupportedException or ArgumentException)
        {
            return ManifestError.Malformed;
        }

        var error = Validate(m, now, lastSeenVersion);
        if (error != ManifestError.None) return error;
        var hash = Convert.ToHexStringLower(SHA256.HashData(manifest));
        if (m!.Version == lastSeenVersion && lastSeenHash is not null && lastSeenHash != hash)
            return ManifestError.SameVersionOtherContent;
        result = new VerifiedManifest(m, hash);
        return ManifestError.None;
    }

    private static ManifestError Validate(ReleaseManifest? m, DateTimeOffset now, long lastSeenVersion)
    {
        if (m?.Files is null || m.Realms is null) return ManifestError.Malformed;
        if (m.Format != ReleaseManifest.CurrentFormat) return ManifestError.UnsupportedFormat;
        if (m.Version < 1) return ManifestError.Malformed;
        if (m.ExpiresAt <= m.IssuedAt || m.ExpiresAt - m.IssuedAt > MaxValidity) return ManifestError.ValidityTooLong;
        if (now >= m.ExpiresAt) return ManifestError.Expired;
        if (m.IssuedAt > now + ClockSkew) return ManifestError.NotYetValid;
        if (m.Version < lastSeenVersion) return ManifestError.Older;
        if (m.Files.Count > MaxFiles || m.Realms.Count > MaxRealms) return ManifestError.TooLarge;

        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in m.Files)
        {
            if (f is null || f.Path is null || f.Sha256 is null || f.Size < 0) return ManifestError.BadFile;
            if (!ManifestPath.IsSafe(f.Path)) return ManifestError.BadPath;
            if (f.Sha256.Length != 64 || !f.Sha256.All(Uri.IsHexDigit) || f.Sha256.Any(char.IsUpper)) return ManifestError.BadFile;
            if (!paths.Add(f.Path)) return ManifestError.DuplicatePath;
        }

        // a path that is a file cannot also be the folder of another (a and a/b), whatever the case
        foreach (var path in paths)
        {
            for (var i = path.IndexOf('/'); i > 0; i = path.IndexOf('/', i + 1))
            {
                if (paths.Contains(path[..i])) return ManifestError.FileAndFolder;
            }
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var r in m.Realms)
        {
            if (r?.Id is null || r.Id.Length is 0 or > 255 || r.Auth is null || r.Game is null || !ids.Add(r.Id))
                return ManifestError.BadRealm;
            foreach (var e in new[] { r.Auth, r.Game })
            {
                if (!ValidAddress(e.Address)) return ManifestError.BadRealm;
                if (e.Keys is null || e.Keys.Count is < 1 or > 2) return ManifestError.BadKey;
                var seen = new HashSet<string>();
                foreach (var k in e.Keys)
                {
                    if (k is null || !ValidKey(k) || !seen.Add(k.Fingerprint)) return ManifestError.BadKey;
                }
            }
        }

        if (m.NextSigningKey is not null && !ValidKey(m.NextSigningKey)) return ManifestError.BadKey;
        return ManifestError.None;
    }

    private static bool ValidAddress(string? address)
    {
        if (string.IsNullOrEmpty(address) || address.Length > 255) return false;
        var colon = address.LastIndexOf(':');
        return colon > 0 && ushort.TryParse(address.AsSpan(colon + 1), out var port) && port > 0;
    }

    private static bool ValidKey(ManifestKey e)
    {
        if (e.Fingerprint is null || e.PublicKey is null || e.Fingerprint.Any(char.IsUpper)) return false;
        return TryKey(e.PublicKey, out var fingerprint) && Convert.ToHexStringLower(fingerprint) == e.Fingerprint;
    }

    private static bool ValidKey(string spki) => TryKey(spki, out _);

    /// <summary>A public P-256 key in SPKI, base64: anything else (another curve, garbage) is not a key of ours</summary>
    private static bool TryKey(string spki, out byte[] fingerprint)
    {
        fingerprint = [];
        try
        {
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(spki), out _);
            if (!IsP256(key)) return false;
            fingerprint = CipherSigning.KeyFingerprint(key);
            return true;
        }
        catch (Exception e) when (e is CryptographicException or FormatException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>Whether the key is on P-256 (the only curve of ours)</summary>
    public static bool IsP256(ECDsa key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return key.KeySize == 256 && key.ExportParameters(false).Curve.Oid.Value == "1.2.840.10045.3.1.7";
    }

    /// <summary>The public key of a signing key written as base64 SPKI, for <see cref="TryOpen"/>; the caller disposes it</summary>
    public static ECDsa ImportPublicKey(string spki)
    {
        ArgumentNullException.ThrowIfNull(spki);
        var key = ECDsa.Create();
        key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(spki), out _);
        return key;
    }
}

/// <summary>What a path of the manifest may be: relative, with forward slashes, plain names only</summary>
public static class ManifestPath
{
    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$", "CLOCK$",
        "COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "COM\u00B9", "COM\u00B2", "COM\u00B3",
        "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9", "LPT\u00B9", "LPT\u00B2", "LPT\u00B3",
    };

    public const int MaxPath = 240;
    public const int MaxSegment = 100;

    public static bool IsSafe(string path)
    {
        if (string.IsNullOrEmpty(path) || path.Length > MaxPath || !path.IsNormalized(NormalizationForm.FormC)) return false;
        foreach (var segment in path.Split('/'))
        {
            // empty: a leading, trailing or doubled slash (absolute or UNC); "..": leaves the folder; ".": pointless
            if (segment.Length is 0 or > MaxSegment || segment is "." or "..") return false;
            // a drive letter, a stream (a:b), a backslash, wildcards, controls; a name ending in a dot or space is not what Windows opens
            if (segment.Any(c => c < ' ' || c == 0x7F || "\\:*?\"<>|".Contains(c))) return false;
            if (segment[^1] is '.' or ' ' || segment[0] == ' ') return false;
            var dot = segment.IndexOf('.');
            if (Reserved.Contains(dot < 0 ? segment : segment[..dot].TrimEnd(' '))) return false;
        }

        return true;
    }
}
