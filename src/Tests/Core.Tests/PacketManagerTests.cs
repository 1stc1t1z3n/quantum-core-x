using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using QuantumCore.API.Packets;
using QuantumCore.API.Packets.Shop;
using QuantumCore.Networking;
using Xunit;

namespace Core.Tests;

public class PacketManagerTests
{
    private static readonly Type[] PacketTypes =
        [typeof(Attack), typeof(CharacterMove), typeof(ChatIncoming), typeof(ItemUse), typeof(ShopBuy)];

    [Fact]
    public void TryGetPacketInfo_ConcurrentFirstLookups_AllSucceed()
    {
        // S1-22: the type lookup used to be filled lazily from connection threads; two connections asking for a
        // type nobody had asked for yet corrupted it (or threw), breaking every packet of that server.
        const int threads = 8;
        const int iterations = 300;
        // IPacketSerializable has static abstract members, so it cannot be a generic argument (no LINQ over it)
        var packets = new IPacketSerializable[PacketTypes.Length];
        for (var p = 0; p < packets.Length; p++) packets[p] = (IPacketSerializable)Activator.CreateInstance(PacketTypes[p])!;

        for (var i = 0; i < iterations; i++)
        {
            var manager = new PacketManager(NullLogger<PacketManager>.Instance, PacketTypes);
            using var barrier = new Barrier(threads);
            var results = new bool[threads][];
            var exceptions = new Exception?[threads];
            var workers = Enumerable.Range(0, threads).Select(n => new Thread(() =>
            {
                try
                {
                    barrier.SignalAndWait();
                    results[n] = new bool[packets.Length];
                    for (var p = 0; p < packets.Length; p++)
                    {
                        results[n][p] = manager.TryGetPacketInfo(packets[p], out var info) &&
                                        info.PacketType == packets[p].GetType();
                    }
                }
                catch (Exception e)
                {
                    exceptions[n] = e;
                }
            })).ToArray();

            foreach (var worker in workers) worker.Start();
            foreach (var worker in workers) worker.Join();

            exceptions.Should().AllSatisfy(e => e.Should().BeNull(), $"iteration {i}");
            results.Should().AllSatisfy(r => r.Should().AllBeEquivalentTo(true), $"iteration {i}");
        }
    }

    [Fact]
    public void IsSubPacketDefinition_OnlyForHeadersWithSubPackets()
    {
        var manager = new PacketManager(NullLogger<PacketManager>.Instance, PacketTypes);

        manager.IsSubPacketDefinition(ShopBuy.Header).Should().BeTrue();
        manager.IsSubPacketDefinition(Attack.Header).Should().BeFalse();
        manager.IsSubPacketDefinition(0xFF).Should().BeFalse();
    }
}
