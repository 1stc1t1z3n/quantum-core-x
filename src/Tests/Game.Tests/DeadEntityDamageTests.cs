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
using QuantumCore.API.Game.Types;
using QuantumCore.API.Game.Types.Combat;
using QuantumCore.API.Game.Types.Entities;
using QuantumCore.API.Game.Types.Skills;
using QuantumCore.API.Game.World;
using QuantumCore.API.Packets;
using QuantumCore.Extensions;
using QuantumCore.Game;
using QuantumCore.Game.Extensions;
using QuantumCore.Game.PacketHandlers.Game;
using QuantumCore.Game.Services;
using QuantumCore.Game.World.Entities;

namespace Game.Tests;

/// <summary>
/// S1-44: a corpse stays on the map for ~5 s; hitting it must not take HP nor give XP or drops again.
/// S1-11: a player of the same empire takes damage only in a duel, whatever path the hit comes from.
/// </summary>
public sealed class DeadEntityDamageTests : IAsyncDisposable
{
    private const uint MOB_HP = 100;
    private const uint MOB_EXP = 15;

    private readonly ServiceProvider _services;
    private readonly PlayerEntity _player;
    private readonly IGameConnection _connection = Substitute.For<IGameConnection>();
    private readonly IMap _map = Substitute.For<IMap>();
    private readonly IDropProvider _drops = Substitute.For<IDropProvider>();
    private readonly IMonsterManager _monsters = Substitute.For<IMonsterManager>();

    public DeadEntityDamageTests()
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
                    { "Database:ConnectionString", "Data Source=dead_entity.db" },
                })
                .Build())
            .Replace(new ServiceDescriptor(typeof(IExperienceManager), _ => experience, ServiceLifetime.Singleton))
            .Replace(new ServiceDescriptor(typeof(IFileProvider), _ => Substitute.For<IFileProvider>(),
                ServiceLifetime.Singleton))
            .BuildServiceProvider();

        _player = ActivatorUtilities.CreateInstance<PlayerEntity>(_services,
            new PlayerData { Id = 1, Name = "Hitter", Level = 1, Empire = EEmpire.CHUNJO }, _connection);
        _connection.Player.Returns(_player);

        _monsters.GetMonster(Arg.Any<uint>()).Returns(_ => new MonsterData
        {
            Id = 101, Type = EEntityType.MONSTER, Level = 1, Hp = MOB_HP, Experience = MOB_EXP
        });
        _drops.ReturnsForAll(ImmutableArray.Create(new ItemInstance { ItemId = 27001, Count = 1 }));
    }

    public async ValueTask DisposeAsync()
    {
        _player.Dispose();
        await _services.DisposeDrainedAsync();
    }

    private MonsterEntity Monster() => new(_monsters, _drops, Substitute.For<IAnimationManager>(), _services,
        _map, NullLogger.Instance, 101, 0, 0);

    private MonsterEntity DeadMonster()
    {
        var mob = Monster();
        _player.SetPoint(EPoint.EXPERIENCE, 0);
        mob.Damage(_player, EDamageType.NORMAL, (int)MOB_HP).Should().Be((int)MOB_HP);
        mob.Dead.Should().BeTrue();
        _player.GetPoint(EPoint.EXPERIENCE).Should().Be(MOB_EXP);
        return mob;
    }

    [Fact]
    public void HitOnDeadMonster_TakesNoHp_AndGivesNoXp()
    {
        var mob = DeadMonster();
        var hp = mob.Health;

        mob.Damage(_player, EDamageType.NORMAL, 10).Should().Be(-1);

        mob.Health.Should().Be(hp);
        _player.GetPoint(EPoint.EXPERIENCE).Should().Be(MOB_EXP);
    }

    [Fact]
    public void TwoLethalHitsInTheSameTick_GiveXpAndDropsOnce()
    {
        var mob = Monster();

        mob.Damage(_player, EDamageType.NORMAL, (int)MOB_HP);
        mob.Damage(_player, EDamageType.NORMAL, (int)MOB_HP);

        _player.GetPoint(EPoint.EXPERIENCE).Should().Be(MOB_EXP);
        _drops.Received(1).CalculateDropPercentages(_player, mob);
        _map.ReceivedWithAnyArgs(5).AddGroundItem(default!, default, default); // one per drop table, once
    }

    [Fact]
    public async Task SkillAttackPacketOnDeadMonster_DoesNothing()
    {
        var mob = DeadMonster();
        var hp = mob.Health;
        _player.Map = _map;
        _map.GetEntity(mob.Vid).Returns(mob);

        await ActivatorUtilities.CreateInstance<AttackHandler>(_services).ExecuteAsync(
            new GamePacketContext<Attack>(new Attack { Vid = mob.Vid, SkillMotion = ESkill.THREE_WAY_CUT },
                _connection), TestContext.Current.CancellationToken);

        mob.Health.Should().Be(hp);
        _player.GetPoint(EPoint.EXPERIENCE).Should().Be(MOB_EXP);
    }

    [Fact]
    public void DeadPlayer_CannotAttack()
    {
        var mob = Monster();
        _player.Die();

        _player.Attack(mob);

        mob.Health.Should().Be(MOB_HP);
    }

    [Fact]
    public void HitOnDeadPlayer_TakesNoHp()
    {
        using var victim = ActivatorUtilities.CreateInstance<PlayerEntity>(_services,
            new PlayerData { Id = 2, Name = "Victim", Level = 1, Empire = EEmpire.SHINSOO },
            Substitute.For<IGameConnection>());
        victim.Health = 0;
        victim.Die();

        victim.Damage(_player, EDamageType.NORMAL, 10).Should().Be(-1);

        victim.Health.Should().Be(0);
    }

    private PlayerEntity SameEmpirePlayer()
    {
        var victim = ActivatorUtilities.CreateInstance<PlayerEntity>(_services,
            new PlayerData { Id = 3, Name = "Neighbour", Level = 1, Empire = EEmpire.CHUNJO },
            Substitute.For<IGameConnection>());
        victim.Health = 100;
        return victim;
    }

    [Fact]
    public void DamageFromASameEmpirePlayer_WithoutADuel_IsRefused()
    {
        using var victim = SameEmpirePlayer();

        victim.Damage(_player, EDamageType.NORMAL, 10).Should().Be(-1);

        victim.Health.Should().Be(100);
    }

    [Fact]
    public void DamageFromAMonster_NeedsNoDuel()
    {
        using var victim = SameEmpirePlayer();

        victim.Damage(Monster(), EDamageType.NORMAL, 10).Should().BePositive();
    }

    [Fact]
    public void DamageFromASameEmpirePlayer_InADuel_IsDealt()
    {
        using var victim = SameEmpirePlayer();
        var pvp = _services.GetRequiredService<PvpManager>();
        pvp.Request(_player, victim);
        pvp.Request(victim, _player);

        victim.Damage(_player, EDamageType.NORMAL, 10).Should().BePositive();

        victim.Health.Should().BeLessThan(100);
    }
}
