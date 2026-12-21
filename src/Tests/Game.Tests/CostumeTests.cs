using AwesomeAssertions;
using Game.Tests.Extensions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using NSubstitute;
using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Extensions;
using QuantumCore.API.Game.Types;
using QuantumCore.API.Game.Types.Entities;
using QuantumCore.API.Game.Types.Items;
using QuantumCore.API.Game.Types.Monsters;
using QuantumCore.Extensions;
using QuantumCore.Game;
using QuantumCore.Game.Extensions;
using QuantumCore.Game.World.Entities;

namespace Game.Tests;

/// <summary>
/// F2-05: the costumes (body, hair, weapon) as the original: the wear rules of CanEquipNow and CanUnequipNow, the
/// look of item.cpp ModifyPoints (SetPart) and the bonuses in the F2-02 engine. A level 10 warrior (male) with
/// ST 20, DX 15, IQ 5, HT 10. Memory only, as <see cref="EquipmentBonusTests"/>.
/// </summary>
public sealed class CostumeTests : IAsyncDisposable
{
    private const ushort SWORD = 10, DAGGER = 1000, ARROW = 8000, ROD = 27400, ARMOUR = 11010;
    private const ushort BODY = 41001, HAIR = 45001, SWORD_COSTUME = 42100, DAGGER_COSTUME = 42101;
    private const ushort CHARM_SWORD = 20; // a weapon with APPLY_COSTUME_ATTR_BONUS 50
    private const uint SASH_1 = 85001, SASH_3 = 85003, SASH_4 = 85004; // grade in VALUE0 (F2-04)
    private const ushort BLADE = 190, PLATE = 11290; // to absorb: a weapon and a body armour

    private readonly Dictionary<uint, ItemData> Protos = new()
    {
        [SWORD] = Proto(SWORD, EItemType.WEAPON, 0, EWearFlags.WEAPON),
        [DAGGER] = Proto(DAGGER, EItemType.WEAPON, 1, EWearFlags.WEAPON),
        [ARROW] = Proto(ARROW, EItemType.WEAPON, 6, EWearFlags.ARROW),
        [ROD] = Proto(ROD, EItemType.ROD, 0, EWearFlags.WEAPON),
        [CHARM_SWORD] = Proto(CHARM_SWORD, EItemType.WEAPON, 0, EWearFlags.WEAPON, apply: (EApplyType.COSTUME_ATTR_BONUS, 50)),
        [ARMOUR] = Proto(ARMOUR, EItemType.ARMOR, 0, EWearFlags.BODY),
        [BODY] = Proto(BODY, EItemType.COSTUME, 0, 0, value3: 40031, apply: (EApplyType.MAX_HP, 100)),
        [HAIR] = Proto(HAIR, EItemType.COSTUME, 1, 0, value3: 5001),
        [SWORD_COSTUME] = Proto(SWORD_COSTUME, EItemType.COSTUME, 3, 0, value3: 0, apply: (EApplyType.ATT_GRADE_BONUS, 7)),
        [DAGGER_COSTUME] = Proto(DAGGER_COSTUME, EItemType.COSTUME, 3, 0, value3: 1),
        [SASH_1] = SashProto(SASH_1, 1),
        [SASH_3] = SashProto(SASH_3, 3),
        [SASH_4] = SashProto(SASH_4, 4),
        // magic attack 10-14, attack 52-70, +15 of refinement; ST +12 and a negative max HP that does not pass
        [BLADE] = new ItemData
        {
            Id = BLADE, Size = 1, Type = (byte)EItemType.WEAPON, WearFlags = (uint)EWearFlags.WEAPON,
            Values = [0, 10, 14, 52, 70, 15],
            Applies =
            [
                new ItemApplyData { Type = (byte)EApplyType.STR, Value = 12 },
                new ItemApplyData { Type = (byte)EApplyType.MAX_HP, Value = unchecked((uint)-50) },
            ],
        },
        // magic defence 8, defence 40, +6 of refinement (twice in the defence)
        [PLATE] = new ItemData
        {
            Id = PLATE, Size = 1, Type = (byte)EItemType.ARMOR, Subtype = 0, WearFlags = (uint)EWearFlags.BODY,
            Values = [8, 40, 0, 0, 0, 6],
        },
    };

    private readonly ServiceProvider _services;
    private readonly PlayerEntity _player;
    private readonly IItemManager _items = Substitute.For<IItemManager, ILoadable>();

    public CostumeTests()
    {
        _items.GetItem(Arg.Any<uint>()).Returns(call => Protos.GetValueOrDefault(call.Arg<uint>()));
        _services = new ServiceCollection()
            .AddCoreServices(new ConfigurationBuilder().Build())
            .AddGameServices()
            .AddSingleton(Substitute.For<IServerBase>())
            .AddQuantumCoreTestLogger()
            .UseInMemoryCache()
            .AddSingleton(Substitute.For<IHostEnvironment>())
            .AddSingleton<IConfiguration>(_ => new ConfigurationBuilder()
                .AddQuantumCoreDefaults()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    { "Database:Provider", "sqlite" }, { "Database:ConnectionString", "Data Source=costume.db" },
                })
                .Build())
            .Replace(new ServiceDescriptor(typeof(IItemManager), _ => _items, ServiceLifetime.Singleton))
            .Replace(new ServiceDescriptor(typeof(IFileProvider), _ => Substitute.For<IFileProvider>(),
                ServiceLifetime.Singleton))
            .BuildServiceProvider();
        _player = ActivatorUtilities.CreateInstance<PlayerEntity>(_services,
            new PlayerData
            {
                Id = 1, Name = "Vaidoso", Level = 10, St = 20, Ht = 10, Dx = 15, Iq = 5, MaxHp = 1000, MaxSp = 200,
                Empire = EEmpire.CHUNJO,
            }, Substitute.For<IGameConnection>());
    }

    public async ValueTask DisposeAsync()
    {
        _player.Dispose();
        await _services.DisposeDrainedAsync();
    }

    private static ItemData Proto(uint id, EItemType type, byte subtype, EWearFlags wear, int value3 = 0,
        (EApplyType Type, uint Value)? apply = null, EAntiFlags anti = 0, params (ELimitType, uint)[] limits) => new()
    {
        Id = id, Size = 1, Type = (byte)type, Subtype = subtype, WearFlags = (uint)wear, AntiFlags = (uint)anti,
        Values = [0, 0, 0, value3, 0, 0],
        Applies = apply is { } a ? [new ItemApplyData { Type = (byte)a.Type, Value = a.Value }] : [],
        Limits = [.. limits.Select(l => new ItemLimitData { Type = (byte)l.Item1, Value = l.Item2 })],
    };

    private static ItemInstance Piece(uint vnum) =>
        new() { Id = Guid.NewGuid(), ItemId = vnum, Count = 1, Attributes = new ItemAttribute[ItemInstance.ATTRIBUTE_COUNT] };

    private ItemInstance Wear(uint vnum) => Wear(Piece(vnum));

    private ItemInstance Wear(ItemInstance item)
    {
        var vnum = item.ItemId;
        item.Position = (uint)_player.Inventory.EquipmentWindow.GetWearPosition(_items, vnum);
        _player.Inventory.SetEquipment(item, (ushort)item.Position);
        return item;
    }

    private bool CanWear(uint vnum) => _player.IsEquippable(Piece(vnum));

    // the sash's own apply (max HP 1000) never counts: only what it absorbed
    private static ItemData SashProto(uint id, int grade) => new()
    {
        Id = id, Size = 1, Type = (byte)EItemType.COSTUME, Subtype = (byte)EItemSubtype.COSTUME_SASH,
        Values = [grade, 0, 0, 0, 0, 0],
        Applies = [new ItemApplyData { Type = (byte)EApplyType.MAX_HP, Value = 1000 }],
    };

    private static ItemInstance Sash(uint vnum, int absorption, uint absorbed, params ItemAttribute[] bonuses)
    {
        var sash = Piece(vnum);
        sash.Sockets[0] = absorption;
        sash.Sockets[1] = (int)absorbed;
        bonuses.CopyTo(sash.Attributes, 0);
        return sash;
    }

    private int Bonus(EApplyType type) => _player.GetBonus(type);

    public static TheoryData<string, ELimitType, uint, bool> Limits => new()
    {
        { "level 10", ELimitType.LEVEL, 10, true }, { "level 11", ELimitType.LEVEL, 11, false },
        { "ST 20", ELimitType.STR, 20, true }, { "ST 21", ELimitType.STR, 21, false },
        { "DX 15", ELimitType.DEX, 15, true }, { "DX 16", ELimitType.DEX, 16, false },
        { "IQ 5", ELimitType.INT, 5, true }, { "IQ 6", ELimitType.INT, 6, false },
        { "HT 10", ELimitType.CON, 10, true }, { "HT 11", ELimitType.CON, 11, false },
    };

    [Theory]
    [MemberData(nameof(Limits))]
    public void Limits_LevelAndStats(string what, ELimitType type, uint value, bool wearable)
    {
        Protos[1] = Proto(1, EItemType.COSTUME, 0, 0, limits: (type, value));

        CanWear(1).Should().Be(wearable, what);
    }

    [Theory]
    [InlineData(EAntiFlags.MALE, false)]
    [InlineData(EAntiFlags.FEMALE, true)]
    [InlineData(EAntiFlags.WARRIOR, false)]
    [InlineData(EAntiFlags.SURA | EAntiFlags.SHAMAN, true)]
    public void AntiFlags_SexAndClass(EAntiFlags anti, bool wearable)
    {
        Protos[2] = Proto(2, EItemType.COSTUME, 1, 0, anti: anti);

        CanWear(2).Should().Be(wearable);
    }

    [Fact]
    public void WeaponCostume_OnlyOverAWeaponOfItsType()
    {
        CanWear(SWORD_COSTUME).Should().BeFalse("no weapon worn");
        Wear(SWORD);
        CanWear(SWORD_COSTUME).Should().BeTrue();
        CanWear(DAGGER_COSTUME).Should().BeFalse("a dagger costume over a sword");
    }

    [Fact]
    public void WeaponCostume_NotOverARod()
    {
        Wear(ROD); // a rod's subtype is 0, as a sword's: the original would let a sword costume on (not copied)

        CanWear(SWORD_COSTUME).Should().BeFalse();
    }

    [Fact]
    public void WeaponCostumeWorn_TheWeaponStays()
    {
        var sword = Wear(SWORD);
        var costume = Wear(SWORD_COSTUME);

        CanWear(SWORD).Should().BeFalse("no other weapon goes on");
        CanWear(DAGGER).Should().BeFalse();
        CanWear(ROD).Should().BeFalse();
        CanWear(ARROW).Should().BeTrue("arrows do");
        _player.CanUnequip(sword).Should().BeFalse();
        _player.CanUnequip(costume).Should().BeTrue();

        _player.Inventory.RemoveEquipment(costume);
        _player.CanUnequip(sword).Should().BeTrue();
        CanWear(DAGGER).Should().BeTrue();
    }

    [Fact]
    public void Parts_CostumesOverTheArmourAndTheWeapon_HairByItsShape()
    {
        Wear(ARMOUR);
        Wear(SWORD);
        _player.Parts().Should().Equal(ARMOUR, SWORD, 0, 0, 0);

        var body = Wear(BODY);
        var hair = Wear(HAIR);
        var weapon = Wear(SWORD_COSTUME);
        _player.Parts().Should().Equal(BODY, SWORD_COSTUME, 0, 5001, 0);
        (_player.Player.BodyPart, _player.Player.HairPart).Should().Be(((uint)BODY, 5001u), "the character select");

        _player.Inventory.RemoveEquipment(body);
        _player.Inventory.RemoveEquipment(hair);
        _player.Inventory.RemoveEquipment(weapon);
        _player.Parts().Should().Equal(ARMOUR, SWORD, 0, 0, 0);
        (_player.Player.BodyPart, _player.Player.HairPart).Should().Be(((uint)ARMOUR, 0u));
    }

    [Fact]
    public void Bonuses_OfTheCostumesCount()
    {
        var hp = _player.GetPoint(EPoint.MAX_HP);
        var attack = _player.GetPoint(EPoint.ATTACK_GRADE);
        Wear(SWORD);

        var body = Wear(BODY);
        var weapon = Wear(SWORD_COSTUME);
        (_player.GetPoint(EPoint.MAX_HP), _player.GetPoint(EPoint.ATTACK_GRADE)).Should().Be((hp + 100, attack + 7));

        _player.Inventory.RemoveEquipment(body);
        _player.Inventory.RemoveEquipment(weapon);
        (_player.GetPoint(EPoint.MAX_HP), _player.GetPoint(EPoint.ATTACK_GRADE)).Should().Be((hp, attack));
    }

    /// <summary>
    /// F2-05: apply 84 (COSTUME_ATTR_BONUS) adds N % of the costumes' own bonuses, summed per type before the
    /// percentage (CBuffOnAttributes), and not of their proto applies or of the other items' bonuses
    /// </summary>
    [Fact]
    public void CostumeAttrBonus_PercentOfTheCostumesBonusesPerType()
    {
        var hp = _player.GetPoint(EPoint.MAX_HP);
        var attack = _player.GetPoint(EPoint.ATTACK_GRADE);
        var body = Piece(BODY);
        body.Attributes[0] = new ItemAttribute((byte)EApplyType.MAX_HP, 101);
        var hair = Piece(HAIR);
        hair.Attributes[0] = new ItemAttribute((byte)EApplyType.MAX_HP, 101);
        hair.Attributes[1] = new ItemAttribute((byte)EApplyType.ATT_GRADE_BONUS, 9);
        Wear(body);
        Wear(hair);
        (_player.GetPoint(EPoint.MAX_HP), _player.GetPoint(EPoint.ATTACK_GRADE)).Should().Be((hp + 302, attack + 9));

        var charm = Piece(CHARM_SWORD);
        charm.Attributes[0] = new ItemAttribute((byte)EApplyType.ATT_GRADE_BONUS, 40);
        Wear(charm);
        (_player.GetPoint(EPoint.MAX_HP), _player.GetPoint(EPoint.ATTACK_GRADE)).Should().Be(
            (hp + 302 + 101, attack + 9 + 40 + 4), "50 % of 202 (not 50 + 50), 50 % of 9 rounded down; the weapon's own 40 not");

        _player.Inventory.RemoveEquipment(charm);
        (_player.GetPoint(EPoint.MAX_HP), _player.GetPoint(EPoint.ATTACK_GRADE)).Should().Be((hp + 302, attack + 9));
    }

    [Fact]
    public void Sash_GoesInSlot21()
    {
        CanWear(SASH_1).Should().BeTrue();
        _player.Inventory.EquipmentWindow.GetWearPosition(_items, SASH_1)
            .Should().Be(_player.Inventory.Size + 21, "the client's costume sash slot");
        var sash = Wear(SASH_1);
        _player.Inventory.EquipmentWindow.Sash.Should().BeSameAs(sash);
        _player.Inventory.EquipmentWindow.GetItem(EquipmentSlot.COSTUME_SASH).Should().BeSameAs(sash);
    }

    public static TheoryData<uint, int, ushort> SashParts => new()
    {
        { SASH_1, 1, 1 }, { SASH_4, 18, 4 }, { SASH_4, 19, 1004 }, { SASH_4, 25, 1004 },
    };

    /// <summary>The 5th part: vnum − 85000, plus 1000 from 19 % (the bigger effect); 0 without a sash</summary>
    [Theory]
    [MemberData(nameof(SashParts))]
    public void Sash_Part(uint vnum, int absorption, ushort part)
    {
        _player.Parts()[4].Should().Be(0);
        var sash = Sash(vnum, absorption, 0);
        sash.Position = (uint)_player.Inventory.EquipmentWindow.GetWearPosition(_items, vnum);
        _player.Inventory.SetEquipment(sash, (ushort)sash.Position);

        (_player.Parts()[4], _player.Player.SashPart).Should().Be((part, part), "the character select too");
        _player.Inventory.RemoveEquipment(sash);
        (_player.Parts()[4], _player.Player.SashPart).Should().Be(((ushort)0, 0u));
    }

    /// <summary>
    /// F2-04, by hand at 19 %: attack (70 + 15) × 0.19 = 16.15 → 16, + 1 = 17; magic attack (14 + 15) × 0.19 = 5.51
    /// → 6, + 1 = 7; ST 12 × 0.19 = 2.28 → 2; the negative max HP of the weapon does not pass. The sash's own bonuses:
    /// max HP 500 → 95, critical 3 → 0.57, at least 1; attack speed −4 → −0.76 + 0.5, 0 (toward zero). The sash's
    /// proto apply (max HP 1000) does not count.
    /// </summary>
    [Fact]
    public void Sash_AbsorbsAWeapon_ByHand()
    {
        Wear(Sash(SASH_4, 19, BLADE, new ItemAttribute((byte)EApplyType.MAX_HP, 500),
            new ItemAttribute((byte)EApplyType.CRITICAL_PCT, 3), new ItemAttribute((byte)EApplyType.ATTACK_SPEED, -4)));

        (Bonus(EApplyType.ATT_GRADE_BONUS), Bonus(EApplyType.MAGIC_ATT_GRADE)).Should().Be((17, 7));
        (Bonus(EApplyType.STR), Bonus(EApplyType.MAX_HP)).Should().Be((2, 95));
        (Bonus(EApplyType.CRITICAL_PCT), Bonus(EApplyType.ATTACK_SPEED)).Should().Be((1, 0));
        (Bonus(EApplyType.DEF_GRADE_BONUS), Bonus(EApplyType.MAGIC_DEF_GRADE)).Should().Be((0, 0));
    }

    /// <summary>
    /// By hand at 10 % (grade 3 with no absorption written yet): defence (40 + 2 × 6) × 0.1 = 5.2 → 5, + 1 = 6; magic
    /// defence 8 × 0.1 = 0.8 → 1, + 1 = 2
    /// </summary>
    [Fact]
    public void Sash_AbsorbsABodyArmour_ByHand_GradeAbsorptionWhenSocketIsEmpty()
    {
        Wear(Sash(SASH_3, 0, PLATE));

        (Bonus(EApplyType.DEF_GRADE_BONUS), Bonus(EApplyType.MAGIC_DEF_GRADE)).Should().Be((6, 2));
        (Bonus(EApplyType.ATT_GRADE_BONUS), Bonus(EApplyType.MAX_HP)).Should().Be((0, 0));
    }

    /// <summary>Above 20 % (the original's 25, or a bad row) counts as 20: attack 85 × 0.2 = 17, + 1 = 18</summary>
    [Theory]
    [InlineData(20)]
    [InlineData(25)]
    [InlineData(int.MaxValue)]
    public void Sash_AbsorptionCappedAt20(int absorption)
    {
        Wear(Sash(SASH_4, absorption, BLADE, new ItemAttribute((byte)EApplyType.MAX_HP, 500)));

        (Bonus(EApplyType.ATT_GRADE_BONUS), Bonus(EApplyType.MAX_HP)).Should().Be((18, 100));
    }

    /// <summary>
    /// Without an absorbed item only its own bonuses count; another absorbed item changes the bonuses at the next
    /// recalculation, and taking it off takes them all away
    /// </summary>
    [Fact]
    public void Sash_RecalculatedWithTheAbsorbedItem_AndGoneWhenTakenOff()
    {
        var sash = Wear(Sash(SASH_1, 10, 0, new ItemAttribute((byte)EApplyType.MAX_HP, 500)));
        (Bonus(EApplyType.MAX_HP), Bonus(EApplyType.ATT_GRADE_BONUS)).Should().Be((50, 0));

        _player.Inventory.RemoveEquipment(sash);
        sash.Sockets[1] = BLADE;
        Wear(sash);
        (Bonus(EApplyType.MAX_HP), Bonus(EApplyType.ATT_GRADE_BONUS)).Should().Be((50, 10), "85 × 0.1 = 8.5 → 9, + 1");

        _player.Inventory.RemoveEquipment(sash);
        (Bonus(EApplyType.MAX_HP), Bonus(EApplyType.ATT_GRADE_BONUS), Bonus(EApplyType.STR)).Should().Be((0, 0, 0));
    }

    [Theory]
    [InlineData(100, 19, 19)]
    [InlineData(1, 19, 1)]
    [InlineData(4, 10, 1)]
    [InlineData(5, 10, 1)]
    [InlineData(15, 10, 2)]
    [InlineData(-5, 10, 0)]
    [InlineData(-15, 10, -1)]
    [InlineData(0, 10, 0)]
    public void Sash_Share_RoundsAsTheOriginal(int value, int percent, int share) =>
        QuantumCore.Game.PlayerUtils.Sash.Share(value, percent).Should().Be(share);
}
