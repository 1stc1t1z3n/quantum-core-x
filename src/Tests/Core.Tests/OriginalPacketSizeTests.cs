using AwesomeAssertions;
using Core.Tests.Extensions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using QuantumCore.API.Game.Types;
using QuantumCore.API.Game.Types.Entities;
using QuantumCore.API.Game.Types.Items;
using QuantumCore.API.Packets;
using QuantumCore.API.Packets.Exchange;
using QuantumCore.API.Packets.Guild;
using QuantumCore.API.Packets.Party;
using QuantumCore.API.Packets.Quest;
using QuantumCore.API.Packets.Refine;
using QuantumCore.API.Packets.Sash;
using QuantumCore.Extensions;
using QuantumCore.Networking;
using Xunit;

namespace Core.Tests;

/// <summary>
/// Total size and field offsets of the packets that match the original protocol
/// (docs/qa/validacao-ulthar-v2.md, "Tamanhos esperados"). Sizes include the header;
/// packets sent by the client carry one extra sequence byte at the end.
/// </summary>
public class OriginalPacketSizeTests
{
    private readonly IPacketSerializer _serializer;

    public OriginalPacketSizeTests()
    {
        var services = new ServiceCollection()
            .AddCoreServices(new ConfigurationBuilder().Build())
            .AddSingleton<IPacketSerializer, DefaultPacketSerializer>()
            .AddQuantumCoreTestLogger()
            .BuildServiceProvider();
        _serializer = services.GetRequiredService<IPacketSerializer>();
    }

    /// <summary>
    /// Serializes and checks size, header, sub header and sequence byte against the original values
    /// (literals from packet.h, not from the type, so a changed [Packet]/[SubPacket] attribute fails here).
    /// </summary>
    private byte[] Serialize<T>(T packet, int originalSize, byte header, bool sequence, byte? subHeader = null)
        where T : IPacketSerializable
    {
        T.HasSequence.Should().Be(sequence, "the reader must consume the client's sequence byte exactly when it is sent");
        T.SubHeader.Should().Be(subHeader);

        var bytes = _serializer.Serialize(packet);
        bytes.Should().HaveCount(originalSize + (sequence ? 1 : 0));
        bytes[0].Should().Be(header);
        if (subHeader is not null)
        {
            bytes[1].Should().Be(subHeader.Value);
        }

        if (sequence)
        {
            bytes[^1].Should().Be(0, "the sequence byte comes after the original struct");
        }

        return bytes;
    }

    /// <summary>The server reads the payload (after header and sub header) back into the same values.</summary>
    private void ReadsBack<T>(T packet, byte[] bytes) where T : IPacketSerializable
    {
        var offset = T.SubHeader is null ? 1 : 2;
        _serializer.Deserialize<T>(bytes, offset).Should().BeEquivalentTo(packet);
    }

    private static uint U32(byte[] b, int o) => BitConverter.ToUInt32(b, o);
    private static int I32(byte[] b, int o) => BitConverter.ToInt32(b, o);
    private static ushort U16(byte[] b, int o) => BitConverter.ToUInt16(b, o);
    private static short I16(byte[] b, int o) => BitConverter.ToInt16(b, o);

    // TPacketGCSyncPosition (S2-08): the same layout as the CG one, header 0x05 and no sequence byte
    [Fact]
    public void SyncPositionOut_Is3Plus12PerElement()
    {
        var data = BitConverter.GetBytes(0x11223344u).Concat(BitConverter.GetBytes(-1000)).Concat(BitConverter.GetBytes(2000))
            .ToArray();
        var packet = new SyncPositionOut { Data = data };
        var bytes = Serialize(packet, 3 + 12, header: 0x05, sequence: false);

        U16(bytes, 1).Should().Be(3 + 12, "wSize counts the header");
        U32(bytes, 3).Should().Be(0x11223344u);
        I32(bytes, 7).Should().Be(-1000);
        I32(bytes, 11).Should().Be(2000);
        ReadsBack(packet, bytes);
    }

    // TPacketGCOwnership (S2-08): header, DWORD dwOwnerVID, DWORD dwVictimVID
    [Fact]
    public void SyncOwnership_Is9()
    {
        var packet = new SyncOwnership { OwnerVid = 0x01020304, VictimVid = 0x0A0B0C0D };
        var bytes = Serialize(packet, 9, header: 0x3E, sequence: false);

        U32(bytes, 1).Should().Be(0x01020304u);
        U32(bytes, 5).Should().Be(0x0A0B0C0Du);
        ReadsBack(packet, bytes);
    }

    // TPacketCGSyncPosition: header, WORD wSize, then N x {DWORD dwVID, long lX, long lY}
    // The handler reads the elements itself (SyncPositionHandler); the offsets below are the ones it reads.
    [Fact]
    public void SyncPosition_Is3Plus12PerElement()
    {
        var data = BitConverter.GetBytes(0x11223344u).Concat(BitConverter.GetBytes(1000)).Concat(BitConverter.GetBytes(2000))
            .Concat(BitConverter.GetBytes(0x55667788u)).Concat(BitConverter.GetBytes(3000)).Concat(BitConverter.GetBytes(4000))
            .ToArray();
        var bytes = Serialize(new SyncPosition { Data = data }, 3 + 12 * 2, header: 0x08, sequence: true);

        U16(bytes, 1).Should().Be(3 + 12 * 2, "wSize counts the header and excludes the sequence");
        U32(bytes, 3).Should().Be(0x11223344u);
        I32(bytes, 7).Should().Be(1000);
        I32(bytes, 11).Should().Be(2000);
        U32(bytes, 15).Should().Be(0x55667788u);
        I32(bytes, 19).Should().Be(3000);
        I32(bytes, 23).Should().Be(4000);
    }

    // TPacketGCAffectAdd: header, DWORD dwType, BYTE bPointIdxApplyOn, long lApplyValue, DWORD dwFlag, long lDuration, long lSPCost
    [Fact]
    public void AffectAdd_Is22()
    {
        var bytes = Serialize(new AffectAdd
        {
            Type = 101, PointApplyOn = 17, ApplyValue = -250, Flag = 0x0A0B0C0D, Duration = 300, SpCost = 45
        }, 22, header: 0x7E, sequence: false);

        U32(bytes, 1).Should().Be(101);
        bytes[5].Should().Be(17);
        I32(bytes, 6).Should().Be(-250);
        U32(bytes, 10).Should().Be(0x0A0B0C0D);
        I32(bytes, 14).Should().Be(300);
        I32(bytes, 18).Should().Be(45);
    }

    // TPacketGCAffectRemove: header, DWORD dwType, BYTE bApplyOn
    [Fact]
    public void AffectRemove_Is6()
    {
        var bytes = Serialize(new AffectRemove { Type = 0x01020304, ApplyOn = 9 }, 6, header: 0x7F, sequence: false);

        U32(bytes, 1).Should().Be(0x01020304);
        bytes[5].Should().Be(9);
    }

    // TPacketGCPartyInvite: header, DWORD leader_vid
    [Fact]
    public void PartyInvite_Is5()
    {
        var bytes = Serialize(new PartyInvite { LeaderVid = 0xCAFE0001 }, 5, header: 0x4D, sequence: false);

        U32(bytes, 1).Should().Be(0xCAFE0001);
    }

    // TPacketCGPartyInvite: header, DWORD vid
    [Fact]
    public void PartyInviteRequest_Is5()
    {
        var packet = new PartyInviteRequest { Vid = 0xCAFE0002 };
        var bytes = Serialize(packet, 5, header: 0x48, sequence: true);

        U32(bytes, 1).Should().Be(0xCAFE0002);
        ReadsBack(packet, bytes);
    }

    // TPacketCGQuestInputString: header (HEADER_CG_QUEST_INPUT_STRING 30), char msg[64 + 1]; the text, zero padded
    [Fact]
    public void QuestInputString_Is66()
    {
        var packet = new QuestInputString { Message = "train" };
        var bytes = Serialize(packet, 66, header: 0x1E, sequence: true);

        bytes[1..6].Should().Equal("train"u8.ToArray());
        bytes[6..66].Should().AllBeEquivalentTo((byte)0, "the rest of msg[65] is zero");
        ReadsBack(packet, bytes);
    }

    // TPacketCGPartyInviteAnswer: header, DWORD leader_vid, BYTE accept
    [Fact]
    public void PartyInviteAnswer_Is6()
    {
        var packet = new PartyInviteAnswer { LeaderVid = 0xCAFE0003, Accept = 1 };
        var bytes = Serialize(packet, 6, header: 0x49, sequence: true);

        U32(bytes, 1).Should().Be(0xCAFE0003);
        bytes[5].Should().Be(1);
        ReadsBack(packet, bytes);
    }

    // TPacketCGPartyRemove: header, DWORD pid
    [Fact]
    public void PartyLeave_Is5()
    {
        var packet = new PartyLeave { Pid = 4242 };
        var bytes = Serialize(packet, 5, header: 0x4A, sequence: true);

        U32(bytes, 1).Should().Be(4242);
        ReadsBack(packet, bytes);
    }

    // TPacketGCPartyAdd: header, DWORD pid, char name[CHARACTER_NAME_MAX_LEN + 1]
    [Fact]
    public void PartyAdd_Is30()
    {
        var bytes = Serialize(new PartyAdd { Pid = 777, Name = "Helder" }, 30, header: 0x4E, sequence: false);

        U32(bytes, 1).Should().Be(777);
        bytes[5..11].Should().Equal("Helder"u8.ToArray());
        bytes[11..30].Should().AllBeEquivalentTo(0, "the name is null padded to 25 bytes");
    }

    // TPacketGCPartyUpdate: header, DWORD pid, BYTE state, BYTE percent_hp, short affects[7]
    [Fact]
    public void PartyUpdate_Is21()
    {
        var bytes = Serialize(new PartyUpdate
        {
            Pid = 888, State = 3, PercentHp = 75, Affects = [11, 12, 13, 14, 15, 16, -17]
        }, 21, header: 0x4F, sequence: false);

        U32(bytes, 1).Should().Be(888);
        bytes[5].Should().Be(3);
        bytes[6].Should().Be(75);
        I16(bytes, 7).Should().Be(11);
        I16(bytes, 19).Should().Be(-17);
    }

    // TPacketGCPartyRemove: header, DWORD pid
    [Fact]
    public void PartyRemove_Is5()
    {
        var bytes = Serialize(new PartyRemove { Pid = 999 }, 5, header: 0x50, sequence: false);

        U32(bytes, 1).Should().Be(999);
    }

    // TPacketGCPartyLink: header, DWORD pid, DWORD vid
    [Fact]
    public void PartyLink_Is9()
    {
        var bytes = Serialize(new PartyLink { Pid = 1001, Vid = 0xBEEF0001 }, 9, header: 0x5B, sequence: false);

        U32(bytes, 1).Should().Be(1001);
        U32(bytes, 5).Should().Be(0xBEEF0001);
    }

    // TPacketGCPartyUnlink: header, DWORD pid, DWORD vid
    [Fact]
    public void PartyUnlink_Is9()
    {
        var bytes = Serialize(new PartyUnlink { Pid = 1002, Vid = 0xBEEF0002 }, 9, header: 0x5C, sequence: false);

        U32(bytes, 1).Should().Be(1002);
        U32(bytes, 5).Should().Be(0xBEEF0002);
    }

    // TPacketCGPartyParameter: header, BYTE bDistributeMode
    [Fact]
    public void PartyParameterIn_Is2()
    {
        var packet = new PartyParameterIn { DistributeMode = 2 };
        var bytes = Serialize(packet, 2, header: 0x4E, sequence: true);

        bytes[1].Should().Be(2);
        ReadsBack(packet, bytes);
    }

    // TPacketGCPartyParameter: header, BYTE bDistributeMode
    [Fact]
    public void PartyParameterOut_Is2()
    {
        var bytes = Serialize(new PartyParameterOut { DistributeMode = 1 }, 2, header: 0x53, sequence: false);

        bytes[1].Should().Be(1);
    }

    // TPacketGCPVP: header, DWORD dwVIDSrc, DWORD dwVIDDst, BYTE bMode
    [Fact]
    public void Pvp_Is10()
    {
        var bytes = Serialize(new Pvp { VidSrc = 0xA0000001, VidDst = 0xA0000002, Mode = 4 }, 10, header: 0x29, sequence: false);

        U32(bytes, 1).Should().Be(0xA0000001);
        U32(bytes, 5).Should().Be(0xA0000002);
        bytes[9].Should().Be(4);
    }

    // TPacketCGItemDestroy: header, TItemPos pos (BYTE window_type, WORD cell)
    [Fact]
    public void ItemDestroy_Is4()
    {
        var packet = new ItemDestroy { Window = WindowType.INVENTORY, Position = 0x0102 };
        var bytes = Serialize(packet, 4, header: 0x15, sequence: true);

        bytes[1].Should().Be((byte)WindowType.INVENTORY);
        U16(bytes, 2).Should().Be(0x0102);
        ReadsBack(packet, bytes);
    }

    // TPacketCGItemUseToItem: header, TItemPos source_pos, TItemPos target_pos (each BYTE window_type, WORD cell)
    [Fact]
    public void ItemUseToItem_Is7()
    {
        var packet = new ItemUseToItem
        {
            SourceWindow = WindowType.INVENTORY, SourcePosition = 0x0102, TargetWindow = WindowType.INVENTORY,
            TargetPosition = 0x0A0B,
        };
        var bytes = Serialize(packet, 7, header: 0x3C, sequence: true);

        bytes[1].Should().Be((byte)WindowType.INVENTORY);
        U16(bytes, 2).Should().Be(0x0102);
        bytes[4].Should().Be((byte)WindowType.INVENTORY);
        U16(bytes, 5).Should().Be(0x0A0B);
        ReadsBack(packet, bytes);
    }

    // TPacketCGFlyTargeting: header, DWORD dwTargetVID, long x, long y
    [Fact]
    public void FlyTargeting_Is13()
    {
        var packet = new FlyTargeting { TargetVid = 0xD0000001, X = 12345, Y = -6789 };
        var bytes = Serialize(packet, 13, header: 0x33, sequence: true);

        U32(bytes, 1).Should().Be(0xD0000001);
        I32(bytes, 5).Should().Be(12345);
        I32(bytes, 9).Should().Be(-6789);
        ReadsBack(packet, bytes);
    }

    // TPacketCGFlyTargeting (HEADER_CG_ADD_FLY_TARGETING): header, DWORD dwTargetVID, long x, long y
    [Fact]
    public void AddFlyTargeting_Is13()
    {
        var packet = new AddFlyTargeting { TargetVid = 0xD0000002, X = 23456, Y = -7890 };
        var bytes = Serialize(packet, 13, header: 0x35, sequence: true);

        U32(bytes, 1).Should().Be(0xD0000002);
        I32(bytes, 5).Should().Be(23456);
        I32(bytes, 9).Should().Be(-7890);
        ReadsBack(packet, bytes);
    }

    // TPacketGCFlyTargeting (HEADER_GC_FLY_TARGETING): header, DWORD dwShooterVID, DWORD dwTargetVID, long x, long y
    [Fact]
    public void Projectile_Is17()
    {
        var packet = new ProjectilePacket { Shooter = 0xA0000001, Target = 0xB0000002, TargetX = 12345, TargetY = -6789 };
        var bytes = Serialize(packet, 17, header: 0x47, sequence: false);

        U32(bytes, 1).Should().Be(0xA0000001);
        U32(bytes, 5).Should().Be(0xB0000002);
        I32(bytes, 9).Should().Be(12345);
        I32(bytes, 13).Should().Be(-6789);
    }

    // TPacketGCFlyTargeting (HEADER_GC_ADD_FLY_TARGETING): header, DWORD dwShooterVID, DWORD dwTargetVID, long x, long y
    [Fact]
    public void AddProjectile_Is17()
    {
        var packet = new AddProjectilePacket { Shooter = 0xA0000003, Target = 0, TargetX = 23456, TargetY = -7890 };
        var bytes = Serialize(packet, 17, header: 0x45, sequence: false);

        U32(bytes, 1).Should().Be(0xA0000003);
        U32(bytes, 5).Should().Be(0);
        I32(bytes, 9).Should().Be(23456);
        I32(bytes, 13).Should().Be(-7890);
    }

    // TPacketCGShoot: header, BYTE bType
    [Fact]
    public void Shoot_Is2()
    {
        var packet = new Shoot { Type = 7 };
        var bytes = Serialize(packet, 2, header: 0x36, sequence: true);

        bytes[1].Should().Be(7);
        ReadsBack(packet, bytes);
    }

    // TPacketCGTargetInfoLoad: header, DWORD dwVID
    [Fact]
    public void TargetInfoLoad_Is5()
    {
        var packet = new TargetInfoLoad { Vid = 0xE0000001 };
        var bytes = Serialize(packet, 5, header: 0x3B, sequence: true);

        U32(bytes, 1).Should().Be(0xE0000001);
        ReadsBack(packet, bytes);
    }

    // TPacketCGScriptButton: header, unsigned int idx (bit 31: ask for the quest letter's info)
    [Fact]
    public void ScriptButton_Is5()
    {
        var packet = new ScriptButton { Index = 0x80000007 };
        var bytes = Serialize(packet, 5, header: 0x42, sequence: true);

        U32(bytes, 1).Should().Be(0x80000007);
        ReadsBack(packet, bytes);
    }

    // TPacketCGTarget: header, DWORD dwVID
    [Fact]
    public void TargetChange_Is5()
    {
        var packet = new TargetChange { TargetVid = 0xE0000002 };
        var bytes = Serialize(packet, 5, header: 0x3D, sequence: true);

        U32(bytes, 1).Should().Be(0xE0000002);
        ReadsBack(packet, bytes);
    }

    // TPacketGCCharacterUpdate: header, DWORD dwVID, WORD awPart[5], BYTE bMovingSpeed, BYTE bAttackSpeed,
    // BYTE bStateFlag, DWORD dwAffectFlag[2], DWORD dwGuildID, short sAlignment, DWORD dwLevel, BYTE bPKMode,
    // DWORD dwMountVnum
    [Fact]
    public void CharacterUpdate_Is41()
    {
        var bytes = Serialize(new CharacterUpdate
        {
            Vid = 0xF0000001, Parts = [101, 102, 103, 104, 105], MoveSpeed = 150, AttackSpeed = 120,
            State = (ESpawnStateFlags)1, Affects = 0x0102030405060708, GuildId = 55, RankPoints = -1200,
            Level = 99, PvpMode = (EPvpMode)2, MountVnum = 20110
        }, 41, header: 0x13, sequence: false);

        U32(bytes, 1).Should().Be(0xF0000001);
        U16(bytes, 5).Should().Be(101);
        U16(bytes, 13).Should().Be(105);
        bytes[15].Should().Be(150);
        bytes[16].Should().Be(120);
        bytes[17].Should().Be(1);
        BitConverter.ToUInt64(bytes, 18).Should().Be(0x0102030405060708);
        U32(bytes, 26).Should().Be(55);
        I16(bytes, 30).Should().Be(-1200);
        U32(bytes, 32).Should().Be(99);
        bytes[36].Should().Be(2);
        U32(bytes, 37).Should().Be(20110);
    }

    // TPacketGCCharacterAdditionalInfo: header, DWORD dwVID, char name[CHARACTER_NAME_MAX_LEN + 1], WORD awPart[5],
    // BYTE bEmpire, DWORD dwGuildID, DWORD dwLevel, short sAlignment, BYTE bPKMode, DWORD dwMountVnum
    [Fact]
    public void CharacterInfo_Is56()
    {
        var bytes = Serialize(new CharacterInfo
        {
            Vid = 0xF0000002, Name = "Guerreiro", Parts = [201, 202, 203, 204, 205], Empire = (EEmpire)2,
            GuildId = 66, Level = 75, RankPoints = 1500, PvpMode = (EPvpMode)1, MountVnum = 20111
        }, 56, header: 0x88, sequence: false);

        U32(bytes, 1).Should().Be(0xF0000002);
        bytes[5..14].Should().Equal("Guerreiro"u8.ToArray());
        bytes[14..30].Should().AllBeEquivalentTo(0, "the name is null padded to 25 bytes");
        U16(bytes, 30).Should().Be(201);
        U16(bytes, 38).Should().Be(205);
        bytes[40].Should().Be(2);
        U32(bytes, 41).Should().Be(66);
        U32(bytes, 45).Should().Be(75);
        I16(bytes, 49).Should().Be(1500);
        bytes[51].Should().Be(1);
        U32(bytes, 52).Should().Be(20111);
    }

    // TPacketGCCharacterAdd: header, DWORD dwVID, DWORD dwLevel, DWORD dwAIFlag, float angle, long x, long y, long z,
    // BYTE bType, WORD wRaceNum, BYTE bMovingSpeed, BYTE bAttackSpeed, BYTE bStateFlag, DWORD dwAffectFlag[2]
    [Fact]
    public void SpawnCharacter_Is43()
    {
        var bytes = Serialize(new SpawnCharacter
        {
            Vid = 0xF0000003, Level = 42, AiFlag = 0x10, Angle = 90.5f, PositionX = 470000, PositionY = 960000,
            PositionZ = 300, CharacterType = (EEntityType)1, Class = 101, MoveSpeed = 140, AttackSpeed = 110,
            State = (ESpawnStateFlags)1, Affects = 0x1112131415161718
        }, 43, header: 0x01, sequence: false);

        U32(bytes, 1).Should().Be(0xF0000003);
        U32(bytes, 5).Should().Be(42);
        U32(bytes, 9).Should().Be(0x10);
        BitConverter.ToSingle(bytes, 13).Should().Be(90.5f);
        I32(bytes, 17).Should().Be(470000);
        I32(bytes, 21).Should().Be(960000);
        I32(bytes, 25).Should().Be(300);
        bytes[29].Should().Be(1);
        U16(bytes, 30).Should().Be(101);
        bytes[32].Should().Be(140);
        bytes[33].Should().Be(110);
        bytes[34].Should().Be(1);
        BitConverter.ToUInt64(bytes, 35).Should().Be(0x1112131415161718);
    }

    // TPacketGCTarget (ENABLE_VIEW_TARGET_DECIMAL_HP): header, DWORD dwVID, BYTE bHPPercent, int iMinHP, int iMaxHP
    [Fact]
    public void SetTarget_Is14()
    {
        var bytes = Serialize(new SetTarget { TargetVid = 0xF0000004, Percentage = 64, MinHp = 3200, MaxHp = 5000 }, 14, header: 0x3F, sequence: false);

        U32(bytes, 1).Should().Be(0xF0000004);
        bytes[5].Should().Be(64);
        I32(bytes, 6).Should().Be(3200);
        I32(bytes, 10).Should().Be(5000);
    }

    // TPacketGCTargetInfo (__SEND_TARGET_INFO__): header, DWORD dwVID, DWORD race, DWORD dwVnum, BYTE count
    [Fact]
    public void TargetInfo_Is14()
    {
        var bytes = Serialize(new TargetInfo { Vid = 0xF0000006, Race = 101, ItemVnum = 0x01020304, Count = 200 }, 14,
            header: 0x3A, sequence: false);

        U32(bytes, 1).Should().Be(0xF0000006);
        U32(bytes, 5).Should().Be(101);
        U32(bytes, 9).Should().Be(0x01020304);
        bytes[13].Should().Be(200);
    }

    // TPacketCGGuild (GUILD_SUBHEADER_CG_ADD_MEMBER): header, BYTE subheader, DWORD vid
    [Fact]
    public void GuildInvite_Is6()
    {
        var packet = new GuildInviteIncoming { InvitedPlayerId = 0xF0000005 };
        var bytes = Serialize(packet, 6, header: 0x50, sequence: true, subHeader: 0x00);

        U32(bytes, 2).Should().Be(0xF0000005);
        ReadsBack(packet, bytes);
    }

    // TPacketCGGuild (GUILD_SUBHEADER_CG_GUILD_INVITE_ANSWER): header, BYTE subheader, DWORD guild_id, BYTE accept
    [Fact]
    public void GuildInviteResponse_Is7()
    {
        var packet = new GuildInviteResponse { GuildId = 314, WantsToJoin = true };
        var bytes = Serialize(packet, 7, header: 0x50, sequence: true, subHeader: 0x0B);

        U32(bytes, 2).Should().Be(314);
        bytes[6].Should().Be(1);
        ReadsBack(packet, bytes);
    }

    // TPacketSash (F2-04), the same struct both ways: header, BYTE subheader, bool bWindow, DWORD dwPrice, BYTE bPos,
    // TItemPos tPos (BYTE window_type, WORD cell), DWORD dwItemVnum, DWORD dwMinAbs, DWORD dwMaxAbs; 23 bytes
    [Fact]
    public void SashRequest_Is23()
    {
        var packet = new SashRequest
        {
            Action = SashAction.Add, Combination = 1, Price = 0x01020304, Slot = 255, ItemWindow = WindowType.INVENTORY,
            ItemCell = 0x0A0B, ResultVnum = 85001, MinAbsorption = 11, MaxAbsorption = 19,
        };
        var bytes = Serialize(packet, 23, header: 0xD3, sequence: true);

        (bytes[1], bytes[2]).Should().Be(((byte)1, (byte)1));
        U32(bytes, 3).Should().Be(0x01020304u);
        (bytes[7], bytes[8]).Should().Be(((byte)255, (byte)WindowType.INVENTORY));
        U16(bytes, 9).Should().Be(0x0A0B);
        (U32(bytes, 11), U32(bytes, 15), U32(bytes, 19)).Should().Be((85001u, 11u, 19u));
        ReadsBack(packet, bytes);
    }

    [Fact]
    public void SashReply_Is23()
    {
        var packet = new SashReply
        {
            Event = SashEvent.Refined, Combination = 1, Price = 500_000, Slot = 1, ItemCell = 0x0102,
            ResultVnum = 85004, MinAbsorption = 18, MaxAbsorption = 100,
        };
        var bytes = Serialize(packet, 23, header: 0xD7, sequence: false);

        (bytes[1], bytes[2]).Should().Be(((byte)4, (byte)1));
        U32(bytes, 3).Should().Be(500_000u);
        (bytes[7], bytes[8]).Should().Be(((byte)1, (byte)WindowType.INVENTORY));
        U16(bytes, 9).Should().Be(0x0102);
        (U32(bytes, 11), U32(bytes, 15), U32(bytes, 19)).Should().Be((85004u, 18u, 100u));
        ReadsBack(packet, bytes);
    }
    // TPacketCGExchange (trades), every subheader with the same layout: header, BYTE sub_header, DWORD arg1, BYTE arg2,
    // TItemPos Pos (BYTE window_type, WORD cell); 10 bytes and the sequence byte
    [Theory]
    [InlineData(ExchangeAction.Start, 0)]
    [InlineData(ExchangeAction.ItemAdd, 1)]
    [InlineData(ExchangeAction.ItemDel, 2)]
    [InlineData(ExchangeAction.GoldAdd, 3)]
    [InlineData(ExchangeAction.Accept, 4)]
    [InlineData(ExchangeAction.Cancel, 5)]
    public void ExchangeRequest_Is10_EverySubheader(ExchangeAction action, byte subheader)
    {
        var packet = new ExchangeRequest
        {
            Action = action, Arg1 = 0x01020304, Slot = 11, Window = WindowType.INVENTORY, Cell = 0x0A0B,
        };
        var bytes = Serialize(packet, 10, header: 0x1B, sequence: true);

        bytes[1].Should().Be(subheader);
        U32(bytes, 2).Should().Be(0x01020304u);
        (bytes[6], bytes[7]).Should().Be(((byte)11, (byte)WindowType.INVENTORY));
        U16(bytes, 8).Should().Be(0x0A0B);
        ReadsBack(packet, bytes);
    }

    // The original reads an unknown subheader as no action: the byte is kept, the handler ignores it
    [Fact]
    public void ExchangeRequest_UnknownSubheader_IsReadAsItIs()
    {
        var bytes = new byte[11];
        (bytes[0], bytes[1]) = (0x1B, 200);
        _serializer.Deserialize<ExchangeRequest>(bytes, 1).Action.Should().Be((ExchangeAction)200);
    }

    // TPacketGCExchange: header, BYTE sub_header, BYTE is_me, DWORD arg1, TItemPos arg2, DWORD arg3, long alSockets[3],
    // TPlayerItemAttribute aAttr[7] (BYTE type, short value); 47 bytes
    [Theory]
    [InlineData(ExchangeEvent.Start, 0)]
    [InlineData(ExchangeEvent.ItemAdd, 1)]
    [InlineData(ExchangeEvent.ItemDel, 2)]
    [InlineData(ExchangeEvent.GoldAdd, 3)]
    [InlineData(ExchangeEvent.Accept, 4)]
    [InlineData(ExchangeEvent.End, 5)]
    [InlineData(ExchangeEvent.Already, 6)]
    [InlineData(ExchangeEvent.LessGold, 7)]
    public void ExchangeReply_Is47_EverySubheader(ExchangeEvent e, byte subheader)
    {
        var packet = new ExchangeReply { Event = e, IsMe = 1, Arg1 = 0x01020304 };
        var bytes = Serialize(packet, 47, header: 0x2A, sequence: false);

        (bytes[1], bytes[2]).Should().Be((subheader, (byte)1));
        U32(bytes, 3).Should().Be(0x01020304u);
        // no position: the original's NPOS, window 0 and cell 65535
        (bytes[7], U16(bytes, 8)).Should().Be(((byte)0, ushort.MaxValue));
        bytes[10..].Should().OnlyContain(b => b == 0, "count, sockets and bonuses are empty");
        ReadsBack(packet, bytes);
    }

    [Fact]
    public void ExchangeReply_ItemAdd_CarriesTheItemAsTheOriginalDoes()
    {
        var packet = new ExchangeReply
        {
            Event = ExchangeEvent.ItemAdd, IsMe = 0, Arg1 = 27001, Cell = 7, Arg3 = 200, Sockets = [1, -2, 0x7F000001],
        };
        packet.Bonuses[0].BonusId = 9;
        packet.Bonuses[0].Value = -300;
        packet.Bonuses[6].BonusId = 72;
        packet.Bonuses[6].Value = 0x1234;
        var bytes = Serialize(packet, 47, header: 0x2A, sequence: false);

        (bytes[1], bytes[2]).Should().Be(((byte)1, (byte)0));
        (U32(bytes, 3), bytes[7], U16(bytes, 8), U32(bytes, 10)).Should().Be((27001u, (byte)0, (ushort)7, 200u));
        (I32(bytes, 14), I32(bytes, 18), I32(bytes, 22)).Should().Be((1, -2, 0x7F000001));
        (bytes[26], I16(bytes, 27)).Should().Be(((byte)9, (short)-300));
        (bytes[44], I16(bytes, 45)).Should().Be(((byte)72, (short)0x1234));
        ReadsBack(packet, bytes);
    }

    // TPacketCGRefine: header, BYTE pos, BYTE type; 3 bytes
    [Fact]
    public void RefineRequest_Is3()
    {
        var packet = new RefineRequest { Position = 0x2A, Type = 3 };
        var bytes = Serialize(packet, 3, header: 0x60, sequence: true);

        (bytes[1], bytes[2]).Should().Be(((byte)0x2A, (byte)3));
        ReadsBack(packet, bytes);
    }

    // TPacketGCRefineInformationNew: header, BYTE type, BYTE pos, TRefineTable { DWORD src_vnum, DWORD result_vnum,
    // BYTE material_count, int cost, int prob, TMaterial materials[5] { DWORD vnum, DWORD count } }; 60 bytes
    [Fact]
    public void RefineInformation_Is60()
    {
        var packet = new RefineInformation
        {
            Type = 2, Position = 0x2A, SourceVnum = 0x01020304, ResultVnum = 0x05060708, MaterialCount = 2,
            Cost = 0x0A0B0C0D, Probability = 60,
        };
        packet.Materials[0] = new RefineMaterial { Vnum = 0x11121314, Count = 3 };
        packet.Materials[4] = new RefineMaterial { Vnum = 0x21222324, Count = 9 };
        var bytes = Serialize(packet, 60, header: 0x77, sequence: false);

        (bytes[1], bytes[2]).Should().Be(((byte)2, (byte)0x2A));
        (U32(bytes, 3), U32(bytes, 7)).Should().Be((0x01020304u, 0x05060708u));
        bytes[11].Should().Be(2);
        (U32(bytes, 12), U32(bytes, 16)).Should().Be((0x0A0B0C0Du, 60u));
        (U32(bytes, 20), U32(bytes, 24)).Should().Be((0x11121314u, 3u));
        (U32(bytes, 20 + 4 * 8), U32(bytes, 24 + 4 * 8)).Should().Be((0x21222324u, 9u));
        ReadsBack(packet, bytes);
    }
}
