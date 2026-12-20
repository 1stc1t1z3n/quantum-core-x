using AwesomeAssertions;
using QuantumCore.Game.Extensions;
using QuantumCore.Tests;

namespace Game.Tests;

/// <summary>
/// S2-10 (SEC-38 of docs/qa/matriz-seguranca-e2e.md): each player's chat lines, whispers and commands past
/// <see cref="ChatOptions.MessagesPerWindow"/> are dropped without closing the connection, a flood that goes on
/// closes it on the abuse counter, and a shout waits <see cref="ChatOptions.ShoutCooldownSeconds"/> after the last
/// </summary>
public class ChatFloodTests
{
    private static readonly ChatOptions Defaults = new();

    [Fact]
    public void ThirtyInUnderASecond_TheFirstTenPass_ThenTheNextWindowAgain()
    {
        using var world = new TickWorld(mobs: 0, players: 1);
        var player = world.Players[0];

        var passed = Enumerable.Range(0, 30).Count(_ => player.AllowChat());

        passed.Should().Be(Defaults.MessagesPerWindow).And.Be(10);
        world.Connections[0].Closed.Should().BeFalse("dropped, not closed");
        world.Tick(Defaults.WindowSeconds * 1000);
        player.AllowChat().Should().BeTrue("a new window");
    }

    [Fact]
    public void NormalConversation_AllPasses()
    {
        using var world = new TickWorld(mobs: 0, players: 1);
        var player = world.Players[0];

        for (var i = 0; i < 300; i++)
        {
            player.AllowChat().Should().BeTrue($"line {i + 1}");
            world.Tick(150); // a fast typist: under 7 a second
        }

        world.Connections[0].Closed.Should().BeFalse();
    }

    /// <summary>Each dropped line is 1/100 of what closes the connection: a short flood stays, one that goes on closes it</summary>
    [Fact]
    public void FloodThatGoesOn_ClosesTheConnection()
    {
        using var world = new TickWorld(mobs: 0, players: 1);
        var player = world.Players[0];
        var connection = world.Connections[0];

        for (var i = 0; i < Defaults.MessagesPerWindow + Defaults.DroppedMessagesToKick / 2; i++) player.AllowChat();
        connection.Closed.Should().BeFalse("half of the drops that close it");

        for (var i = 0; i < Defaults.DroppedMessagesToKick; i++) player.AllowChat();
        connection.Closed.Should().BeTrue();
    }

    /// <summary>Rule 5: the check runs on every line, passed or dropped</summary>
    [Fact]
    public void Check_AllocatesNothing()
    {
        using var world = new TickWorld(mobs: 0, players: 1);
        var player = world.Players[0];

        long Round()
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < 20; i++) player.AllowChat();
            player.CanShout();
            player.Shouted();
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }

        Round(); // JIT
        Round().Should().Be(0);
        world.Connections[0].Closed.Should().BeFalse("30 drops of 100");
    }

    [Fact]
    public void Shout_WaitsFifteenSecondsAfterTheLast()
    {
        using var world = new TickWorld(mobs: 0, players: 1);
        var player = world.Players[0];

        player.CanShout().Should().BeTrue();
        player.Shouted();
        player.CanShout().Should().BeFalse();
        world.Tick(Defaults.ShoutCooldownSeconds * 1000 - 1);
        player.CanShout().Should().BeFalse("1 ms short");
        world.Tick(1);
        player.CanShout().Should().BeTrue();
        Defaults.ShoutCooldownSeconds.Should().Be(15);
    }
}
