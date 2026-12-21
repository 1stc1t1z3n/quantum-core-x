using AwesomeAssertions;
using QuantumCore;
using QuantumCore.Networking;
using QuantumCore.Tests;

namespace Game.Tests;

/// <summary>S2-01: what the limit of <see cref="HostingOptions.MaxQueuedSendBytes"/> was chosen from</summary>
public class CrowdedZoneBytesTests
{
    [Fact]
    public void EnteringACrowdedZone_IsFarBelowTheSendLimit()
    {
        // 100 players and 200 monsters, all in view of the one that arrives
        using var world = new TickWorld(mobs: 200, players: 101);
        world.Tick();
        var player = world.Players[0];
        var connection = world.Connections[0];
        player.Move(90000, 90000);
        for (var i = 0; i < 20; i++) world.Tick(100);
        player.NearbyEntities.Should().BeEmpty("it left the crowd");

        connection.Packets = [];
        player.Move(50000, 50000);
        var perTick = new List<int>();
        for (var i = 0; i < 20; i++)
        {
            world.Tick(10);
            perTick.Add(connection.Packets.Sum(p => ((IPacketSerializable)p).GetSize()));
            connection.Packets.Clear();
        }

        player.NearbyEntities.Count.Should().BeGreaterThanOrEqualTo(250, "it sees the crowd");
        TestContext.Current.TestOutputHelper!.WriteLine("bytes per tick: " + string.Join(' ', perTick));
        perTick.Sum().Should().BeGreaterThan(5_000).And
            .BeLessThan(new HostingOptions().MaxQueuedSendBytes / 20);
    }
}
