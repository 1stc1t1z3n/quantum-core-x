using System.Text;
using AwesomeAssertions;
using QuantumCore.API.Game.Types.Guild;
using QuantumCore.API.Game.Types.Players;
using QuantumCore.API.Packets.Guild;
using Xunit;

namespace Core.Tests;

/// <summary>
/// S1-73: the guild packets with an array of records (TPacketGCGuild: BYTE header; WORD size; BYTE subheader;
/// then the records). Exact bytes as the original sends them (guild.cpp SendListPacket, SendAllGradePacket,
/// RefreshCommentForce), with 0, 1 and N records, and read back as the packet reader does it (the header and
/// the subheader are not handed to the deserializer).
/// </summary>
public class GuildArrayPacketTests
{
    private static byte[] Serialize(QuantumCore.Networking.IPacketSerializable packet)
    {
        var bytes = new byte[packet.GetSize()];
        packet.Serialize(bytes);
        return bytes;
    }

    /// <summary>What PacketReader hands to the deserializer: the WORD size, then what follows the subheader</summary>
    private static byte[] Body(byte[] wire) => [.. wire[1..3], .. wire[4..]];

    private static byte[] Text(string value, int length)
    {
        var bytes = new byte[length];
        Encoding.ASCII.GetBytes(value).CopyTo(bytes, 0);
        return bytes;
    }

    private static byte[] Header(byte subHeader, int size) => [0x4B, (byte)size, (byte)(size >> 8), subHeader];

    // TGuildMemberPacketData: DWORD pid; BYTE grade, is_general, job, level; DWORD offer; BYTE name_flag;
    // char name[CHARACTER_NAME_MAX_LEN + 1]. 38 bytes.
    private static GuildMember Member(int i) => new()
    {
        PlayerId = 0x01020300u + (uint)i, Rank = (byte)(i + 1), IsGeneral = i % 2 == 0,
        Class = EPlayerClassGendered.SURA_MALE, Level = (byte)(10 + i), SpentExperience = 0x0A0B0C00u + (uint)i,
        IsNameSent = true, Name = $"Member{i}",
    };

    private static byte[] MemberBytes(GuildMember m) =>
    [
        .. BitConverter.GetBytes(m.PlayerId), m.Rank, (byte)(m.IsGeneral ? 1 : 0), (byte)m.Class, m.Level,
        .. BitConverter.GetBytes(m.SpentExperience), 1, .. Text(m.Name, 25),
    ];

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    public async Task GuildMemberList_IsTheOriginalLayout_AndReadsBackAsync(int count)
    {
        var packet = new GuildMemberPacket { Members = [.. Enumerable.Range(0, count).Select(Member)] };

        var wire = Serialize(packet);

        wire.Should().Equal([.. Header(0x02, 4 + 38 * count), .. packet.Members.SelectMany(MemberBytes)]);
        foreach (var read in new[]
                 {
                     GuildMemberPacket.Deserialize(Body(wire)),
                     (GuildMemberPacket)await GuildMemberPacket.DeserializeFromStreamAsync(new MemoryStream(Body(wire)))
                 })
        {
            read.Members.Should().BeEquivalentTo(packet.Members, o => o.WithStrictOrdering());
        }
    }

    // SendAllGradePacket: BYTE count (15); then per grade BYTE grade, TGuildGrade (char grade_name[9]; BYTE auth_flag)
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(15)]
    public async Task GuildRanks_AreTheOriginalLayout_AndReadBackAsync(int count)
    {
        var packet = new GuildRankPacket
        {
            Ranks =
            [
                .. Enumerable.Range(1, count).Select(i => new GuildRankDataPacket
                {
                    Rank = (byte)i, Name = $"Rank{i}", Permissions = (GuildRankPermissions)(i % 16)
                })
            ]
        };

        var wire = Serialize(packet);

        wire.Should().Equal([
            .. Header(0x03, 5 + 11 * count), 15,
            .. packet.Ranks.SelectMany(r => (byte[])[r.Rank, .. Text(r.Name, 9), (byte)r.Permissions])
        ]);
        foreach (var read in new[]
                 {
                     GuildRankPacket.Deserialize(Body(wire)),
                     (GuildRankPacket)await GuildRankPacket.DeserializeFromStreamAsync(new MemoryStream(Body(wire)))
                 })
        {
            read.Length.Should().Be(15);
            read.Ranks.Should().BeEquivalentTo(packet.Ranks, o => o.WithStrictOrdering());
        }
    }

    // RefreshCommentForce: BYTE count; then per comment DWORD id; char name[CHARACTER_NAME_MAX_LEN + 1];
    // char content[GUILD_COMMENT_MAX_LEN + 1]. 80 bytes.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(12)]
    public async Task GuildNews_IsTheOriginalLayout_AndReadsBackAsync(int count)
    {
        var packet = new GuildNews[count];
        for (var i = 0; i < count; i++)
        {
            packet[i] = new GuildNews { NewsId = 1000u + (uint)i, PlayerName = $"Writer{i}", Message = $"Hello {i}" };
        }

        var news = new GuildNewsPacket { News = packet };
        var wire = Serialize(news);

        wire.Should().Equal([
            .. Header(0x09, 5 + 80 * count), (byte)count,
            .. packet.SelectMany(n =>
                (byte[])[.. BitConverter.GetBytes(n.NewsId), .. Text(n.PlayerName, 25), .. Text(n.Message, 51)])
        ]);
        foreach (var read in new[]
                 {
                     GuildNewsPacket.Deserialize(Body(wire)),
                     (GuildNewsPacket)await GuildNewsPacket.DeserializeFromStreamAsync(new MemoryStream(Body(wire)))
                 })
        {
            read.News.Should().BeEquivalentTo(packet, o => o.WithStrictOrdering());
        }
    }

    [Fact]
    public void GuildMemberList_SizeThatIsNotWholeRecords_IsRefused()
    {
        var body = Body(Serialize(new GuildMemberPacket { Members = [Member(0)] }));
        body[0] -= 1; // 41 instead of 42: one byte short of a whole record

        var read = () => GuildMemberPacket.Deserialize(body);

        read.Should().Throw<InvalidDataException>();
    }

    // PR #86 review: a uint size below the static part (6) must not wrap into a huge array, and no array of
    // records gets past the read buffer (like CheckSize for byte arrays). ServerStatusPacket has a uint size;
    // 4098 is above the buffer (4096) and still whole 3-byte records, so only the cap refuses it.
    [Theory]
    [InlineData(2u)]
    [InlineData(4098u)]
    public async Task RecordArray_SizeOutOfRange_IsRefusedAsync(uint size)
    {
        var read = () => QuantumCore.API.Packets.ServerStatusPacket.DeserializeFromStreamAsync(
            new MemoryStream(BitConverter.GetBytes(size))).AsTask();

        await read.Should().ThrowAsync<InvalidDataException>();
    }
}
