using AwesomeAssertions;
using QuantumCore.API.Packets;
using QuantumCore.Game.Extensions;
using QuantumCore.Tests;

namespace Game.Tests;

/// <summary>
/// S2-10 (SEC-38 of docs/qa/matriz-seguranca-e2e.md), as the original: the 10th chat line in 5 s closes the
/// connection (CHAT_HACK); in the Drop mode the lines past it are only dropped and a flood that goes on closes it on
/// the abuse counter; a shout needs level 15 and waits 15 s after the last
/// </summary>
public class ChatFloodTests
{
    private static readonly ChatOptions Defaults = new();

    private static readonly Dictionary<string, string?> DropMode = new() { ["Game:Chat:FloodAction"] = "Drop" };

    [Fact]
    public void Defaults_AreTheOriginals()
    {
        Defaults.FloodLinesPerWindow.Should().Be(10);
        Defaults.WindowSeconds.Should().Be(5);
        Defaults.FloodAction.Should().Be(ChatFloodAction.Disconnect);
        Defaults.ShoutCooldownSeconds.Should().Be(15);
        Defaults.ShoutMinLevel.Should().Be(15);
    }

    [Fact]
    public void TenthLineIn5Seconds_ClosesTheConnection()
    {
        using var world = new TickWorld(mobs: 0, players: 1);
        var player = world.Players[0];
        var connection = world.Connections[0];

        for (var i = 1; i < Defaults.FloodLinesPerWindow; i++)
        {
            player.AllowChat().Should().BeTrue($"line {i}");
        }

        connection.Closed.Should().BeFalse();
        player.AllowChat().Should().BeFalse("the 10th");
        connection.Closed.Should().BeTrue();
        player.AllowChat().Should().BeFalse("the ones queued behind it");
    }

    [Fact]
    public void NewWindow_StartsAgain()
    {
        using var world = new TickWorld(mobs: 0, players: 1);
        var player = world.Players[0];

        for (var i = 1; i < Defaults.FloodLinesPerWindow; i++) player.AllowChat();
        world.Tick(Defaults.WindowSeconds * 1000);
        for (var i = 1; i < Defaults.FloodLinesPerWindow; i++) player.AllowChat().Should().BeTrue();

        world.Connections[0].Closed.Should().BeFalse();
    }

    [Fact]
    public void NormalConversation_AllPasses()
    {
        using var world = new TickWorld(mobs: 0, players: 1);
        var player = world.Players[0];

        for (var i = 0; i < 100; i++)
        {
            player.AllowChat().Should().BeTrue($"line {i + 1}");
            world.Tick(600); // a line every 0.6 s: 8 or 9 in 5 s
        }

        world.Connections[0].Closed.Should().BeFalse();
    }

    [Fact]
    public void DropMode_ThirtyLines_NinePass_NotClosed()
    {
        using var world = new TickWorld(mobs: 0, players: 1, settings: DropMode);

        Enumerable.Range(0, 30).Count(_ => world.Players[0].AllowChat()).Should().Be(Defaults.FloodLinesPerWindow - 1);
        world.Connections[0].Closed.Should().BeFalse("dropped, not closed");
    }

    /// <summary>Each dropped line is 1/100 of what closes the connection: a short flood stays, one that goes on closes it</summary>
    [Fact]
    public void DropMode_FloodThatGoesOn_ClosesTheConnection()
    {
        using var world = new TickWorld(mobs: 0, players: 1, settings: DropMode);
        var player = world.Players[0];
        var connection = world.Connections[0];

        for (var i = 0; i < Defaults.FloodLinesPerWindow + Defaults.DroppedMessagesToKick / 2; i++) player.AllowChat();
        connection.Closed.Should().BeFalse("half of the drops that close it");

        for (var i = 0; i < Defaults.DroppedMessagesToKick; i++) player.AllowChat();
        connection.Closed.Should().BeTrue();
    }

    /// <summary>Rule 5: the check runs on every line, passed or dropped</summary>
    [Fact]
    public void Check_AllocatesNothing()
    {
        using var world = new TickWorld(mobs: 0, players: 1, settings: DropMode);
        var player = world.Players[0];
        player.Player.Level = 15;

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
        world.Connections[0].Closed.Should().BeFalse("drops short of the 100 that close it");
    }

    [Fact]
    public void Shout_BelowLevel15_IsRefusedWithTheOriginalsMessage()
    {
        using var world = new TickWorld(mobs: 0, players: 1);
        var player = world.Players[0];
        world.Connections[0].Log = [];
        player.Player.Level = 14;

        player.CanShout().Should().BeFalse();
        world.Connections[0].Log.Should().Contain(typeof(ChatOutcoming));

        player.Player.Level = 15;
        player.CanShout().Should().BeTrue();
    }

    [Fact]
    public void Shout_WaitsFifteenSecondsAfterTheLast()
    {
        using var world = new TickWorld(mobs: 0, players: 1);
        var player = world.Players[0];
        player.Player.Level = 15;

        player.CanShout().Should().BeTrue();
        player.Shouted();
        player.CanShout().Should().BeFalse();
        world.Tick(Defaults.ShoutCooldownSeconds * 1000 - 1);
        player.CanShout().Should().BeFalse("1 ms short");
        world.Tick(1);
        player.CanShout().Should().BeTrue();
    }
}
