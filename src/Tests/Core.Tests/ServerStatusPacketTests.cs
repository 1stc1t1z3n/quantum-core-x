using AwesomeAssertions;
using QuantumCore.API.Game.Types;
using QuantumCore.API.Packets;
using Xunit;

namespace Core.Tests;

/// <summary>
/// HEADER_GC_RESPOND_CHANNELSTATUS (CInputDB::RespondChannelStatus, read by CServerStateChecker::Update):
/// <c>BYTE header; int nSize;</c> then <c>TChannelStatus { short nPort; BYTE bStatus; }</c> × nSize, then
/// <c>BYTE bSuccess</c>. nSize is the number of channels: the client reads that many statuses.
/// </summary>
public class ServerStatusPacketTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public async Task Channels_CountThenStatuses_AndReadBackAsync(int count)
    {
        var packet = new ServerStatusPacket
        {
            Statuses =
            [
                .. Enumerable.Range(0, count).Select(i => new ServerStatus
                {
                    Port = (short)(13001 + i), Status = i % 2 == 0 ? EServerStatus.ONLINE : EServerStatus.ONLINE_BUSY
                })
            ],
            IsSuccess = 1
        };
        var wire = new byte[packet.GetSize()];

        packet.Serialize(wire);

        wire.Should().Equal([
            0xD2, .. BitConverter.GetBytes(count),
            .. packet.Statuses.SelectMany(s => (byte[])[.. BitConverter.GetBytes(s.Port), (byte)s.Status]),
            1
        ]);
        foreach (var read in new[]
                 {
                     ServerStatusPacket.Deserialize(wire.AsSpan(1)),
                     (ServerStatusPacket)await ServerStatusPacket.DeserializeFromStreamAsync(
                         new MemoryStream(wire[1..]))
                 })
        {
            read.Statuses.Should().BeEquivalentTo(packet.Statuses, o => o.WithStrictOrdering());
            read.IsSuccess.Should().Be(1);
        }
    }

    // the count comes from the wire: a huge one (or a uint that would wrap) is refused, not allocated
    [Theory]
    [InlineData(1366u)]
    [InlineData(uint.MaxValue)]
    public async Task Count_AboveWhatFitsInAPacket_IsRefusedAsync(uint count)
    {
        var read = () => ServerStatusPacket.DeserializeFromStreamAsync(
            new MemoryStream(BitConverter.GetBytes(count))).AsTask();

        await read.Should().ThrowAsync<InvalidDataException>();
    }
}
