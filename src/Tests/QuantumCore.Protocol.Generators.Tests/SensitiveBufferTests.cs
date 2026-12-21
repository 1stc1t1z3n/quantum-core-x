using System.Buffers;
using AwesomeAssertions;
using QuantumCore.Auth.Packets;
using QuantumCore.Networking;
using Xunit;

namespace Core.Tests;

/// <summary>The read buffer of a packet that carries a password goes back to the pool cleared</summary>
public class SensitiveBufferTests
{
    [Fact]
    public async Task SensitivePacket_ReturnsTheReadBufferClearedAsync()
    {
        var packet = new LoginRequest {Username = "user", Password = "secret", EncryptKey = [1, 2, 3, 4]};
        var wire = new byte[packet.GetSize()];
        packet.Serialize(wire);
        // leave the pool's thread-local slot holding a dirty buffer, which the read below rents
        var dirty = ArrayPool<byte>.Shared.Rent(NetworkingConstants.BufferSize);
        Array.Fill(dirty, (byte)0xAA);
        ArrayPool<byte>.Shared.Return(dirty);

        await LoginRequest.DeserializeFromStreamAsync(new MemoryStream(wire[1..^1]));

        var again = ArrayPool<byte>.Shared.Rent(NetworkingConstants.BufferSize);
        try { again.Should().OnlyContain(b => b == 0); }
        finally { ArrayPool<byte>.Shared.Return(again); }
    }
}
