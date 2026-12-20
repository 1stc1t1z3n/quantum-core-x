using System.Collections.Immutable;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Game.Types.Entities;
using QuantumCore.API.Game.World;
using QuantumCore.API.Packets;
using QuantumCore.Game.Drops;
using QuantumCore.Game.PacketHandlers.Game;
using QuantumCore.Game.Services;
using QuantumCore.Game.World.Entities;

namespace Game.Tests;

/// <summary>F2-15: the drop list of the target board, only for visible monsters and metins, once every 3 s</summary>
public sealed class TargetInfoLoadHandlerTests : IAsyncDisposable
{
    private const uint DOG = 101;
    private const uint SWORD = 10;

    private readonly FakeTimeProvider _time = new();
    private readonly IDropProvider _drops = Substitute.For<IDropProvider>();
    private readonly IItemManager _items = Substitute.For<IItemManager>();
    private readonly IMonsterManager _monsters = Substitute.For<IMonsterManager>();
    private readonly IMap _map = Substitute.For<IMap>();
    private readonly IGameConnection _connection = Substitute.For<IGameConnection>();
    private readonly IPlayerEntity _player = Substitute.For<IPlayerEntity>();
    private readonly List<IEntity> _nearby = [];
    private readonly ServiceProvider _services;

    private uint _nextVid = 100;

    public TargetInfoLoadHandlerTests()
    {
        // what the NPC and metin behaviours resolve
        _services = new ServiceCollection()
            .AddLogging()
            .AddSingleton(Substitute.For<INpcTranslationManager>())
            .AddSingleton(Substitute.For<IWorld>())
            .AddSingleton(_monsters)
            .AddSingleton(_drops)
            .AddSingleton(Substitute.For<IAnimationManager>())
            .BuildServiceProvider();
        _drops.CommonDrops.Returns(ImmutableArray<CommonDropEntry>.Empty);
        _drops.LevelDrops.Returns(ImmutableArray<LevelItemGroup>.Empty);
        _drops.EtcDrops.Returns(ImmutableArray<EtcItemDropEntry>.Empty);
        _drops.GetDropItemsGroupForMob(DOG).Returns(new DropItemGroup
        {
            MonsterProtoId = DOG, Drops = [new DropItemGroup.Drop { ItemProtoId = SWORD, Amount = 3, Chance = 1 }]
        });
        _map.World.GenerateVid().Returns(_ => _nextVid++);
        _player.Map.Returns(_map);
        _player.NearbyEntities.Returns(_nearby);
        _player.Connection.Returns(_connection);
        _connection.Player.Returns(_player);
    }

    public ValueTask DisposeAsync() => _services.DisposeAsync();

    private MonsterEntity Spawn(EEntityType type, bool visible = true)
    {
        _monsters.GetMonster(DOG).Returns(new MonsterData { Id = DOG, Type = type, Hp = 100 });
        var mob = new MonsterEntity(_monsters, _drops, Substitute.For<IAnimationManager>(), _services, _map,
            NullLogger.Instance, DOG, 0, 0);
        _map.GetEntity(mob.Vid).Returns(mob);
        if (visible) _nearby.Add(mob);
        return mob;
    }

    private Task RequestAsync(uint vid) => new TargetInfoLoadHandler(_drops, _items, _time).ExecuteAsync(
        new GamePacketContext<TargetInfoLoad>(new TargetInfoLoad { Vid = vid }, _connection),
        TestContext.Current.CancellationToken);

    private List<TargetInfo> Sent() => [.. _connection.ReceivedCalls()
        .Select(c => c.GetArguments().FirstOrDefault()).OfType<TargetInfo>()];

    [Theory]
    [InlineData(EEntityType.MONSTER)]
    [InlineData(EEntityType.METIN_STONE)]
    public async Task VisibleMonsterOrMetin_GetsOnePacketPerDropAsync(EEntityType type)
    {
        var mob = Spawn(type);

        await RequestAsync(mob.Vid);

        Sent().Should().ContainSingle().Which.Should().BeEquivalentTo(
            new TargetInfo { Vid = mob.Vid, Race = DOG, ItemVnum = SWORD, Count = 3 });
    }

    [Fact]
    public async Task UnknownVid_IsIgnoredWithoutErrorAsync()
    {
        await RequestAsync(0xDEAD);

        Sent().Should().BeEmpty();
    }

    [Fact]
    public async Task PlayerVid_IsIgnoredAsync()
    {
        var other = Substitute.For<IPlayerEntity>();
        other.Vid.Returns(7u);
        _map.GetEntity(7).Returns(other);
        _nearby.Add(other);

        await RequestAsync(7);

        Sent().Should().BeEmpty();
    }

    [Fact]
    public async Task Npc_IsIgnoredAsync()
    {
        var npc = Spawn(EEntityType.NPC);

        await RequestAsync(npc.Vid);

        Sent().Should().BeEmpty();
    }

    [Fact]
    public async Task MonsterOutOfView_IsIgnoredAsync()
    {
        var mob = Spawn(EEntityType.MONSTER, visible: false);

        await RequestAsync(mob.Vid);

        Sent().Should().BeEmpty();
    }

    [Fact]
    public async Task SecondRequestBefore3Seconds_IsIgnored_EvenForAnotherMonsterAsync()
    {
        var mob = Spawn(EEntityType.MONSTER);
        var other = Spawn(EEntityType.MONSTER);
        await RequestAsync(mob.Vid);

        _time.Advance(TimeSpan.FromSeconds(2.9));
        await RequestAsync(mob.Vid);
        await RequestAsync(other.Vid);
        Sent().Should().HaveCount(1);

        _time.Advance(TimeSpan.FromSeconds(0.1));
        await RequestAsync(other.Vid);
        Sent().Should().HaveCount(2);
        Sent()[1].Vid.Should().Be(other.Vid);
    }
}
