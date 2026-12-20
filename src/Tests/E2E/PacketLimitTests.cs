using AwesomeAssertions;
using QuantumCore;
using QuantumCore.API.Packets;
using QuantumCore.Game.World.Entities;
using QuantumCore.HeadlessClient;
using QuantumCore.Networking;
using Xunit;

namespace E2E;

/// <summary>A server with the default packet limits of S2-35 (the other E2E servers have limits no test reaches)</summary>
public sealed class PacketLimitServer : IAsyncLifetime
{
    public TestServer Server { get; } = new() { Hosting = (_, opts) => opts.PacketLimits = new PacketLimitOptions() };

    public ValueTask InitializeAsync() => Server.InitializeAsync();

    public ValueTask DisposeAsync() => Server.DisposeAsync();
}

/// <summary>
/// S2-35: packets per second per connection, by header and overall, with the default limits. A player fighting and
/// walking is never cut; a burst is dropped and, kept up, closes the connection.
/// </summary>
public sealed class PacketLimitTests(PacketLimitServer fixture) : IClassFixture<PacketLimitServer>
{
    private readonly TestServer _server = fixture.Server;

    [Fact]
    public async Task FightingAndWalking_IsNeverCutAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (bot, _) = await _server.EnterGameAsync("lutador", "Lutador", ct);
        await using var _ = bot;
        var player = (PlayerEntity)_server.Player("Lutador");
        var (x, y) = (player.PositionX, player.PositionY);

        // more than a player sends: a step every 100 ms (the client sends one a click or a turn) between hits at
        // the headless pace (400 ms), for 6 s. Each hit waits for its DamageInfo: a dropped one would time out.
        MonsterEntity? dog = null;
        var hits = 0;
        var started = DateTime.UtcNow;
        for (var step = 0; DateTime.UtcNow - started < TimeSpan.FromSeconds(6); step++)
        {
            await bot.MoveToAsync(x + (step % 2 == 0 ? 30 : 0), y, ct);
            await Task.Delay(100, ct);
            if (step % 4 != 3) continue;

            if (dog is null || dog.Dead) dog = await SpawnDogAsync(bot, player, ct);
            (await bot.AttackAsync(dog.Vid, ct)).Vid.Should().Be(dog.Vid);
            hits++;
        }

        await bot.SyncAsync(ct);
        hits.Should().BeGreaterThan(5);
        var connection = player.Connection.Id.ToString();
        _server.Logs.Should().NotContain(l => l.Contains(connection) || l.Contains("Closing the connection of Lutador"),
            "nothing of Lutador dropped");

        // the measure behind the defaults: the most packets of a header in any second
        var peaks = bot.PacketLog.Where(e => e.Sent && e.Connection == "game")
            .GroupBy(e => e.Packet.GetType().Name)
            .Select(g => (g.Key, Peak: PeakPerSecond(g.Select(e => e.Time).ToList())))
            .OrderByDescending(p => p.Peak);
        foreach (var (name, peak) in peaks)
        {
            TestContext.Current.TestOutputHelper?.WriteLine($"{name}: {peak} a second at most");
        }
    }

    [Fact]
    public async Task ABurstOfChat_IsCutAndClosesTheConnection_AndTheNeighbourIsNotCutAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (neighbour, _) = await _server.EnterGameAsync("vizinho", "Vizinho", ct);
        await using var _ = neighbour;
        var (flooder, _) = await _server.EnterGameAsync("rajada", "Rajada", ct);
        await using var __ = flooder;

        // 200 lines back to back: over the 50 a second of the chat header. The dropped ones count as abuse, and
        // 50 of them close the connection
        const int lines = 200;
        try
        {
            for (var i = 0; i < lines; i++) await flooder.ChatAsync($"rajada {i}", ct);
        }
        catch (IOException)
        {
            // closed while still sending
        }

        await TestServer.WaitUntilAsync(
            () => Task.FromResult(_server.Logs.Any(l =>
                l.Contains("Closing the connection of Rajada: packets over the limit too often"))),
            "the server closed the connection of Rajada", ct);
        _server.Logs.Should().Contain(l => l.Contains("Dropping packets of connection"));
        var echoes = flooder.PacketLog.Count(e =>
            !e.Sent && e.Packet is ChatOutcoming m && m.Message.Contains(": rajada ", StringComparison.Ordinal));
        echoes.Should().BeLessThan(lines, "the lines over the limit were not handled");
        var wait = () => flooder.WaitForAsync<ChatOutcoming>(_ => false, HeadlessClient.DefaultTimeout, ct);
        await wait.Should().ThrowAsync<IOException>();

        // the limits are per connection: the neighbour, in the same place, still plays
        await neighbour.SyncAsync(ct);
        _server.Logs.Should().NotContain(l => l.Contains("Closing the connection of Vizinho"));
    }

    [Fact]
    public async Task AFloodBeforeTheGame_OverTheCloseLimit_ClosesTheConnectionAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        await _server.CreateAccountAsync("inundar");
        var bot = await HeadlessClient.ConnectAsync(_server.Auth, _server.Game, "inundar", TestServer.Password,
            cancellationToken: ct);
        await using var _ = bot;

        // character screen: no character chosen and so no abuse counter, only the limit that closes (1000 a
        // second, the Pongs over 30 a second dropped and counted in it)
        var closed = false;
        for (var i = 0; i < 50_000 && !closed; i++)
        {
            try
            {
                await bot.SendAsync(new Pong(), ct);
            }
            catch (IOException)
            {
                closed = true;
            }

            if (i % 2000 == 1999)
            {
                closed |= _server.Logs.Any(l => l.Contains("over 1000 packets a second"));
            }
        }

        await TestServer.WaitUntilAsync(
            () => Task.FromResult(_server.Logs.Any(l => l.Contains("over 1000 packets a second"))),
            "the server closed the flooding connection", ct);
        var wait = () => bot.WaitForAsync<Ping>(_ => false, HeadlessClient.DefaultTimeout, ct);
        await wait.Should().ThrowAsync<IOException>();
    }

    [Fact]
    public async Task SkippedPackets_OverTheCloseLimit_CloseTheConnectionAsync()
    {
        // SEC-04 skips the original's packets we do not define by size: they still count in the limits, or a
        // client could send them without end (before S1-49 the first one closed the connection)
        var ct = TestContext.Current.CancellationToken;
        var (bot, _) = await _server.EnterGameAsync("saltar", "Saltar", ct);
        await using var _ = bot;
        const byte close = 0xD9; // private shop search close: 2 bytes
        var burst = new byte[2000 * OriginalClientPackets.Sizes[close]];
        for (var i = 0; i < burst.Length; i += OriginalClientPackets.Sizes[close]) burst[i] = close;
        // other tests of this server log the close limit too: only a new line counts
        var closesBefore = _server.Logs.Count(l => l.Contains("over 1000 packets a second"));

        for (var i = 0; i < 50; i++) // the first burst is over the limit: the rest are written until the close
        {
            try
            {
                await bot.SendRawAsync(burst, ct);
            }
            catch (IOException)
            {
                break;
            }
        }

        var wait = () => bot.WaitForAsync<Ping>(_ => false, HeadlessClient.DefaultTimeout, ct);
        await wait.Should().ThrowAsync<IOException>();
        // closed by the limits, whichever comes first: the 1000 a second on the read loop, or the dropped ones (over
        // the header's limit) as abuse on the tick. Both are logged after the socket closes: polled
        await TestServer.WaitUntilAsync(() => Task.FromResult(
                _server.Logs.Count(l => l.Contains("over 1000 packets a second")) > closesBefore ||
                _server.Logs.Any(l => l.Contains("Closing the connection of Saltar: packets over the limit too often"))),
            "the limits closed the connection", ct);
    }

    private async Task<MonsterEntity> SpawnDogAsync(HeadlessClient bot, PlayerEntity player, CancellationToken ct)
    {
        var dog = _server.SpawnMonster(TestServer.WildDog, player.PositionX + 100, player.PositionY);
        await bot.WaitForAsync<SpawnCharacter>(s => s.Vid == dog.Vid, HeadlessClient.DefaultTimeout, ct);
        return dog;
    }

    private static int PeakPerSecond(List<TimeSpan> times)
    {
        var peak = 0;
        for (int start = 0, end = 0; end < times.Count; end++)
        {
            while (times[end] - times[start] >= TimeSpan.FromSeconds(1)) start++;
            peak = Math.Max(peak, end - start + 1);
        }

        return peak;
    }
}
