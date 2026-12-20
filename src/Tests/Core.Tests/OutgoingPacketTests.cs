using System.Text;
using AutoBogus;
using AwesomeAssertions;
using Bogus;
using Core.Tests.Extensions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using QuantumCore.API.Game.Types.Entities;
using QuantumCore.API.Game.Types.Items;
using QuantumCore.API.Game.Types.Skills;
using QuantumCore.API.Packets;
using QuantumCore.API.Packets.Quest;
using QuantumCore.API.Packets.QuickBar;
using QuantumCore.API.Packets.Guild;
using QuantumCore.API.Packets.Shop;
using QuantumCore.Extensions;
using QuantumCore.Game.Packets.General;
using QuantumCore.Networking;
using Xunit;

namespace Core.Tests;

public class OutgoingPacketTests
{
    private readonly IPacketSerializer _serializer;

    public OutgoingPacketTests()
    {
        var services = new ServiceCollection()
            .AddCoreServices(new ConfigurationBuilder().Build())
            .AddSingleton<IPacketSerializer, DefaultPacketSerializer>()
            .AddQuantumCoreTestLogger()
            .BuildServiceProvider();
        _serializer = services.GetRequiredService<IPacketSerializer>();
    }

    [Fact]
    public void NullReturnsArrayWithDefaultValues()
    {
        Assert.Throws<NullReferenceException>(() => _serializer.Serialize((ServerStatusPacket)null!));
    }

    [Fact]
    public void NullableStringDoesNotThrow()
    {
        _serializer.Serialize(new CreateCharacter());
        Assert.True(true);
    }

    [Fact]
    public void SpawnCharacter()
    {
        var obj = new AutoFaker<SpawnCharacter>()
            .Generate();
        var bytes = _serializer.Serialize(obj);

        bytes.Should().Equal(
            new byte[] { 0x01 }
                .Concat(BitConverter.GetBytes(obj.Vid))
                .Concat(BitConverter.GetBytes(obj.Level))
                .Concat(BitConverter.GetBytes(obj.AiFlag))
                .Concat(BitConverter.GetBytes(obj.Angle))
                .Concat(BitConverter.GetBytes(obj.PositionX))
                .Concat(BitConverter.GetBytes(obj.PositionY))
                .Concat(BitConverter.GetBytes(obj.PositionZ))
                .Append((byte)obj.CharacterType)
                .Concat(BitConverter.GetBytes(obj.Class))
                .Append(obj.MoveSpeed)
                .Append(obj.AttackSpeed)
                .Append((byte)obj.State)
                .Concat(BitConverter.GetBytes(obj.Affects))
        );
    }

    [Fact]
    public void RemoveCharacter()
    {
        var obj = new AutoFaker<RemoveCharacter>().Generate();
        var bytes = _serializer.Serialize(obj);

        bytes.Should().Equal(
            new byte[] { 0x02 }
                .Concat(BitConverter.GetBytes(obj.Vid))
        );
    }

    [Fact]
    public void CharacterMoveOut()
    {
        var obj = new AutoFaker<CharacterMoveOut>().Generate();
        var bytes = _serializer.Serialize(obj);

        bytes.Should().Equal(
            new byte[] { 0x03 }
                .Append((byte)obj.MovementType)
                .Append(obj.Argument)
                .Append(obj.Rotation)
                .Concat(BitConverter.GetBytes(obj.Vid))
                .Concat(BitConverter.GetBytes(obj.PositionX))
                .Concat(BitConverter.GetBytes(obj.PositionY))
                .Concat(BitConverter.GetBytes(obj.Time))
                .Concat(BitConverter.GetBytes(obj.Duration))
                .Append((byte)0x00)
        );
    }

    [Fact]
    public void ChatOutcoming()
    {
        var obj = new AutoFaker<ChatOutcoming>().Generate();
        var bytes = _serializer.Serialize(obj);

        bytes.Should().Equal(
            new byte[] { 0x04 }
                .Concat(BitConverter.GetBytes((short)obj.GetSize()))
                .Append((byte)obj.MessageType)
                .Concat(BitConverter.GetBytes(obj.Vid))
                .Append((byte)obj.Empire)
                .Concat(Encoding.ASCII.GetBytes(obj.Message))
                .Append((byte)0)
        );
    }

    [Fact]
    public void CreateCharacterSuccess()
    {
        var charFaker = new Faker<Character>()
            .RuleFor(x => x.Name, faker => faker.Lorem.Letter(24) + '\0');
        var obj = new AutoFaker<CreateCharacterSuccess>()
            .RuleFor(x => x.Character, _ => charFaker.Generate())
            .Generate();
        var bytes = _serializer.Serialize(obj);

        bytes.Should().Equal(
            new byte[] { 0x08 }
                .Append(obj.Slot)
                .Concat(BitConverter.GetBytes(obj.Character.Id))
                .Concat(Encoding.ASCII.GetBytes(obj.Character.Name))
                .Append((byte)0) // null byte for end of string
                .Append(obj.Character.Level)
                .Concat(BitConverter.GetBytes(obj.Character.Playtime))
                .Append(obj.Character.St)
                .Append(obj.Character.Ht)
                .Append(obj.Character.Dx)
                .Append(obj.Character.Iq)
                .Concat(BitConverter.GetBytes(obj.Character.BodyPart))
                .Append((byte)obj.Character.NameChange)
                .Concat(BitConverter.GetBytes(obj.Character.HairPart))
                .Concat(BitConverter.GetBytes(obj.Character.SashPart))
                .Concat(BitConverter.GetBytes(obj.Character.Unknown))
                .Concat(BitConverter.GetBytes(obj.Character.PositionX))
                .Concat(BitConverter.GetBytes(obj.Character.PositionY))
                .Concat(BitConverter.GetBytes(obj.Character.Ip))
                .Concat(BitConverter.GetBytes(obj.Character.Port))
                .Append((byte)obj.Character.SkillGroup)
        );
    }

    [Fact]
    public void CreateCharacterFailure()
    {
        var obj = new AutoFaker<CreateCharacterFailure>().Generate();
        var bytes = _serializer.Serialize(obj);

        bytes.Should().Equal(
            new byte[] { 0x09 }
                .Append(obj.Error)
        );
    }

    [Fact]
    public void DeleteCharacterSuccess()
    {
        var obj = new AutoFaker<DeleteCharacterSuccess>().Generate();
        var bytes = _serializer.Serialize(obj);

        bytes.Should().Equal(
            new byte[] { 0x0A }
                .Append(obj.Slot)
        );
    }

    [Fact]
    public void DeleteCharacterFail()
    {
        var obj = new AutoFaker<DeleteCharacterFail>().Generate();
        var bytes = _serializer.Serialize(obj);

        bytes.Should().Equal(
            new byte[] { 0x0B }
        );
    }

    [Fact]
    public void CharacterDead()
    {
        var obj = new AutoFaker<CharacterDead>().Generate();
        var bytes = _serializer.Serialize(obj);

        bytes.Should().Equal(
            new byte[] { 0x0e }
                .Concat(BitConverter.GetBytes(obj.Vid)));
    }

    [Fact]
    public void CharacterPoints()
    {
        var obj = new AutoFaker<CharacterPoints>()
            .RuleFor(x => x.Points,
                faker => { return [.. Enumerable.Range(0, 255).Select(_ => faker.Random.UInt())]; })
            .Generate();
        var bytes = _serializer.Serialize(obj);

        bytes.Should().Equal(
            new byte[] { 0x10 }
                .Concat(obj.Points.SelectMany(BitConverter.GetBytes))
        );
    }

    /// <summary>
    /// F2-03: the element points travel at the indices of the original's POINT_ATTBONUS_STONE (138) to
    /// POINT_ATTBONUS_DARK (143), each a little-endian u32 at byte 1 + 4 × index of TPacketGCPoints
    /// (<c>BYTE header; INT points[POINT_MAX_NUM]</c>, POINT_MAX_NUM = 255)
    /// </summary>
    [Theory]
    [InlineData(EPoint.ATTACK_BONUS_STONE, 138)]
    [InlineData(EPoint.ATTACK_BONUS_BOSS, 139)]
    [InlineData(EPoint.ATTACK_BONUS_ELEC, 140)]
    [InlineData(EPoint.ATTACK_BONUS_WIND, 141)]
    [InlineData(EPoint.ATTACK_BONUS_EARTH, 142)]
    [InlineData(EPoint.ATTACK_BONUS_DARK, 143)]
    [InlineData(EPoint.ATTACK_BONUS_FIRE, 50)]
    [InlineData(EPoint.ATTACK_BONUS_ICE, 51)]
    [InlineData(EPoint.RESIST_ICE, 133)]
    [InlineData(EPoint.RESIST_EARTH, 134)]
    [InlineData(EPoint.RESIST_DARK, 135)]
    public void CharacterPoints_ElementIndices(EPoint point, int index)
    {
        var obj = new CharacterPoints();
        obj.Points[(int)point] = 0x11223344;

        var bytes = _serializer.Serialize(obj);

        bytes.Length.Should().Be(1 + 255 * 4);
        bytes[(1 + index * 4)..(5 + index * 4)].Should().Equal(0x44, 0x33, 0x22, 0x11);
        bytes.Count(b => b != 0).Should().Be(5, "the header and the four bytes of the one point");
    }

    [Fact]
    public void CharacterUpdate()
    {
        var obj = new AutoFaker<CharacterUpdate>()
            .RuleFor(x => x.Parts,
                faker =>
                [
                    faker.Random.UShort(), faker.Random.UShort(), faker.Random.UShort(), faker.Random.UShort(),
                    faker.Random.UShort()
                ])
            .Generate();
        var bytes = _serializer.Serialize(obj);

        bytes.Should().Equal(
            [
                0x13,
                .. BitConverter.GetBytes(obj.Vid),
                .. obj.Parts.SelectMany(BitConverter.GetBytes),
                obj.MoveSpeed,
                obj.AttackSpeed,
                (byte)obj.State,
                .. BitConverter.GetBytes(obj.Affects),
                .. BitConverter.GetBytes(obj.GuildId),
                .. BitConverter.GetBytes(obj.RankPoints),
                .. BitConverter.GetBytes(obj.Level),
                (byte)obj.PvpMode,
                .. BitConverter.GetBytes(obj.MountVnum)
            ]
        );
    }

    /// <summary>
    /// F2-05: the look of a player in costumes, where the original client reads it: awPart (WORD[5]: armour, weapon,
    /// head, hair, sash) at byte 5 of TPacketGCCharacterUpdate (41 bytes) and byte 30 of TPacketGCCharacterAdditionalInfo
    /// (56 bytes, after the 25-byte name). Body costume 41001, weapon costume 42100, hair shape 5001, and (F2-04) a
    /// sash 85004 of 19 % or more: 85004 − 85000 + 1000 = 1004.
    /// </summary>
    [Fact]
    public void CharacterUpdateAndInfo_CostumeParts()
    {
        ushort[] parts = [41001, 42100, 0, 5001, 1004];
        byte[] wire = [0x29, 0xA0, 0x74, 0xA4, 0, 0, 0x89, 0x13, 0xEC, 0x03];

        var update = _serializer.Serialize(new CharacterUpdate { Vid = 7, Parts = parts });
        var info = _serializer.Serialize(new CharacterInfo { Vid = 7, Name = "Vaidoso", Parts = parts });

        update.Length.Should().Be(41);
        update[5..15].Should().Equal(wire);
        info.Length.Should().Be(56);
        info[30..40].Should().Equal(wire);
    }

    /// <summary>
    /// The affect flags where the original client reads them: dwAffectFlag[2] (DWORD bits[0], then bits[1]) at byte 35
    /// of TPacketGCCharacterAdd (43 bytes, with dwLevel and dwAIFlag) and byte 18 of TPacketGCCharacterUpdate (41
    /// bytes). Bit n is the client's affect n: the movement speed potion (AFF_MOV_SPEED_POTION, 12th of the original's
    /// list) is bit 11; bit 32 is the first of bits[1].
    /// </summary>
    [Fact]
    public void CharacterAddAndUpdate_AffectFlags()
    {
        const ulong flags = (ulong)EAffectFlags.MOVEMENT_SPEED_POTION | 1UL << 32;
        byte[] wire = [0x00, 0x08, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00];

        var add = _serializer.Serialize(new SpawnCharacter { Vid = 7, Affects = flags });
        var update = _serializer.Serialize(new CharacterUpdate { Vid = 7, Affects = flags });

        add.Length.Should().Be(43);
        add[35..43].Should().Equal(wire);
        update.Length.Should().Be(41);
        update[18..26].Should().Equal(wire);
    }

    [Fact]
    public void SetItem()
    {
        var itemBonusFaker = new AutoFaker<ItemBonus>();
        var obj = new AutoFaker<SetItem>()
            .RuleFor(x => x.Sockets, faker => [faker.Random.Int(), faker.Random.Int(), faker.Random.Int()])
            .RuleFor(x => x.Bonuses,
                _ =>
                [
                    itemBonusFaker.Generate(), itemBonusFaker.Generate(), itemBonusFaker.Generate(),
                    itemBonusFaker.Generate(), itemBonusFaker.Generate(), itemBonusFaker.Generate(),
                    itemBonusFaker.Generate()
                ])
            .Generate();
        var bytes = _serializer.Serialize(obj);

        bytes.Should().Equal(
            new byte[] { 0x15 }
                .Append((byte)obj.Window)
                .Concat(BitConverter.GetBytes(obj.Position))
                .Concat(BitConverter.GetBytes(obj.ItemId))
                .Append(obj.Count)
                .Concat(BitConverter.GetBytes(obj.Flags))
                .Concat(BitConverter.GetBytes(obj.AntiFlags))
                .Append(obj.Highlight)
                .Concat(obj.Sockets.SelectMany(BitConverter.GetBytes))
                .Concat(obj.Bonuses.SelectMany(bonus =>
                {
                    return new[] { bonus.BonusId }.Concat(BitConverter.GetBytes(bonus.Value));
                }))
        );
    }

    /// <summary>
    /// TPacketGCItemSet2 (51 bytes): the sockets are <c>long</c> (i32) from offset 18 and the bonuses
    /// {BYTE bType; short sValue} from offset 30, signed as in the client.
    /// </summary>
    [Fact]
    public void SetItem_WithSocketsAndBonuses_AtTheClientOffsets()
    {
        var obj = new SetItem
        {
            Window = WindowType.INVENTORY, Position = 7, ItemId = 10, Count = 1,
            Sockets = [28030, -1, 0x01020304],
            Bonuses =
            [
                new ItemBonus { BonusId = 1, Value = 500 }, new ItemBonus { BonusId = 53, Value = -10 },
                new ItemBonus { BonusId = 7, Value = 0x0A0B }, new ItemBonus(), new ItemBonus(), new ItemBonus(),
                new ItemBonus { BonusId = 0xFF, Value = short.MinValue }
            ]
        };

        var bytes = _serializer.Serialize(obj);

        bytes.Should().HaveCount(51);
        bytes[..18].Should().Equal(0x15, (byte)WindowType.INVENTORY, 7, 0, 10, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0);
        bytes[18..30].Should().Equal(0x7E, 0x6D, 0, 0, 0xFF, 0xFF, 0xFF, 0xFF, 0x04, 0x03, 0x02, 0x01);
        bytes[30..51].Should().Equal(
            1, 0xF4, 0x01,
            53, 0xF6, 0xFF,
            7, 0x0B, 0x0A,
            0, 0, 0,
            0, 0, 0,
            0, 0, 0,
            0xFF, 0x00, 0x80);
    }

    [Fact]
    public void GroundItemAdd()
    {
        var obj = new AutoFaker<GroundItemAdd>().Generate();
        var bytes = _serializer.Serialize(obj);

        bytes.Should().Equal(
            new byte[] { 0x1A }
                .Concat(BitConverter.GetBytes(obj.PositionX))
                .Concat(BitConverter.GetBytes(obj.PositionY))
                .Concat(BitConverter.GetBytes(obj.PositionZ))
                .Concat(BitConverter.GetBytes(obj.Vid))
                .Concat(BitConverter.GetBytes(obj.ItemId))
        );
    }

    [Fact]
    public void GroundItemRemove()
    {
        var obj = new AutoFaker<GroundItemRemove>().Generate();
        var bytes = _serializer.Serialize(obj);

        bytes.Should().Equal(
            new byte[] { 0x1B }
                .Concat(BitConverter.GetBytes(obj.Vid))
        );
    }

    [Fact]
    public void QuickBarAddOut()
    {
        var obj = new AutoFaker<QuickBarAddOut>().Generate();
        var bytes = _serializer.Serialize(obj);

        bytes.Should().Equal(
            new byte[] { 0x1C }
                .Append(obj.Position)
                .Append(obj.Slot.Type)
                .Append(obj.Slot.Position)
        );
    }

    [Fact]
    public void QuickBarRemoveOut()
    {
        var obj = new AutoFaker<QuickBarRemoveOut>().Generate();
        var bytes = _serializer.Serialize(obj);

        bytes.Should().Equal(
            new byte[] { 0x1D }
                .Append(obj.Position)
        );
    }

    [Fact]
    public void QuickBarSwapOut()
    {
        var obj = new AutoFaker<QuickBarSwapOut>().Generate();
        var bytes = _serializer.Serialize(obj);

        bytes.Should().Equal(
            new byte[] { 0x1E }
                .Append(obj.Position1)
                .Append(obj.Position2)
        );
    }

    [Fact]
    public void Characters()
    {
        var characterFaker = new AutoFaker<Character>()
            .RuleFor(x => x.Name, faker => faker.Lorem.Letter(24) + '\0');
        var obj = new AutoFaker<Characters>()
            .RuleFor(x => x.GuildIds,
                faker => [faker.Random.UInt(), faker.Random.UInt(), faker.Random.UInt(), faker.Random.UInt()])
            .RuleFor(x => x.GuildNames,
                faker =>
                [
                    faker.Lorem.Letter(12) + '\0', faker.Lorem.Letter(12) + '\0', faker.Lorem.Letter(12) + '\0',
                    faker.Lorem.Letter(12) + '\0'
                ])
            .RuleFor(x => x.CharacterList, _ =>
            {
                return
                [
                    characterFaker.Generate(), characterFaker.Generate(), characterFaker.Generate(),
                    characterFaker.Generate()
                ];
            })
            .Generate();
        var bytes = _serializer.Serialize(obj);

        bytes.Should().Equal(
            new byte[] { 0x20 }
                .Concat(obj.CharacterList.SelectMany(c => Array.Empty<byte>()
                    .Concat(BitConverter.GetBytes(c.Id))
                    .Concat(Encoding.ASCII.GetBytes(c.Name))
                    .Append((byte)c.Class)
                    .Append(c.Level)
                    .Concat(BitConverter.GetBytes(c.Playtime))
                    .Append(c.St)
                    .Append(c.Ht)
                    .Append(c.Dx)
                    .Append(c.Iq)
                    .Concat(BitConverter.GetBytes(c.BodyPart))
                    .Append((byte)c.NameChange)
                    .Concat(BitConverter.GetBytes(c.HairPart))
                    .Concat(BitConverter.GetBytes(c.SashPart))
                    .Concat(BitConverter.GetBytes(c.Unknown))
                    .Concat(BitConverter.GetBytes(c.PositionX))
                    .Concat(BitConverter.GetBytes(c.PositionY))
                    .Concat(BitConverter.GetBytes(c.Ip))
                    .Concat(BitConverter.GetBytes(c.Port))
                    .Append((byte)c.SkillGroup)))
                .Concat(obj.GuildIds.SelectMany(BitConverter.GetBytes))
                .Concat(obj.GuildNames.SelectMany(Encoding.ASCII.GetBytes))
                .Concat(BitConverter.GetBytes(obj.Unknown1))
                .Concat(BitConverter.GetBytes(obj.Unknown2))
        );
    }

    /// <summary>
    /// TPacketGCShop + DWORD vid + TPacketGCShopStart (40 x packet_shop_item), pack 1. packet_shop_item without
    /// ENABLE_FULL_YANG and with ENABLE_CHEQUE_SYSTEM: DWORD vnum, DWORD price, DWORD cheque, BYTE count,
    /// BYTE display_pos, long alSockets[3] (4 bytes each on the Win32 client), 7 x (BYTE type, short value) = 47.
    /// The sizes come from the C++ structs, not from our classes, which the headless client shares.
    /// </summary>
    [Fact]
    public void ShopOpen_HasTheSizesOfTheClientStructs()
    {
        const int shopItem = 4 + 4 + 4 + 1 + 1 + 3 * 4 + 7 * (1 + 2);
        shopItem.Should().Be(47);
        var open = new ShopOpen { Vid = 0x0A0B0C0D };
        for (var i = 0; i < open.Items.Length; i++)
        {
            open.Items[i] = new ShopItem
            {
                Bonuses = [.. Enumerable.Range(0, 7).Select(_ => new ItemBonus())]
            };
        }

        open.Items[1] = new ShopItem
        {
            ItemId = 0x11, Price = 0x22334455, Cheque = 0x66, Count = 3, Position = 1, Sockets = [7, 8, 9],
            Bonuses = [.. Enumerable.Range(0, 7).Select(b => new ItemBonus { BonusId = (byte)b, Value = 0x0102 })]
        };

        var bytes = _serializer.Serialize(open);

        bytes.Should().HaveCount(4 + 4 + 40 * shopItem);
        bytes[..8].Should().Equal(0x26, 0x60, 0x07, 0x00, 0x0D, 0x0C, 0x0B, 0x0A); // size 1888, vid
        bytes[(8 + shopItem)..(8 + 2 * shopItem)].Should().Equal(
            0x11, 0, 0, 0, // vnum
            0x55, 0x44, 0x33, 0x22, // price (DWORD)
            0x66, 0, 0, 0, // cheque
            3, 1, // count, display_pos
            7, 0, 0, 0, 8, 0, 0, 0, 9, 0, 0, 0, // sockets
            0, 2, 1, 1, 2, 1, 2, 2, 1, 3, 2, 1, 4, 2, 1, 5, 2, 1, 6, 2, 1); // attributes
    }

    [Fact]
    public void ShopOpen()
    {
        var itemBonusFaker = new AutoFaker<ItemBonus>();
        var shopItemFaker = new AutoFaker<ShopItem>()
            .RuleFor(x => x.Sockets, faker => [faker.Random.Int(), faker.Random.Int(), faker.Random.Int()])
            .RuleFor(x => x.Bonuses,
                _ =>
                [
                    itemBonusFaker.Generate(), itemBonusFaker.Generate(), itemBonusFaker.Generate(),
                    itemBonusFaker.Generate(), itemBonusFaker.Generate(), itemBonusFaker.Generate(),
                    itemBonusFaker.Generate()
                ]);
        var obj = new AutoFaker<ShopOpen>()
            .RuleFor(x => x.Items, _ => [.. Enumerable.Range(0, 40).Select(_ => shopItemFaker.Generate())])
            .Generate();
        var bytes = _serializer.Serialize(obj);

        bytes.Should().Equal(
            new byte[] { 0x26 }
                .Concat(BitConverter.GetBytes(obj.GetSize()))
                .Append((byte)0x00)
                .Concat(BitConverter.GetBytes(obj.Vid))
                .Concat(obj.Items.SelectMany(item => Array.Empty<byte>()
                    .Concat(BitConverter.GetBytes(item.ItemId))
                    .Concat(BitConverter.GetBytes(item.Price))
                    .Concat(BitConverter.GetBytes(item.Cheque))
                    .Append(item.Count)
                    .Append(item.Position)
                    .Concat(item.Sockets.SelectMany(BitConverter.GetBytes))
                    .Concat(item.Bonuses.SelectMany(bonus => Array.Empty<byte>()
                        .Append(bonus.BonusId)
                        .Concat(BitConverter.GetBytes(bonus.Value))))
                ))
        );
    }

    /// <summary>TPacketGCGuild + DWORD pid: the WORD before the subheader, like the other guild packets</summary>
    [Fact]
    public void GuildMemberAdd()
    {
        _serializer.Serialize(new GuildMemberAddPacket { PlayerId = 0x01020304 }).Should()
            .Equal(0x4B, 0x00, 0x00, 0x04, 0x04, 0x03, 0x02, 0x01);
    }

    /// <summary>S2-17: TPacketGCShop, pack 1: <c>BYTE header; WORD size; BYTE subheader;</c>, size = 4</summary>
    [Fact]
    public void ShopNotEnoughMoney()
    {
        _serializer.Serialize(new ShopNotEnoughMoney()).Should().Equal(0x26, 0x04, 0x00, 0x05);
    }

    /// <summary>S2-17: TPacketGCShop with SHOP_SUBHEADER_GC_INVENTORY_FULL (7), size = 4</summary>
    [Fact]
    public void ShopNoSpaceLeft()
    {
        _serializer.Serialize(new ShopNoSpaceLeft()).Should().Equal(0x26, 0x04, 0x00, 0x07);
    }

    [Fact]
    public void QuestScript()
    {
        var obj = new AutoFaker<QuestScript>().Generate();
        var bytes = _serializer.Serialize(obj);

        bytes.Should().Equal(
            new byte[] { 0x2D }
                .Concat(BitConverter.GetBytes(obj.GetSize()))
                .Append(obj.Skin)
                .Concat(BitConverter.GetBytes(obj.SourceSize))
                .Concat(Encoding.ASCII.GetBytes(obj.Source))
                .Append((byte)0) // null byte for end of string
        );
    }

    [Fact]
    public void SetTarget()
    {
        var obj = new AutoFaker<SetTarget>().Generate();
        var bytes = _serializer.Serialize(obj);

        bytes.Should().Equal(
            new byte[] { 0x3f }
                .Concat(BitConverter.GetBytes(obj.TargetVid))
                .Append(obj.Percentage)
                .Concat(BitConverter.GetBytes(obj.MinHp))
                .Concat(BitConverter.GetBytes(obj.MaxHp))
        );
    }

    [Fact]
    public void Warp()
    {
        var obj = new AutoFaker<Warp>().Generate();
        var bytes = _serializer.Serialize(obj);

        bytes.Should().Equal(
            new byte[] { 0x41 }
                .Concat(BitConverter.GetBytes(obj.PositionX))
                .Concat(BitConverter.GetBytes(obj.PositionY))
                .Concat(BitConverter.GetBytes(obj.ServerAddress))
                .Concat(BitConverter.GetBytes(obj.ServerPort))
        );
    }

    [Fact]
    public void GameTime()
    {
        var obj = new AutoFaker<GameTime>().Generate();
        var bytes = _serializer.Serialize(obj);

        bytes.Should().Equal(
            new byte[] { 0x6a }
                .Concat(BitConverter.GetBytes(obj.Time))
        );
    }

    [Fact]
    public void CharacterDetails()
    {
        var obj = new AutoFaker<CharacterDetails>()
            .RuleFor(x => x.Name, faker => faker.Lorem.Letter(24) + '\0')
            .Generate();
        var bytes = _serializer.Serialize(obj);

        bytes.Should().Equal(
            new byte[] { 0x71 }
                .Concat(BitConverter.GetBytes(obj.Vid))
                .Append((byte)obj.Class)
                .Append(obj.ReservedByteForClass)
                .Concat(Encoding.ASCII.GetBytes(obj.Name))
                .Concat(BitConverter.GetBytes(obj.PositionX))
                .Concat(BitConverter.GetBytes(obj.PositionY))
                .Concat(BitConverter.GetBytes(obj.PositionZ))
                .Append((byte)obj.Empire)
                .Append((byte)obj.SkillGroup)
        );
    }

    [Fact]
    public void Channel()
    {
        var obj = new AutoFaker<Channel>().Generate();
        var bytes = _serializer.Serialize(obj);

        bytes.Should().Equal(
            new byte[] { 0x79 }
                .Append(obj.ChannelNo)
        );
    }

    [Fact]
    public void DamageInfo()
    {
        var obj = new AutoFaker<DamageInfo>().Generate();
        var bytes = _serializer.Serialize(obj);

        bytes.Should().Equal(
            new byte[] { 0x87 }
                .Concat(BitConverter.GetBytes(obj.Vid))
                .Append((byte)obj.DamageFlags)
                .Concat(BitConverter.GetBytes(obj.Damage))
        );
    }

    [Fact]
    public void CharacterInfo()
    {
        var obj = new AutoFaker<CharacterInfo>()
            .RuleFor(x => x.Name, faker => faker.Lorem.Letter(24) + '\0')
            .RuleFor(x => x.Parts,
                faker =>
                [
                    faker.Random.UShort(), faker.Random.UShort(), faker.Random.UShort(), faker.Random.UShort(),
                    faker.Random.UShort()
                ])
            .Generate();
        var bytes = _serializer.Serialize(obj);

        bytes.Should().Equal(
            new byte[] { 0x88 }
                .Concat(BitConverter.GetBytes(obj.Vid))
                .Concat(Encoding.ASCII.GetBytes(obj.Name))
                .Concat(obj.Parts.SelectMany(BitConverter.GetBytes))
                .Append((byte)obj.Empire)
                .Concat(BitConverter.GetBytes(obj.GuildId))
                .Concat(BitConverter.GetBytes(obj.Level))
                .Concat(BitConverter.GetBytes(obj.RankPoints))
                .Append((byte)obj.PvpMode)
                .Concat(BitConverter.GetBytes(obj.MountVnum))
        );
    }
}