using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace QuantumCore.Management;

/// <summary>The commands are these and no others: no console, no free text (ADR-007)</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type", UnknownDerivedTypeHandling = JsonUnknownDerivedTypeHandling.FailSerialization)]
[JsonDerivedType(typeof(KickCharacterCommand), "kick-character")]
[JsonDerivedType(typeof(SendNoticeCommand), "send-notice")]
[JsonDerivedType(typeof(SanctionAccountCommand), "sanction-account")]
[JsonDerivedType(typeof(LiftSanctionCommand), "lift-sanction")]
public abstract record ManagedCommand
{
    /// <summary>The name that goes in the records and in the per-type limit</summary>
    public string TypeName => this switch
    {
        KickCharacterCommand => "kick-character",
        SendNoticeCommand => "send-notice",
        SanctionAccountCommand => "sanction-account",
        LiftSanctionCommand => "lift-sanction",
        _ => "unknown",
    };
}

public sealed record KickCharacterCommand(uint CharacterId) : ManagedCommand;

public sealed record SendNoticeCommand(string Text) : ManagedCommand
{
    public const int MaxTextLength = 200;
}

public enum ManagedSanctionKind
{
    None = 0,
    Suspend = 1,
    Ban = 2,
    Mute = 3,
}

/// <summary>Without <c>EndsAtUtc</c> it lasts until someone lifts it. <c>Reason</c> is what the player reads (up to 255)</summary>
public sealed record SanctionAccountCommand(Guid AccountId, ManagedSanctionKind Kind, DateTime? EndsAtUtc, string Reason) : ManagedCommand;

public sealed record LiftSanctionCommand(Guid AccountId, Guid SanctionId) : ManagedCommand;

/// <summary>A request as the backoffice signs it. Without <c>Channel</c> it is for the whole realm</summary>
public sealed record ManagementRequest(
    Guid Id,
    ManagedCommand Command,
    string AuthorId,
    string AuthorName,
    string Permission,
    string Reason,
    string Realm,
    int? Channel,
    DateTime ExpiresAtUtc,
    long AuditSeq,
    string AuditHash)
{
    public const int MaxReasonLength = 500;

    /// <summary>What decides "the same request": everything but the expiry and the audit line, which a legitimate repeat may bring new</summary>
    public string ContentHash()
    {
        var neutral = this with { ExpiresAtUtc = default, AuditSeq = 0, AuditHash = "" };
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(neutral, ManagementJson.Strict)));
    }
}

public enum CommandState
{
    Requested = 0,
    Accepted = 1,
    Applied = 2,
    Refused = 3,
}

public sealed record CommandReceipt(Guid Id, CommandState State, string? Detail, DateTime AtUtc)
{
    public const int MaxDetailLength = 300;
    public bool IsFinal => State is CommandState.Applied or CommandState.Refused;
}

/// <summary>
/// ECDSA P-256 (r ‖ s, 64 bytes) over SHA-256("QCX-COMMAND-1", 0, exact bytes of the body), the scheme of the manifest (ADR-006)
/// with its own label. The body is only read after the signature is verified; two public keys are accepted so one can be rotated.
/// </summary>
public static class CommandSignature
{
    public const int SignatureSize = 64;
    private const string P256 = "1.2.840.10045.3.1.7";
    private static readonly byte[] Label = "QCX-COMMAND-1\0"u8.ToArray();

    public static byte[] Digest(ReadOnlySpan<byte> body)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Label);
        hash.AppendData(body);
        return hash.GetHashAndReset();
    }

    public static byte[] Sign(ReadOnlySpan<byte> body, ECDsa key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return key.SignHash(Digest(body), DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
    }

    /// <summary>True when one of the SPKI keys (P-256 only) signed exactly these bytes</summary>
    public static bool Verify(ReadOnlySpan<byte> body, ReadOnlySpan<byte> signature, IReadOnlyList<byte[]> publicKeys)
    {
        ArgumentNullException.ThrowIfNull(publicKeys);
        if (body.Length is 0 or > ManagementOptions.MaxBodyBytes || signature.Length != SignatureSize) return false;
        var digest = Digest(body);
        var trusted = false;
        foreach (var spki in publicKeys)
        {
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(spki, out _);
            trusted |= key.KeySize == 256 && key.ExportParameters(false).Curve.Oid.Value == P256 &&
                       key.VerifyHash(digest, signature, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }

        return trusted;
    }

    /// <summary>The request, or null if it is not one (strict: unknown or repeated members are refused). Call only after <see cref="Verify"/></summary>
    public static ManagementRequest? Read(ReadOnlySpan<byte> body)
    {
        try
        {
            return JsonSerializer.Deserialize<ManagementRequest>(body, ManagementJson.Strict);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
