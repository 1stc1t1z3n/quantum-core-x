using AwesomeAssertions;
using QuantumCore;
using QuantumCore.API;
using QuantumCore.API.Game.Types;
using QuantumCore.API.Game.Types.Entities;
using QuantumCore.API.Game.Types.Items;
using QuantumCore.API.Packets;
using QuantumCore.Auth.Packets;
using QuantumCore.Core.Packets;
using QuantumCore.Game.Extensions;
using QuantumCore.Game.World.Entities;
using QuantumCore.HeadlessClient;
using Xunit;
using Client = QuantumCore.HeadlessClient.HeadlessClient;

namespace E2E;

/// <summary>
/// SEC-10 (S2-09) and SEC-38 (S2-10) of docs/qa/matriz-seguranca-e2e.md, against a whole server with the limits on
/// (<see cref="TestServer"/> turns them off for the other tests: every bot is on 127.0.0.1 and syncs by chat)
/// </summary>
public sealed class FloodLimitTests
{
    private const string Wrong = "errada-e2e-123";

    /// <summary>
    /// SEC-10: a wrong password and then the right one logs in; a bot that keeps one connection is closed at the
    /// third failure, and the IP's tenth locks its logins, the right password too; the password is never logged
    /// </summary>
    [Fact]
    public async Task WrongPasswords_CloseTheConnection_ThenLockTheIpAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var limits = new HostingOptions();
        await using var server = new TestServer
        {
            Hosting = (_, opts) => opts.MaxLoginFailuresPerIp = limits.MaxLoginFailuresPerIp,
        };
        await server.InitializeAsync();
        await server.CreateAccountAsync("forca");

        await using (var auth = await AuthAsync(server, ct))
        {
            (await LoginAsync(auth, Wrong, ct)).Should().Be("WRONGPWD");
        }

        await using (var _ = await Client.ConnectAsync(server.Auth, server.Game, "forca", TestServer.Password,
                         cancellationToken: ct))
        {
            // the normal bot: wrong once, then right
        }

        var failures = 1;
        await using (var auth = await AuthAsync(server, ct))
        {
            for (; failures < limits.MaxLoginFailuresPerConnection; failures++)
            {
                (await LoginAsync(auth, Wrong, ct)).Should().Be("WRONGPWD");
            }

            await auth.SendAsync(Request(Wrong), ct);
            failures++;
            var closed = () => auth.WaitForAsync<object>(_ => false, Client.DefaultTimeout, ct);
            await closed.Should().ThrowAsync<IOException>("the third failure on one connection closes it");
        }

        for (; failures < limits.MaxLoginFailuresPerIp; failures++)
        {
            await using var auth = await AuthAsync(server, ct);
            (await LoginAsync(auth, Wrong, ct)).Should().Be("WRONGPWD", $"failure {failures + 1}");
        }

        await using (var auth = await AuthAsync(server, ct))
        {
            (await LoginAsync(auth, TestServer.Password, ct)).Should().Be("BLOCK", "the IP is locked");
        }

        server.Logs.Should().Contain(m => m.Contains("Logins from 127.0.0.1 refused"));
        server.Logs.Should().NotContain(m => m.Contains(Wrong) || m.Contains(TestServer.Password));
    }

    /// <summary>
    /// SEC-38, as the original: the 10th line in 5 s closes the connection (CHAT_HACK), after 9 went out
    /// </summary>
    [Fact]
    public async Task ChatFlood_TheTenthLineIn5Seconds_ClosesTheConnectionAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var chat = new ChatOptions();
        await using var server = new TestServer
        {
            GameSettings = opts => opts.Chat.FloodLinesPerWindow = chat.FloodLinesPerWindow,
        };
        await server.InitializeAsync();
        var (bot, _) = await server.EnterGameAsync("inundar", "Inunda", ct);
        await using var __ = bot;
        var (listener, _) = await server.EnterGameAsync("ouvir", "Ouvinte", ct);
        await using var ___ = listener;

        for (var i = 1; i <= 30; i++) await bot.ChatAsync($"linha {i}", ct);

        var closed = () => bot.WaitForAsync<object>(_ => false, Client.DefaultTimeout, ct);
        await closed.Should().ThrowAsync<IOException>();
        await listener.SyncAsync(ct); // its own line, after the 9 it was sent
        Received(listener, ChatMessageType.NORMAL, "Inunda: linha ").Should().Be(chat.FloodLinesPerWindow - 1,
            "the player next to the flooder sees the 9 that went out");
        server.Logs.Should().Contain(m => m.Contains("Closing the connection of Inunda: chat flood"));
    }

    /// <summary>
    /// SEC-38, as the original: the commands do not count (30 <c>/stat st</c> all spend a point); a shout needs level
    /// 15, with the original's message, and of 5 in a row only the first goes out
    /// </summary>
    [Fact]
    public async Task Commands_DoNotCount_AndAShoutNeedsLevel15_ThenWaits15SecondsAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var chat = new ChatOptions();
        await using var server = new TestServer
        {
            GameSettings = opts => opts.Chat.FloodLinesPerWindow = chat.FloodLinesPerWindow,
        };
        await server.InitializeAsync();
        var (bot, _) = await server.EnterGameAsync("gritar", "Grita", ct);
        await using var __ = bot;
        var player = server.Player("Grita");

        player.AddPoint(EPoint.STATUS_POINTS, 30);
        for (var i = 0; i < 30; i++) await bot.ChatAsync("/stat st", ct);
        await bot.SyncAsync(ct);
        player.GetPoint(EPoint.STATUS_POINTS).Should().Be(0u, "every command ran");

        await ShoutAsync(bot, ct);
        await bot.WaitForAsync<ChatOutcoming>(m => m.MessageType == ChatMessageType.INFO &&
                                                   m.Message == "Precisas de ser nível 15 para poderes usar o Chamar.",
            Client.DefaultTimeout, ct);

        player.Player.Level = 15;
        for (var i = 0; i < 5; i++) await ShoutAsync(bot, ct);
        await bot.SyncAsync(ct);
        Received(bot, ChatMessageType.SHOUT, "Grita: grito").Should().Be(1, "the next waits 15 s");
        server.Logs.Should().NotContain(m => m.Contains("chat flood"), "2 syncs and 6 shouts: 8 lines");
    }

    /// <summary>
    /// SEC-38, as the original's PMCounter: whispers have their own counter, so 8 lines and 4 whispers close nothing;
    /// the 5th whisper in a burst closes the connection at once
    /// </summary>
    [Fact]
    public async Task WhisperFlood_HasItsOwnCounter_AndTheFifthInABurstClosesTheConnectionAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var chat = new ChatOptions();
        await using var server = new TestServer
        {
            GameSettings = opts =>
            {
                opts.Chat.FloodLinesPerWindow = chat.FloodLinesPerWindow;
                opts.Chat.WhispersPerBurst = chat.WhispersPerBurst;
            },
        };
        await server.InitializeAsync();
        var (bot, _) = await server.EnterGameAsync("murmurar", "Murmura", ct);
        await using var __ = bot;
        var (listener, _) = await server.EnterGameAsync("escutar", "Escuta", ct);
        await using var ___ = listener;
        var whisper = new WhisperIncoming { NameTo = "Escuta", Message = "psst" };

        for (var i = 0; i < chat.FloodLinesPerWindow - 2; i++) await bot.ChatAsync($"linha {i}", ct);
        for (var i = 0; i < chat.WhispersPerBurst; i++) await bot.SendAsync(whisper, ct);
        await bot.SyncAsync(ct); // the 9th line: open, the whispers did not count on the lines
        await listener.SyncAsync(ct);
        Whispers(listener).Should().Be(chat.WhispersPerBurst);

        for (var i = 0; i < 30; i++) await bot.SendAsync(whisper, ct);

        var closed = () => bot.WaitForAsync<object>(_ => false, Client.DefaultTimeout, ct);
        await closed.Should().ThrowAsync<IOException>();
        await listener.SyncAsync(ct);
        // the sync's round trip may end the first burst: 4 more then
        Whispers(listener).Should().BeLessThanOrEqualTo(2 * chat.WhispersPerBurst);
        server.Logs.Should().Contain(m => m.Contains("Closing the connection of Murmura: whisper flood"));
        server.Logs.Should().NotContain(m => m.Contains("chat flood"));
    }

    /// <summary>
    /// The original's chat block (AFFECT_BLOCK_CHAT): no line, shout or whisper goes out, each refused with the
    /// original's message; the blocked whispers do not count on the PMCounter
    /// </summary>
    [Fact]
    public async Task ChatBlock_RefusesLinesShoutsAndWhispers_WithTheOriginalsMessagesAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = new TestServer
        {
            GameSettings = opts => opts.Chat.WhispersPerBurst = new ChatOptions().WhispersPerBurst,
        };
        await server.InitializeAsync();
        var (bot, _) = await server.EnterGameAsync("calar", "Calado", ct);
        await using var __ = bot;
        var (listener, _) = await server.EnterGameAsync("ouvir2", "Ouve", ct);
        await using var ___ = listener;
        var player = (PlayerEntity)server.Player("Calado");
        player.Player.Level = 15;
        await server.OnTheTickAsync(() => player.AddAffect(PlayerEntity.AFFECT_BLOCK_CHAT, EApplyType.NONE, 0, 0,
            600, 0, evenIfZero: true));
        var whisper = new WhisperIncoming { NameTo = "Ouve", Message = "psst" };

        // 600 s: "Faltam 10 minutos e 0 segundos" or a second less, as the original's SendBlockChatInfo
        Task TimeLeftAsync() => bot.WaitForAsync<ChatOutcoming>(m => m.MessageType == ChatMessageType.INFO &&
            (m.Message.StartsWith("Faltam 10 minutos e 0 ", StringComparison.Ordinal) ||
             m.Message.StartsWith("Faltam 9 minutos e 59 ", StringComparison.Ordinal)) &&
            m.Message.EndsWith("segundos para o teu bloqueio de chat passar.", StringComparison.Ordinal),
            Client.DefaultTimeout, ct);

        await bot.ChatAsync("olá", ct);
        await TimeLeftAsync();
        await ShoutAsync(bot, ct);
        await TimeLeftAsync();
        for (var i = 0; i < 10; i++) await bot.SendAsync(whisper, ct);
        for (var i = 0; i < 10; i++)
        {
            await bot.WaitForAsync<ChatOutcoming>(m => m.MessageType == ChatMessageType.INFO &&
                                                       m.Message == "O teu Chat está bloqueado.", Client.DefaultTimeout,
                ct);
        }

        await listener.SyncAsync(ct);
        Whispers(listener).Should().Be(0);
        Received(listener, ChatMessageType.NORMAL, "Calado:").Should().Be(0);
        Received(listener, ChatMessageType.SHOUT, "Calado:").Should().Be(0);

        await server.OnTheTickAsync(() => player.RemoveAffects(PlayerEntity.AFFECT_BLOCK_CHAT));
        for (var i = 0; i < new ChatOptions().WhispersPerBurst; i++) await bot.SendAsync(whisper, ct);
        // the blocked ones did not count: the 4 of a burst go out (the bots' sync lines look alike, so no sync here)
        for (var i = 0; i < new ChatOptions().WhispersPerBurst; i++)
        {
            await listener.WaitForAsync<WhisperOutcoming>(w => w.Type == WhisperType.CHAT, Client.DefaultTimeout, ct);
        }

        server.Logs.Should().NotContain(m => m.Contains("whisper flood"));
    }

    private static int Whispers(Client bot) =>
        bot.PacketLog.Count(e => !e.Sent && e.Packet is WhisperOutcoming { Type: WhisperType.CHAT });

    private static Task ShoutAsync(Client bot, CancellationToken ct) =>
        bot.SendAsync(new ChatIncoming { MessageType = ChatMessageType.SHOUT, Message = "grito" }, ct);

    private static int Received(Client bot, ChatMessageType type, string start) =>
        bot.PacketLog.Count(e => !e.Sent && e.Packet is ChatOutcoming c && c.MessageType == type &&
                                 c.Message.StartsWith(start, StringComparison.Ordinal));

    private static async Task<PacketConnection> AuthAsync(TestServer server, CancellationToken ct)
    {
        var auth = await PacketConnection.ConnectAsync("auth", server.Auth,
            Client.GetPacketReader(HostingOptions.MODE_AUTH), (_, _, _) => { }, Client.DefaultTimeout, ct);
        await auth.WaitForAsync<GcPhase>(p => p.Phase == EPhase.AUTH, Client.DefaultTimeout, ct);
        return auth;
    }

    private static LoginRequest Request(string password) =>
        new() { Username = "forca", Password = password, EncryptKey = new uint[4] };

    private static async Task<string?> LoginAsync(PacketConnection auth, string password, CancellationToken ct)
    {
        await auth.SendAsync(Request(password), ct);
        var reply = await auth.WaitForAsync<object>(p => p is LoginSuccess or LoginFailed, Client.DefaultTimeout, ct);
        return (reply as LoginFailed)?.Status;
    }
}
