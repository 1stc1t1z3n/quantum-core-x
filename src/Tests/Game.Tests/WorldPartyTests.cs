using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Game.Party;
using QuantumCore.API.Game.World;
using QuantumCore.Game;
using QuantumCore.Game.Services;
using QuantumCore.Game.World;

namespace Game.Tests;

/// <summary>The world tells the party when a player logs in or out, after spawning / saving, and never fails on it.</summary>
public class WorldPartyTests
{
    private readonly IMap _map = Substitute.For<IMap>();

    private async Task<World> WorldAsync(IPartyManager parties)
    {
        _map.Name.Returns("test_map");
        _map.Width.Returns(1u);
        _map.Height.Returns(1u);
        var atlas = Substitute.For<IAtlasProvider>();
        var services = Substitute.For<IServiceProvider>();
        services.GetService(typeof(IAtlasProvider)).Returns(atlas);
        var cache = Substitute.For<ICacheManager>();
        cache.KeysAsync(Arg.Any<string>()).Returns([]);

        var world = new World(NullLogger<World>.Instance, Substitute.For<IItemManager>(), cache,
            Substitute.For<ISpawnGroupProvider>(), services, Substitute.For<INpcShopProvider>(), parties);
        atlas.GetAsync(world).Returns([_map]);
        await world.LoadAsync(TestContext.Current.CancellationToken);
        return world;
    }

    private IPlayerEntity Player(uint pid, string name = "hero")
    {
        var player = Substitute.For<IPlayerEntity>();
        player.Name.Returns(name);
        player.Player.Returns(new PlayerData { Id = pid, Name = name });
        player.PositionX.Returns(1);
        player.PositionY.Returns(1);
        player.Map.Returns(_map);
        return player;
    }

    [Fact]
    public async Task Spawn_RelinksParty_AndDespawn_UnlinksAfterSavingAsync()
    {
        var parties = new PartyManager(new FakeTimeProvider());
        var world = await WorldAsync(parties);
        var player = Player(pid: 1);
        var party = parties.Join(1, "hero", 2, "friend", out _)!;
        parties.TryAddPendingInvite(1, 3, out _).Should().BeTrue();

        world.SpawnEntity(player);
        Received.InOrder(() =>
        {
            _map.SpawnEntity(player);
            player.SetParty(party);
        });

        await world.DespawnPlayerAsync(player);
        Received.InOrder(() =>
        {
            _ = player.OnDespawnAsync();
            _map.DespawnEntity(player);
            player.SetParty(null);
        });
        parties.TakePendingInvite(1, 3).Should().BeFalse();
        party.Members.Should().HaveCount(2, "a member who logs out stays in the party as offline");
    }

    [Fact]
    public async Task PartyFailure_DoesNotStopSpawnOrDespawnAsync()
    {
        var parties = Substitute.For<IPartyManager>();
        parties.GetPartyByMemberId(Arg.Any<uint>()).Throws(new InvalidOperationException("boom"));
        parties.When(p => p.ClearPendingInvites(Arg.Any<uint>())).Throw(new InvalidOperationException("boom"));
        var world = await WorldAsync(parties);
        var player = Player(pid: 1);

        world.SpawnEntity(player);
        _map.Received().SpawnEntity(player);
        world.GetPlayer("hero").Should().BeSameAs(player);

        await world.DespawnPlayerAsync(player);
        await player.Received().OnDespawnAsync();
        _map.Received().DespawnEntity(player);
        world.GetPlayer("hero").Should().BeNull();
    }

    [Fact]
    public async Task SaveFailsAtTheDespawn_ThePlayerStillLeavesTheMapAndTheSessionEndsAsync()
    {
        var world = await WorldAsync(new PartyManager(new FakeTimeProvider()));
        var player = Player(pid: 1);
        player.OnDespawnAsync().ThrowsAsync(new InvalidOperationException("boom"));
        world.SpawnEntity(player);

        await FluentActions.Awaiting(() => world.DespawnPlayerAsync(player)).Should()
            .ThrowAsync<InvalidOperationException>("the caller knows the save failed");

        _map.Received(1).DespawnEntity(player);
        player.Received(1).Disconnect();
    }

    [Fact]
    public async Task DespawnBeforeTheMapTookTheSpawn_StillTakesThePlayerOutOfTheMapAsync()
    {
        var world = await WorldAsync(new PartyManager(new FakeTimeProvider()));
        var player = Player(pid: 1);
        player.Map.Returns((IMap?)null); // the map sets it in its next update
        world.SpawnEntity(player);

        await world.DespawnPlayerAsync(player);

        _map.Received(1).DespawnEntity(player);
    }

    [Fact]
    public async Task RefusedSession_DoesNotRemoveTheSessionInTheGameAsync()
    {
        var world = await WorldAsync(new PartyManager(new FakeTimeProvider()));
        var inTheGame = Player(pid: 1);
        var refused = Player(pid: 1);

        world.SpawnEntity(inTheGame);
        world.SpawnEntity(refused); // S1-64: one entity per character
        world.DespawnEntity(refused);

        world.GetPlayer("hero").Should().BeSameAs(inTheGame);
    }
}
