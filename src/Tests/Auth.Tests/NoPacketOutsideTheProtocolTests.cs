using System.Reflection;
using AwesomeAssertions;
using QuantumCore.Auth;
using QuantumCore.Networking;
using Xunit;

namespace Auth.Tests;

/// <summary>
/// The auth server reads only the packets of <see cref="ProtocolPackets"/>: a packet declared in Auth.Server would
/// never be registered, without a warning (SB-04)
/// </summary>
public class NoPacketOutsideTheProtocolTests
{
    [Fact]
    public void AuthServer_DeclaresNoPacket()
    {
        typeof(AuthServer).Assembly.GetTypes()
            .Where(x => x.GetCustomAttribute<PacketAttribute>() != null)
            .Select(x => x.FullName)
            .Should().BeEmpty("packets live in QuantumCore.Protocol (ProtocolPackets)");
    }
}
