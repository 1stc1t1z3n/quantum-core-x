using AwesomeAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using QuantumCore.API;
using QuantumCore.API.Packets;
using QuantumCore.Game.Extensions;
using QuantumCore.Game.PacketHandlers.Game;
using QuantumCore.Tests;

namespace Game.Tests;

/// <summary>
/// S2-10 (SEC-38 of docs/qa/matriz-seguranca-e2e.md), as the original: the 10th chat line in 5 s closes the
/// connection (CHAT_HACK); in the Drop mode the lines past it are only dropped and a flood that goes on closes it on
/// the abuse counter; a shout needs level 15 and waits 15 s after the last; whispers have their own counter, the
/// original's PMCounter: the 5th in a burst (each less than 1 s after the one before) closes the connection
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
        Defaults.WhispersPerBurst.Should().Be(4);
        Defaults.WhisperBurstSeconds.Should().Be(1);
        Defaults.WhisperFloodAction.Should().Be(ChatFloodAction.Disconnect);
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

    private static readonly Dictionary<string, string?> WhisperDropMode =
        new() { ["Game:Chat:WhisperFloodAction"] = "Drop" };

    /// <summary>Player 0 whispers to <paramref name="to"/> through the handler, as the client</summary>
    private static Task WhisperAsync(TickWorld world, string to = "1") =>
        new WhisperHandler(NullLogger<WhisperHandler>.Instance, world.Get<IItemManager>()).ExecuteAsync(
            new GamePacketContext<WhisperIncoming>(new WhisperIncoming { NameTo = to, Message = "olá" },
                world.Connections[0]), TestContext.Current.CancellationToken);

    /// <summary>The whispers that reached player 1</summary>
    private static int Received(TickWorld world) => world.Connections[1].Log!.Count(t => t == typeof(WhisperOutcoming));

    [Fact]
    public async Task FifthWhisperInABurst_ClosesTheConnectionAsync()
    {
        using var world = new TickWorld(mobs: 0, players: 2);
        world.Connections[1].Log = [];

        for (var i = 0; i < Defaults.WhispersPerBurst; i++) await WhisperAsync(world);
        world.Connections[0].Closed.Should().BeFalse();

        await WhisperAsync(world);
        world.Connections[0].Closed.Should().BeTrue("at once, as the original's PHASE_CLOSE");
        await WhisperAsync(world);
        Received(world).Should().Be(Defaults.WhispersPerBurst);
    }

    /// <summary>As the original, the burst goes on while each whisper comes less than 1 s after the one before</summary>
    [Theory]
    [InlineData(999, true)]
    [InlineData(1000, false)]
    public async Task Burst_EndsAfterAGapOf1SecondAsync(int gapMs, bool closed)
    {
        using var world = new TickWorld(mobs: 0, players: 2);

        for (var i = 0; i < 20 && !world.Connections[0].Closed; i++)
        {
            await WhisperAsync(world);
            world.Tick(gapMs);
        }

        world.Connections[0].Closed.Should().Be(closed);
    }

    [Fact]
    public async Task WhispersToOneself_DoNotCountAsync()
    {
        using var world = new TickWorld(mobs: 0, players: 2);
        world.Connections[1].Log = [];

        for (var i = 0; i < 10; i++) await WhisperAsync(world, to: "0");
        for (var i = 0; i < Defaults.WhispersPerBurst; i++) await WhisperAsync(world);

        world.Connections[0].Closed.Should().BeFalse();
        Received(world).Should().Be(Defaults.WhispersPerBurst);
    }

    [Fact]
    public async Task WhispersToANameNotOnline_CountAsync()
    {
        using var world = new TickWorld(mobs: 0, players: 2);

        for (var i = 0; i <= Defaults.WhispersPerBurst; i++) await WhisperAsync(world, to: "ninguém");

        world.Connections[0].Closed.Should().BeTrue();
    }

    [Fact]
    public async Task ChatLinesAndWhispers_DoNotCountOnEachOtherAsync()
    {
        using var world = new TickWorld(mobs: 0, players: 2);
        var player = world.Players[0];

        for (var i = 1; i < Defaults.FloodLinesPerWindow; i++) player.AllowChat();
        for (var i = 0; i < Defaults.WhispersPerBurst; i++) await WhisperAsync(world);
        world.Connections[0].Closed.Should().BeFalse("9 lines and 4 whispers");

        world.Tick(Defaults.WindowSeconds * 1000);
        for (var i = 0; i < Defaults.WhispersPerBurst; i++) await WhisperAsync(world);
        world.Tick(Defaults.WhisperBurstSeconds * 1000);
        for (var i = 1; i < Defaults.FloodLinesPerWindow; i++) player.AllowChat().Should().BeTrue();
        world.Connections[0].Closed.Should().BeFalse();
    }

    [Fact]
    public async Task WhisperDropMode_ThirtyInABurst_FourPass_NotClosedAsync()
    {
        using var world = new TickWorld(mobs: 0, players: 2, settings: WhisperDropMode);
        world.Connections[1].Log = [];

        for (var i = 0; i < 30; i++) await WhisperAsync(world);

        Received(world).Should().Be(Defaults.WhispersPerBurst);
        world.Connections[0].Closed.Should().BeFalse("dropped, not closed");
    }

    /// <summary>#184 review: an invalid whisper limit stops the start</summary>
    [Theory]
    [InlineData("Game:Chat:WhispersPerBurst", "-1")]
    [InlineData("Game:Chat:WhisperBurstSeconds", "0")]
    [InlineData("Game:Chat:WhisperFloodAction", "2")]
    public async Task InvalidWhisperLimit_TheStartFailsAsync(string key, string value)
    {
        var config = new ReloadableConfiguration();
        config.Change(key, value);
        await using var services = new ServiceCollection().AddSingleton<IConfiguration>(config.Root).AddLogging()
            .AddGameOptions().BuildServiceProvider();

        var start = async () => await services.GetRequiredService<IAsyncStartupValidator>()
            .ValidateAsync(TestContext.Current.CancellationToken);

        await start.Should().ThrowAsync<OptionsValidationException>().WithMessage("*Game:Chat:WhispersPerBurst*");
    }

    /// <summary>Rule 5: the check runs on every whisper, passed or dropped</summary>
    [Fact]
    public void WhisperCheck_AllocatesNothing()
    {
        using var world = new TickWorld(mobs: 0, players: 1, settings: WhisperDropMode);
        var player = world.Players[0];

        long Round()
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < 6; i++)
            {
                if (player.AllowWhisper()) player.Whispered();
            }

            return GC.GetAllocatedBytesForCurrentThread() - before;
        }

        Round(); // JIT
        Round().Should().Be(0);
        world.Connections[0].Closed.Should().BeFalse();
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
