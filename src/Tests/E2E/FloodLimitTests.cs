using AwesomeAssertions;
using QuantumCore;
using QuantumCore.API.Game.Types;
using QuantumCore.API.Game.Types.Entities;
using QuantumCore.API.Packets;
using QuantumCore.Auth.Packets;
using QuantumCore.Core.Packets;
using QuantumCore.Game.Extensions;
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
    /// SEC-38: 30 lines in under a second, then 30 <c>/stat st</c>: 10 of each pass and the rest is dropped (the
    /// stat points spent show it); of 5 shouts in a row only the first; the connection stays open
    /// </summary>
    [Fact]
    public async Task ChatFlood_PassesTheLimitPerWindow_AndOneShoutIn15SecondsAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var chat = new ChatOptions();
        await using var server = new TestServer
        {
            GameSettings = opts => opts.Chat.MessagesPerWindow = chat.MessagesPerWindow,
        };
        await server.InitializeAsync();
        var (bot, _) = await server.EnterGameAsync("inundar", "Inunda", ct);
        await using var __ = bot;
        var window = TimeSpan.FromSeconds(chat.WindowSeconds) + TimeSpan.FromMilliseconds(300);

        for (var i = 1; i <= 30; i++) await bot.ChatAsync($"linha {i}", ct);
        await Task.Delay(window, ct);
        await bot.SyncAsync(ct);
        Received(bot, ChatMessageType.NORMAL, "Inunda: linha ").Should().Be(chat.MessagesPerWindow);

        var player = server.Player("Inunda");
        player.AddPoint(EPoint.STATUS_POINTS, 30);
        await Task.Delay(window, ct);
        for (var i = 0; i < 30; i++) await bot.ChatAsync("/stat st", ct);
        await Task.Delay(window, ct);
        await bot.SyncAsync(ct);
        player.GetPoint(EPoint.STATUS_POINTS).Should().Be(30u - (uint)chat.MessagesPerWindow, "the commands count too");

        await Task.Delay(window, ct);
        for (var i = 0; i < 5; i++)
        {
            await bot.SendAsync(new ChatIncoming { MessageType = ChatMessageType.SHOUT, Message = "grito" }, ct);
        }

        await bot.SyncAsync(ct);
        Received(bot, ChatMessageType.SHOUT, "Inunda: grito").Should().Be(1, "the next waits 15 s");
        server.Logs.Should().NotContain(m => m.Contains("chat flood"), "dropped, not closed");
    }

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
