using System.Security.Cryptography;
using System.Text;

namespace QuantumCore.Networking.Cipher;

/// <summary>The transcript of the negotiation and the server's signature over it (ADR-005, section 2)</summary>
public static class CipherSigning
{
    private static readonly byte[] Label = "QCX-CIPHER-1"u8.ToArray();

    /// <summary>
    /// T = SHA-256(label, service, realm (u16 LE length + UTF-8), mode, hello, accept up to the signature), the packets as
    /// they go on the wire, header included. The client rebuilds it from what it expects of the endpoint.
    /// </summary>
    public static byte[] Transcript(CipherService service, string realm, CipherServerMode mode,
        ReadOnlySpan<byte> hello, ReadOnlySpan<byte> acceptSigned)
    {
        ArgumentNullException.ThrowIfNull(realm);
        if (hello.Length != CipherConstants.HelloSize)
            throw new ArgumentException("Not a CipherHello", nameof(hello));
        if (acceptSigned.Length != CipherConstants.AcceptSignedSize)
            throw new ArgumentException("Not the signed part of a CipherAccept", nameof(acceptSigned));
        if (service is not (CipherService.Auth or CipherService.Game))
            throw new ArgumentOutOfRangeException(nameof(service));
        if (mode is not (CipherServerMode.Optional or CipherServerMode.Required))
            throw new ArgumentOutOfRangeException(nameof(mode));
        var realmBytes = Encoding.UTF8.GetBytes(realm);
        if (realmBytes.Length > ushort.MaxValue) throw new ArgumentException("Realm too long", nameof(realm));

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Label);
        hash.AppendData([(byte)service]);
        hash.AppendData([(byte)realmBytes.Length, (byte)(realmBytes.Length >> 8)]);
        hash.AppendData(realmBytes);
        hash.AppendData([(byte)mode]);
        hash.AppendData(hello);
        hash.AppendData(acceptSigned);
        return hash.GetHashAndReset();
    }

    /// <summary>Serializes a packet with its header, as it goes on the wire</summary>
    public static byte[] Wire(IPacketSerializable packet)
    {
        ArgumentNullException.ThrowIfNull(packet);
        var bytes = new byte[packet.GetSize()];
        packet.Serialize(bytes);
        return bytes;
    }

    /// <summary>The first 75 bytes of the wire form of an accept (the signature is not in them)</summary>
    public static byte[] AcceptSignedBytes(CipherAccept accept) => Wire(accept)[..CipherConstants.AcceptSignedSize];

    /// <summary>r then s, 64 bytes (IEEE P1363)</summary>
    public static byte[] Sign(ECDsa key, ReadOnlySpan<byte> transcript)
    {
        ArgumentNullException.ThrowIfNull(key);
        return key.SignHash(transcript, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
    }

    public static bool Verify(ECDsa publicKey, ReadOnlySpan<byte> transcript, ReadOnlySpan<byte> signature)
    {
        ArgumentNullException.ThrowIfNull(publicKey);
        if (signature.Length != CipherConstants.SignatureSize) return false;
        try
        {
            return publicKey.VerifyHash(transcript, signature, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    /// <summary>The first 8 bytes of the SHA-256 of the public key (SPKI): what names a signing key</summary>
    public static byte[] KeyFingerprint(ECDsa key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return SHA256.HashData(key.ExportSubjectPublicKeyInfo())[..CipherConstants.FingerprintSize];
    }
}
