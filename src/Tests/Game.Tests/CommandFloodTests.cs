using AwesomeAssertions;
using QuantumCore.Game.Extensions;
using QuantumCore.Tests;

namespace Game.Tests;

/// <summary>
/// The chat commands have their own limit (Game:Chat:CommandsPerWindow, 50 in 5 s): the client's bursts pass, a
/// flood is dropped silently and, if it goes on, closes the connection on the abuse counter; GMs have no limit and
/// the chat lines keep their own counter
/// </summary>
public class CommandFloodTests
{
    private static readonly ChatOptions Defaults = new();

    [Fact]
    public void Default_Is50In5Seconds()
    {
        Defaults.CommandsPerWindow.Should().Be(50);
        Defaults.WindowSeconds.Should().Be(5);
    }

    /// <summary>
    /// A player spending 30 status points with a click every 100 ms, then opening the cube (its info in pages of 7
    /// results, all at once), then pressing a skill "+" 5 times
    /// </summary>
    [Fact]
    public void TheClientsBursts_AllPass()
    {
        using var world = new TickWorld(mobs: 0, players: 1);
        var player = world.Players[0];

        for (var i = 0; i < 30; i++)
        {
            player.AllowCommand().Should().BeTrue($"/stat_val {i + 1}");
            world.Tick(100);
        }

        for (var i = 0; i < 10; i++) player.AllowCommand().Should().BeTrue($"/cube r_info page {i + 1}");
        for (var i = 0; i < 5; i++) player.AllowCommand().Should().BeTrue($"/skillup {i + 1}");
        world.Connections[0].Closed.Should().BeFalse();
    }

    [Fact]
    public void AFlood_IsCut_AndOneThatGoesOn_ClosesTheConnection()
    {
        using var world = new TickWorld(mobs: 0, players: 1);
        var player = world.Players[0];
        var connection = world.Connections[0];

        Enumerable.Range(0, 100).Count(_ => player.AllowCommand()).Should().Be(Defaults.CommandsPerWindow);
        connection.Closed.Should().BeFalse("a short flood is only dropped");

        for (var i = 0; i < Defaults.DroppedMessagesToKick; i++) player.AllowCommand();
        connection.Closed.Should().BeTrue();
    }

    [Fact]
    public void ANewWindow_StartsAgain()
    {
        using var world = new TickWorld(mobs: 0, players: 1);
        var player = world.Players[0];

        for (var i = 0; i < Defaults.CommandsPerWindow + 5; i++) player.AllowCommand();
        world.Tick(Defaults.WindowSeconds * 1000);

        player.AllowCommand().Should().BeTrue();
    }

    [Fact]
    public void AGm_HasNoLimit()
    {
        using var world = new TickWorld(mobs: 0, players: 1);
        var player = world.Players[0];
        player.Groups.Add(Guid.NewGuid());

        Enumerable.Range(0, 500).All(_ => player.AllowCommand()).Should().BeTrue();
    }

    [Fact]
    public void ACommandFlood_DoesNotTouchTheChat_NorTheChatTheCommands()
    {
        using var world = new TickWorld(mobs: 0, players: 1);
        var player = world.Players[0];

        for (var i = 0; i < Defaults.CommandsPerWindow + 10; i++) player.AllowCommand();
        for (var i = 1; i < Defaults.FloodLinesPerWindow; i++) player.AllowChat().Should().BeTrue($"line {i}");

        using var other = new TickWorld(mobs: 0, players: 1);
        for (var i = 1; i < Defaults.FloodLinesPerWindow; i++) other.Players[0].AllowChat();
        Enumerable.Range(0, Defaults.CommandsPerWindow).All(_ => other.Players[0].AllowCommand()).Should().BeTrue();
    }

    [Fact]
    public void Zero_IsNoLimit()
    {
        using var world = new TickWorld(mobs: 0, players: 1,
            settings: new Dictionary<string, string?> { ["Game:Chat:CommandsPerWindow"] = "0" });

        Enumerable.Range(0, 500).All(_ => world.Players[0].AllowCommand()).Should().BeTrue();
    }

    /// <summary>Rule 5: the check runs on every command, passed or dropped</summary>
    [Fact]
    public void Check_AllocatesNothing()
    {
        using var world = new TickWorld(mobs: 0, players: 1);
        var player = world.Players[0];
        for (var i = 0; i < Defaults.CommandsPerWindow + 10; i++) player.AllowCommand(); // both paths JIT-ed

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 20; i++) player.AllowCommand();
        (GC.GetAllocatedBytesForCurrentThread() - before).Should().Be(0);
    }
}
