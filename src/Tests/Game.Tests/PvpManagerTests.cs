using AwesomeAssertions;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Core.Timekeeping;
using QuantumCore.API.Game.Party;
using QuantumCore.API.Game.Types;
using QuantumCore.API.Game.World;
using QuantumCore.API.Packets;
using QuantumCore.Core.Event;
using QuantumCore.Game;

namespace Game.Tests;

/// <summary>S1-11: /pvp asks and the other's /pvp accepts, like the original CPVPManager (pvp.cpp)</summary>
public class PvpManagerTests
{
    private readonly FakeTimeProvider _time = new();
    private readonly ServerClock _clock;
    private readonly EventSystem _events = new();
    private readonly IWorld _world = Substitute.For<IWorld>();
    private readonly List<IPlayerEntity> _online = [];
    private readonly PvpManager _pvp;

    public PvpManagerTests()
    {
        _clock = new ServerClock(_time);
        _world.GetPlayers().Returns(_ => _online);
        _world.GetPlayerByPid(Arg.Any<uint>()).Returns(c => _online.FirstOrDefault(p => p.Player.Id == c.Arg<uint>()));
        _pvp = new PvpManager(_world, _events, _time);
    }

    private IPlayerEntity Player(uint id, EEmpire empire = EEmpire.SHINSOO)
    {
        var player = Substitute.For<IPlayerEntity>();
        player.Player.Returns(new PlayerData { Id = id, Name = $"p{id}" });
        player.Name.Returns($"p{id}");
        player.Vid.Returns(1000 + id);
        player.Empire.Returns(empire);
        player.Connection.Returns(Substitute.For<IGameConnection>());
        _online.Add(player);
        return player;
    }

    private void Wait(TimeSpan time)
    {
        _time.Advance(time);
        _events.Update(new TickContext(_clock, time, _clock.Now));
    }

    private static void ShouldHaveSeen(IPlayerEntity player, IPlayerEntity src, IPlayerEntity dst, byte mode) =>
        player.Connection.Received(1).Send(Arg.Is<Pvp>(p => p.VidSrc == src.Vid && p.VidDst == dst.Vid && p.Mode == mode));

    [Fact]
    public void Ask_DoesNotAllowHits_UntilTheOtherAccepts()
    {
        var (a, b, watcher) = (Player(1), Player(2), Player(3));

        _pvp.Request(a, b);

        _pvp.CanAttack(a, b).Should().BeFalse();
        _pvp.CanAttack(b, a).Should().BeFalse();
        ShouldHaveSeen(watcher, a, b, 1); // AGREE: a asked

        _pvp.Request(b, a);

        _pvp.CanAttack(a, b).Should().BeTrue();
        _pvp.CanAttack(b, a).Should().BeTrue();
        ShouldHaveSeen(watcher, b, a, 2); // FIGHT, high pid first
    }

    [Fact]
    public void AskingTwice_DoesNotStartTheDuel()
    {
        var (a, b) = (Player(1), Player(2));

        _pvp.Request(a, b);
        _pvp.Request(a, b);

        _pvp.CanAttack(a, b).Should().BeFalse();
    }

    [Fact]
    public void SameEmpire_WithoutADuel_CannotHit_OtherEmpire_Can()
    {
        var (a, b, enemy) = (Player(1), Player(2), Player(3, EEmpire.CHUNJO));

        _pvp.CanAttack(a, b).Should().BeFalse();
        _pvp.CanAttack(a, a).Should().BeFalse();
        _pvp.CanAttack(a, enemy).Should().BeTrue();
    }

    [Fact]
    public void SameParty_CannotHit_EvenInADuel()
    {
        var (a, b) = (Player(1), Player(2));
        var party = new PartyData { LeaderId = 1 };
        a.Party.Returns(party);
        b.Party.Returns(party);
        _pvp.Request(a, b);
        _pvp.Request(b, a);

        _pvp.CanAttack(a, b).Should().BeFalse();
    }

    [Fact]
    public void Kill_EndsTheFight_AndTheLoserTakesRevengeWithPvp()
    {
        var (a, b, watcher) = (Player(1), Player(2), Player(3));
        _pvp.Request(a, b);
        _pvp.Request(b, a);

        _pvp.Died(b, a);

        _pvp.CanAttack(a, b).Should().BeFalse();
        ShouldHaveSeen(watcher, a, b, 3); // REVENGE: a won and waits

        _pvp.Request(b, a);

        _pvp.CanAttack(b, a).Should().BeTrue();
    }

    [Fact]
    public void DeathByAMonster_ChangesNothing()
    {
        var (a, b) = (Player(1), Player(2));
        _pvp.Request(a, b);
        _pvp.Request(b, a);

        _pvp.Died(b, null);

        _pvp.CanAttack(a, b).Should().BeTrue();
    }

    [Fact]
    public void Duel_EndsAfterTenMinutesWithoutAHit_AndEachHitKeepsItAlive()
    {
        var (a, b, watcher) = (Player(1), Player(2), Player(3));
        _pvp.Request(a, b);
        _pvp.Request(b, a);

        Wait(TimeSpan.FromMinutes(9));
        _pvp.CanAttack(a, b).Should().BeTrue(); // the hit at 9 min
        Wait(TimeSpan.FromMinutes(9));
        _pvp.IsFight(1, 2).Should().BeTrue();

        Wait(TimeSpan.FromMinutes(1));
        _pvp.IsFight(1, 2).Should().BeFalse();
        ShouldHaveSeen(watcher, b, a, 0); // NONE
        _events.Count.Should().Be(0);
    }

    [Fact]
    public void Leaving_EndsTheDuel()
    {
        var (a, b, watcher) = (Player(1), Player(2), Player(3));
        _pvp.Request(a, b);
        _pvp.Request(b, a);
        _online.Remove(a); // OnDespawn runs after the world dropped the player

        _pvp.Leave(a);

        _pvp.IsFight(1, 2).Should().BeFalse();
        ShouldHaveSeen(watcher, b, a, 0);
        Wait(PvpManager.Expiry);
        _events.Count.Should().Be(0);
    }
}
