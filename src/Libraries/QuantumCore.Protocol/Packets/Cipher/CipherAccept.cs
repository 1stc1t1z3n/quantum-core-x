using QuantumCore.Networking;

namespace QuantumCore.Networking.Cipher;

/// <summary>
/// ADR-005: the server's answer (GC 0xF7). 139 bytes, no sequence; the first 75 are what the signature covers.
/// TPacketGCCipherAccept { BYTE header; BYTE version; BYTE fingerprint[8]; BYTE point[65]; BYTE sig[64]; }
/// </summary>
[Packet(0xF7, EDirection.OUTGOING)]
[PacketGenerator]
public sealed partial class CipherAccept
{
    [Field(0)] public byte Version { get; set; } = CipherConstants.Version;

    /// <summary>First 8 bytes of the SHA-256 of the signing key's SPKI (<see cref="CipherSigning.KeyFingerprint"/>)</summary>
    [Field(1, ArrayLength = 8)] public byte[] Fingerprint { get; set; } = new byte[8];

    [Field(2, ArrayLength = 65)] public byte[] Point { get; set; } = new byte[65];

    /// <summary>ECDSA P-256 over the transcript, r then s (IEEE P1363)</summary>
    [Field(3, ArrayLength = 64)] public byte[] Signature { get; set; } = new byte[64];
}
