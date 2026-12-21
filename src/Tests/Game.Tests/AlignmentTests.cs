using System.Collections.Immutable;
using AwesomeAssertions;
using Game.Tests.Extensions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using NSubstitute.Extensions;
using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Extensions;
using QuantumCore.API.Game.Party;
using QuantumCore.API.Game.Types;
using QuantumCore.API.Game.Types.Combat;
using QuantumCore.API.Game.Types.Entities;
using QuantumCore.API.Game.World;
using QuantumCore.API.Packets;
using QuantumCore.Extensions;
using QuantumCore.Game;
using QuantumCore.Game.Extensions;
using QuantumCore.Game.Services;
using QuantumCore.Game.World.Entities;

namespace Game.Tests;

/// <summary>
/// The alignment (rank) as the original: CHARACTER::Reward for monsters, CHARACTER::Dead for players,
/// UpdateAlignment for the limits and the packet, the save for the time played.
/// </summary>
public sealed class AlignmentTests : IAsyncDisposable
{
    private const uint MOB_HP = 100;

    private readonly ServiceProvider _services;
    private readonly IGameConnection _connection = Substitute.For<IGameConnection>();
    private readonly IMap _map = Substitute.For<IMap>();
    private readonly IDropProvider _drops = Substitute.For<IDropProvider>();
    private readonly IMonsterManager _monsters = Substitute.For<IMonsterManager>();
    private readonly IWorld _world = Substitute.For<IWorld>();
    private readonly List<PlayerEntity> _created = [];
    private byte _mobLevel = 1;

    public AlignmentTests()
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
                    { "Database:ConnectionString", "Data Source=alignment.db" },
                })
                .Build())
            .Replace(new ServiceDescriptor(typeof(IExperienceManager), _ => experience, ServiceLifetime.Singleton))
            .Replace(new ServiceDescriptor(typeof(IFileProvider), _ => Substitute.For<IFileProvider>(),
                ServiceLifetime.Singleton))
            .BuildServiceProvider();

        _monsters.GetMonster(Arg.Any<uint>()).Returns(_ => new MonsterData
        {
            Id = 101, Type = EEntityType.MONSTER, Level = _mobLevel, Hp = MOB_HP, Experience = 15
        });
        _drops.ReturnsForAll(ImmutableArray<ItemInstance>.Empty);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var player in _created) player.Dispose();
        await _services.DisposeDrainedAsync();
    }

    private PlayerEntity Player(uint id, EEmpire empire, int alignment, byte level = 1,
        IGameConnection? connection = null)
    {
        var player = ActivatorUtilities.CreateInstance<PlayerEntity>(_services,
            new PlayerData { Id = id, Name = "P" + id, Level = level, Empire = empire, Alignment = alignment },
            connection ?? Substitute.For<IGameConnection>(), _world);
        player.Map = _map;
        player.Health = 100;
        _world.GetPlayerByPid(id).Returns(player);
        _created.Add(player);
        return player;
    }

    private void KillMonster(PlayerEntity killer)
    {
        var mob = new MonsterEntity(_monsters, _drops, Substitute.For<IAnimationManager>(), _services, _map,
            NullLogger.Instance, 101, 0, 0);
        mob.Damage(killer, EDamageType.NORMAL, (int)MOB_HP);
        mob.Dead.Should().BeTrue();
    }

    // ---- the rules ----

    [Theory]
    [InlineData(1, 1, 0, false, 2)] // no negative alignment: 2
    [InlineData(1, 1, 5000, true, 2)] // the item only speeds up a negative one
    [InlineData(1, 1, -1, false, 7)] // negative: 7
    [InlineData(1, 1, -1, true, 14)] // with the item 70051: 14
    [InlineData(10, 20, -1, false, 7)] // 10 levels below the killer still counts
    [InlineData(9, 20, -1, false, 0)] // 11 below: nothing
    [InlineData(9, 20, 0, false, 0)]
    [InlineData(90, 1, 0, false, 2)] // far above: the same 2
    public void MonsterKill_ByTheLevelDifferenceAndTheAlignment(int mob, int killer, int alignment, bool item,
        int expected) =>
        AlignmentRules.MonsterKill(mob, killer, alignment, item).Should().Be(expected);

    [Theory]
    [InlineData(true, false, 0, true)]
    [InlineData(true, false, 100, true)]
    [InlineData(true, false, -1, false)] // a victim with a negative alignment is free to kill
    [InlineData(true, true, 0, false)] // a duel
    [InlineData(false, false, 0, false)] // another empire
    public void IsMurder_LikeTheOriginal(bool sameEmpire, bool duel, int victim, bool expected) =>
        AlignmentRules.IsMurder(sameEmpire, duel, victim).Should().Be(expected);

    [Theory]
    [InlineData(32, 0, true)] // number(1, 100) < 33: 32 of 100 rolls spare a killer without a negative alignment
    [InlineData(33, 0, false)]
    [InlineData(19, -1, true)] // < 20 for one with a negative alignment
    [InlineData(20, -1, false)]
    public void Spared_ByTheRollAndTheKillersAlignment(int roll, int killer, bool expected) =>
        AlignmentRules.Spared(roll, killer).Should().Be(expected);

    [Theory]
    [InlineData(1, -20000)]
    [InlineData(2, -10000)]
    [InlineData(3, -6666)] // the int division of the original
    [InlineData(8, -2500)]
    public void PartyShare_SplitsTheMurderPenalty(int members, int expected) =>
        AlignmentRules.PartyShare(members).Should().Be(expected);

    [Theory]
    [InlineData(10, 0, false, false, 50)] // 5 a minute
    [InlineData(10, -1, false, false, 600)] // 60 a minute for a negative alignment
    [InlineData(10, -1, true, false, 1200)] // 120 with the item 70050
    [InlineData(10, 0, false, true, 0)] // nothing in a peace zone
    [InlineData(0, -1, false, false, 0)]
    public void PlayTime_ByTheMinute(int minutes, int alignment, bool item, bool peace, int expected) =>
        AlignmentRules.PlayTime(minutes, alignment, item, peace).Should().Be(expected);

    // ---- the player ----

    [Theory]
    [InlineData(199999, 5, 200000)]
    [InlineData(-199999, -5, -200000)]
    [InlineData(0, int.MaxValue, 200000)] // no overflow
    [InlineData(0, int.MinValue, -200000)]
    public void AddAlignment_StaysWithinTheLimits(int start, int amount, int expected)
    {
        var player = Player(1, EEmpire.CHUNJO, start);

        player.AddAlignment(amount);

        player.Alignment.Should().Be(expected);
    }

    [Fact]
    public void AddAlignment_SendsTheTenth_OnlyWhenItChanges()
    {
        var player = Player(1, EEmpire.CHUNJO, -10005, connection: _connection);
        player.Player.Alignment.Should().Be(-10005);

        player.AddAlignment(3); // −10002: still −1000 shown
        _connection.DidNotReceive().Send(Arg.Any<CharacterUpdate>());

        player.AddAlignment(4); // −9998: −999 shown
        _connection.Received(1).Send(Arg.Is<CharacterUpdate>(p => p.RankPoints == -999 && p.Vid == player.Vid));
    }

    [Fact]
    public void CharacterInfoAndUpdate_CarryTheTenth()
    {
        var player = Player(1, EEmpire.CHUNJO, -12345, connection: _connection);
        var other = Substitute.For<IConnection>();

        player.SendCharacterAdditional(other);
        player.SendCharacterUpdate();

        other.Received(1).Send(Arg.Is<CharacterInfo>(p => p.RankPoints == -1234));
        _connection.Received(1).Send(Arg.Is<CharacterUpdate>(p => p.RankPoints == -1234));
    }

    [Fact]
    public void KillingAMonster_GivesTwo()
    {
        var player = Player(1, EEmpire.CHUNJO, 0);

        KillMonster(player);

        player.Alignment.Should().Be(2);
    }

    [Fact]
    public void KillingAMonster_WithANegativeAlignment_GivesSeven()
    {
        var player = Player(1, EEmpire.CHUNJO, -500);

        KillMonster(player);

        player.Alignment.Should().Be(-493);
    }

    [Fact]
    public void KillingAMonsterElevenLevelsBelow_GivesNothing()
    {
        _mobLevel = 1;
        var player = Player(1, EEmpire.CHUNJO, -500, level: 12);

        KillMonster(player);

        player.Alignment.Should().Be(-500);
    }

    [Fact]
    public void Murder_CostsTheKiller20000()
    {
        var killer = Player(1, EEmpire.CHUNJO, 1000);
        var victim = Player(2, EEmpire.CHUNJO, 0);
        victim.RollInclusive = (_, max) => max; // 100: not spared

        victim.PunishMurder(killer, duel: false);

        killer.Alignment.Should().Be(1000 - 20000);
        victim.Alignment.Should().Be(0);
    }

    [Fact]
    public void Murder_SparedByTheRoll_CostsNothing()
    {
        var killer = Player(1, EEmpire.CHUNJO, 1000);
        var victim = Player(2, EEmpire.CHUNJO, 0);
        victim.RollInclusive = (min, _) => min; // 1

        victim.PunishMurder(killer, duel: false);

        killer.Alignment.Should().Be(1000);
    }

    [Theory]
    [InlineData(EEmpire.SHINSOO, 0, false)] // another empire
    [InlineData(EEmpire.CHUNJO, -1, false)] // a victim with a negative alignment
    [InlineData(EEmpire.CHUNJO, 0, true)] // a duel
    public void NoMurder_CostsNothing(EEmpire victimEmpire, int victimAlignment, bool duel)
    {
        var killer = Player(1, EEmpire.CHUNJO, 1000);
        var victim = Player(2, victimEmpire, victimAlignment);
        victim.RollInclusive = (_, max) => max;

        victim.PunishMurder(killer, duel);

        killer.Alignment.Should().Be(1000);
    }

    [Fact]
    public void Murder_InAParty_IsSharedByTheMembersNearTheKiller()
    {
        var killer = Player(1, EEmpire.CHUNJO, 0);
        var near = Player(3, EEmpire.CHUNJO, 0);
        var far = Player(4, EEmpire.CHUNJO, 0);
        var otherMap = Player(5, EEmpire.CHUNJO, 0);
        near.PositionX = 4000;
        far.PositionX = 6000;
        otherMap.Map = Substitute.For<IMap>();
        var party = new PartyData
        {
            LeaderId = 1,
            Members = [new PartyMember(1, "P1"), new PartyMember(3, "P3"), new PartyMember(4, "P4"),
                new PartyMember(5, "P5"), new PartyMember(6, "Offline")]
        };
        foreach (var member in new[] { killer, near, far, otherMap }) member.SetParty(party);
        _world.GetPlayerByPid(6).Returns((IPlayerEntity?)null);
        var victim = Player(2, EEmpire.CHUNJO, 0);
        victim.RollInclusive = (_, max) => max;

        victim.PunishMurder(killer, duel: false);

        (killer.Alignment, near.Alignment, far.Alignment, otherMap.Alignment).Should()
            .Be((-10000, -10000, 0, 0));
    }

    [Fact]
    public void ADeathInADuel_IsNoMurder()
    {
        var killer = Player(1, EEmpire.CHUNJO, 1000);
        var victim = Player(2, EEmpire.CHUNJO, 0);
        victim.RollInclusive = (_, max) => max;
        var pvp = _services.GetRequiredService<PvpManager>();
        pvp.Request(killer, victim);
        pvp.Request(victim, killer);

        victim.Damage(killer, EDamageType.NORMAL, 1000);

        victim.Dead.Should().BeTrue();
        killer.Alignment.Should().Be(1000);
    }
}
