using AwesomeAssertions;
using Game.Tests.Extensions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Game.Types;
using QuantumCore.API.Game.Types.Combat;
using QuantumCore.API.Game.Types.Entities;
using QuantumCore.API.Game.Types.Monsters;
using QuantumCore.API.Game.Types.Players;
using QuantumCore.API.Game.World;
using QuantumCore.Extensions;
using QuantumCore.Game.Extensions;
using QuantumCore.Game.Services;
using QuantumCore.Game.World.Entities;

namespace Game.Tests;

/// <summary>
/// Economy review of #73: the drop percentages (empty delta tables, the item rate overflow) and monster gold.
/// </summary>
public sealed class EconomyDropsTests : IAsyncDisposable
{
    private const uint MOB = 101;
    private const uint GOLD = 1;

    private readonly ServiceProvider _services;
    private readonly IItemManager _items = Substitute.For<IItemManager>();
    private readonly IMonsterManager _monsters = Substitute.For<IMonsterManager>();
    private readonly IMap _map = Substitute.For<IMap>();
    private readonly List<PlayerEntity> _players = [];
    private uint _vid = 100;

    public EconomyDropsTests()
    {
        var experience = Substitute.For<IExperienceManager, ILoadable>();
        experience.GetNeededExperience(Arg.Any<byte>()).Returns(1000u);
        experience.MaxLevel.Returns((byte)100);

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
                    { "Database:Provider", "sqlite" },
                    { "Database:ConnectionString", "Data Source=economy_drops.db" },
                })
                .Build())
            .Replace(new ServiceDescriptor(typeof(IExperienceManager), _ => experience, ServiceLifetime.Singleton))
            .Replace(new ServiceDescriptor(typeof(IFileProvider), _ => Substitute.For<IFileProvider>(),
                ServiceLifetime.Singleton))
            .BuildServiceProvider();

        _items.GetItem(Arg.Any<uint>()).Returns(call => new ItemData { Id = call.Arg<uint>() });
        _items.CreateItem(Arg.Any<ItemData>(), Arg.Any<byte>())
            .Returns(call => new ItemInstance { ItemId = call.Arg<ItemData>().Id, Count = call.Arg<byte>() });
        _map.World.GenerateVid().Returns(_ => _vid++);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var player in _players) player.Dispose();
        await _services.DisposeDrainedAsync();
    }

    /// <summary>Drop tables of a fresh <see cref="GameOptions"/>: nothing configured</summary>
    private DropProvider Drops(Random? dice = null) => new(NullLogger<DropProvider>.Instance,
        Options.Create(new GameOptions()), _items, Substitute.For<IParserService>(), Substitute.For<IFileProvider>(),
        dice ?? FixedRandom.Highest);

    private PlayerEntity Player(byte level)
    {
        var player = ActivatorUtilities.CreateInstance<PlayerEntity>(_services,
            new PlayerData { Id = 1, Name = "Hunter", Level = level, Empire = EEmpire.CHUNJO },
            Substitute.For<IGameConnection>());
        _players.Add(player);
        return player;
    }

    private MonsterEntity Monster(IDropProvider drops, byte level, EMonsterLevel rank, uint minGold = 0,
        uint maxGold = 0)
    {
        _monsters.GetMonster(MOB).Returns(new MonsterData
        {
            Id = MOB, Type = EEntityType.MONSTER, Level = level, Rank = (byte)rank, Hp = 100, Experience = 1,
            MinGold = minGold, MaxGold = maxGold,
        });
        return new MonsterEntity(_monsters, drops, Substitute.For<IAnimationManager>(), _services, _map,
            NullLogger.Instance, MOB, 1000, 1000);
    }

    // Point 1: without configured tables (GameOptions as new) every kill threw ArgumentOutOfRangeException
    // (index -1). Point 2: GetMobItemRate was 100_000_000, which overflowed the int (100 -> 14_100_654).
    // The original adds 1000 (1 in 50000) or 500 (1 in 10000) at random: the highest dice never hit those.
    [Theory]
    [InlineData(1, 1, EMonsterLevel.PAWN, 100)] // same level: index 15
    [InlineData(10, 1, EMonsterLevel.PAWN, 70)] // 9 levels below: index 6
    [InlineData(10, 1, EMonsterLevel.KING, 60)] // a boss uses the boss table
    [InlineData(1, 40, EMonsterLevel.PAWN, 180)] // clamped to index 30
    [InlineData(40, 1, EMonsterLevel.PAWN, 1)] // clamped to index 0
    public void DropPercentages_WithoutConfiguredTables_AreTheOriginal(byte playerLevel, byte mobLevel,
        EMonsterLevel rank, int expected)
    {
        var drops = Drops(FixedRandom.Highest);
        var mob = Monster(drops, mobLevel, rank);

        var (delta, range) = drops.CalculateDropPercentages(Player(playerLevel), mob);

        delta.Should().Be(expected);
        range.Should().Be(4_000_000);
    }

    [Fact]
    public void ItemRate_IsAPercentage()
    {
        Player(1).GetMobItemRate().Should().Be(100);
    }

    // Point 2: a large rate (or rate x bonuses x premium) saturates instead of wrapping to a negative chance
    [Fact]
    public void DropPercentages_HugeRate_SaturatesInsteadOfOverflowing()
    {
        var drops = Drops();
        var mob = Monster(drops, 1, EMonsterLevel.PAWN);
        var player = Substitute.For<IPlayerEntity>();
        player.GetPoint(EPoint.LEVEL).Returns(1u);
        player.GetMobItemRate().Returns(int.MaxValue);
        player.GetPoint(EPoint.MALL_ITEM_BONUS).Returns(100u);
        player.GetPremiumRemainSeconds(EPremiumType.ITEM).Returns(60);

        drops.CalculateDropPercentages(player, mob).deltaPercentage.Should().Be(int.MaxValue);
    }

    // Point 1: the startup check of the configuration
    [Theory]
    [InlineData(0, true)] // none: the original tables
    [InlineData(31, true)]
    [InlineData(3, false)]
    public void DeltaTables_AreCheckedAtStartup(int entries, bool valid)
    {
        var settings = Enumerable.Range(0, entries)
            .ToDictionary(i => $"Game:Drops:Delta:Normal:{i}", i => (string?)(i + 1).ToString());
        using var services = new ServiceCollection()
            .AddCoreServices(new ConfigurationBuilder().Build())
            .AddGameServices()
            .AddSingleton<IConfiguration>(new ConfigurationBuilder()
                .AddQuantumCoreDefaults()
                .AddInMemoryCollection(settings)
                .Build())
            .BuildServiceProvider();

        var read = () => services.GetRequiredService<IOptions<GameOptions>>().Value;

        if (valid)
        {
            // a configured table replaces the original one (not appended to it)
            read().Drops.Delta.NormalOrOriginal.Should().HaveCount(31).And
                .StartWith(entries == 0 ? DeltaChances.OriginalNormal.Take(1) : [1u]);
        }
        else
        {
            read.Should().Throw<OptionsValidationException>();
        }
    }

    // Point 3: monster gold, like the original's RewardGold. A king of the player's level always drops (100%) and,
    // not being a metin, bursts into 25-35 piles without an owner: 25 with the lowest dice, 35 with the highest.
    [Theory]
    [InlineData(false, 35)]
    [InlineData(true, 25)]
    public void KillingAKing_DropsGoldPilesWithoutAnOwner(bool lowestDice, int expectedPiles)
    {
        var player = Player(1);
        var dice = lowestDice ? FixedRandom.Lowest : FixedRandom.Highest;
        var mob = Monster(Drops(dice), 1, EMonsterLevel.KING, minGold: 100, maxGold: 100);

        mob.Damage(player, EDamageType.NORMAL, 100);

        var piles = _map.ReceivedCalls()
            .Where(c => c.GetMethodInfo().Name == nameof(IMap.AddGroundItem))
            .Select(c => c.GetArguments())
            .Where(a => ((ItemInstance)a[0]!).ItemId == GOLD)
            .ToList();
        piles.Count.Should().Be(expectedPiles);
        piles.Should().AllSatisfy(a =>
        {
            ((uint)a[3]!).Should().BePositive();
            a[4].Should().BeNull("monster gold has no owner, like the original");
        });
    }

    [Fact]
    public void MonsterWithoutGold_DropsNoGold()
    {
        var mob = Monster(Drops(), 1, EMonsterLevel.KING);

        Drops().CalculateGoldDrops(Player(1), mob).Should().BeEmpty();
    }

    [Theory]
    [InlineData(EMonsterLevel.PAWN, 1, false, 0u, 20)]
    [InlineData(EMonsterLevel.KNIGHT, 1, false, 0u, 25)]
    [InlineData(EMonsterLevel.S_KNIGHT, 1, false, 0u, 30)]
    [InlineData(EMonsterLevel.BOSS, 1, false, 0u, 50)]
    [InlineData(EMonsterLevel.KING, 1, false, 0u, 100)]
    [InlineData(EMonsterLevel.PAWN, 1, true, 0u, 40)] // premium gold doubles it
    [InlineData(EMonsterLevel.PAWN, 1, false, 50u, 30)] // mall gold bonus +50%
    [InlineData(EMonsterLevel.KING, 1, true, 0u, 100)] // never above 100
    [InlineData(EMonsterLevel.PAWN, 10, false, 0u, 14)] // 9 levels above: 20 * 70%
    [InlineData(EMonsterLevel.BOSS, 10, false, 0u, 30)] // a boss uses the boss table: 50 * 60%
    public void GoldDropPercent_LikeTheOriginal(EMonsterLevel rank, byte playerLevel, bool premium,
        uint mallBonus, int expected)
    {
        var drops = Drops();
        var mob = Monster(drops, 1, rank, maxGold: 10);
        var player = Substitute.For<IPlayerEntity>();
        player.GetPoint(EPoint.LEVEL).Returns((uint)playerLevel);
        player.GetPoint(EPoint.MALL_GOLD_BONUS).Returns(mallBonus);
        player.GetPremiumRemainSeconds(EPremiumType.GOLD).Returns(premium ? 60 : 0);

        drops.GoldDropPercent(player, mob).Should().Be(expected);
    }
}
