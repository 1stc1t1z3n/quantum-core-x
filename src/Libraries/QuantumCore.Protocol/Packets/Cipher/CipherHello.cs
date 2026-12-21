using QuantumCore.Networking;

namespace QuantumCore.Networking.Cipher;

/// <summary>
/// ADR-005: the client asks for the cipher (CG 0xF6). 68 bytes, no sequence.
/// TPacketCGCipherHello { BYTE header; BYTE version; BYTE flags; BYTE point[65]; }
/// A server with <c>Hosting:Cipher:Mode</c> Off closes the connection on it, as it does on an unknown header.
/// </summary>
[Packet(0xF6, EDirection.INCOMING)]
[PacketGenerator]
public sealed partial class CipherHello
{
    /// <summary>Bit 0 of <see cref="Flags"/>: the client does not talk without the cipher</summary>
    public const byte RequireCipher = 1;

    [Field(0)] public byte Version { get; set; } = CipherConstants.Version;

    [Field(1)] public byte Flags { get; set; }

    /// <summary>The ephemeral P-256 public point, uncompressed (0x04, X, Y)</summary>
    [Field(2, ArrayLength = 65)] public byte[] Point { get; set; } = new byte[65];
}
