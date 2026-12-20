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
}
