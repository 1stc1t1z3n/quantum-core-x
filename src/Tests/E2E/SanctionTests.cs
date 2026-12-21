using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using QuantumCore;
using QuantumCore.API;
using QuantumCore.API.Game.Types;
using QuantumCore.Auth.Packets;
using QuantumCore.Auth.Persistence;
using QuantumCore.Core.Networking;
using QuantumCore.Core.Packets;
using QuantumCore.HeadlessClient;
using Xunit;
using Client = QuantumCore.HeadlessClient.HeadlessClient;

namespace E2E;

/// <summary>S2-50: a suspension given while the player is in the game closes the session, and the account does not come back in</summary>
public sealed class SanctionTests
{
    [Fact]
    public async Task ASuspensionInTheGame_ClosesTheSession_AndTheAccountDoesNotLogInAgainAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = new TestServer();
        await server.InitializeAsync();
        var (bot, character) = await server.EnterGameAsync("suspenso", "Suspenso", ct);
        await using var _ = bot;
        var connection = (Connection)server.Player("Suspenso").Connection;

        Guid accountId;
        using (var scope = server.Services.CreateScope())
        {
            accountId = (await scope.ServiceProvider.GetRequiredService<IAccountManager>().FindByNameAsync("suspenso"))!.Id;
            await scope.ServiceProvider.GetRequiredService<ISanctionService>()
                .ApplyAsync(accountId, SanctionKind.SUSPEND, "teste", "GM", token: ct);
        }

        await connection.Closing.WaitAsync(TestServer.ConditionTimeout, ct);
        character.Id.Should().BeGreaterThan(0u);
        await TestServer.WaitUntilAsync(
            async () => await server.Services.GetRequiredService<ICacheManager>().Shared.ExistsAsync($"account:token:{accountId}") == 0,
            "the session ended", ct);

        await using var auth = await PacketConnection.ConnectAsync("auth", server.Auth,
            Client.GetPacketReader(HostingOptions.MODE_AUTH), (_, _, _) => { }, Client.DefaultTimeout, ct);
        await auth.WaitForAsync<GcPhase>(p => p.Phase == EPhase.AUTH, Client.DefaultTimeout, ct);
        await auth.SendAsync(new LoginRequest { Username = "suspenso", Password = TestServer.Password, EncryptKey = new uint[4] }, ct);
        var reply = await auth.WaitForAsync<object>(p => p is LoginSuccess or LoginFailed, Client.DefaultTimeout, ct);

        (reply as LoginFailed)?.Status.Should().Be("BLOCK");
        using var check = server.Services.CreateScope();
        (await check.ServiceProvider.GetRequiredService<AuthDbContext>().AccountSanctions.CountAsync(ct)).Should().Be(1);
    }

    [Fact]
    public async Task AMute_BlocksTheChat_AndLiftingItGivesTheChatBackAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = new TestServer();
        await server.InitializeAsync();
        var (bot, _) = await server.EnterGameAsync("calado", "Calado", ct);
        await using var _ = bot;
        using var scope = server.Services.CreateScope();
        var accountId = (await scope.ServiceProvider.GetRequiredService<IAccountManager>().FindByNameAsync("calado"))!.Id;
        var sanctions = scope.ServiceProvider.GetRequiredService<ISanctionService>();
        static int Blocked(Client c) => c.PacketLog.Count(e => !e.Sent && e.Packet is QuantumCore.API.Packets.ChatOutcoming m &&
            m.Message.Contains("Chat", StringComparison.Ordinal) && m.Message.Contains("bloque", StringComparison.Ordinal));

        await bot.SendAsync(new QuantumCore.API.Packets.ChatIncoming { MessageType = ChatMessageType.NORMAL, Message = "ola" }, ct);
        Blocked(bot).Should().Be(0);

        await sanctions.ApplyAsync(accountId, SanctionKind.MUTE, "teste", "GM", token: ct);
        await TestServer.WaitUntilAsync(async () =>
        {
            await bot.SendAsync(new QuantumCore.API.Packets.ChatIncoming { MessageType = ChatMessageType.NORMAL, Message = "ola" }, ct);
            await Task.Delay(100, ct);
            return Blocked(bot) > 0;
        }, "the chat is blocked", ct);

        await sanctions.LiftAllAsync(accountId, "GM", token: ct);
        var before = Blocked(bot);
        await Task.Delay(300, ct); // the message of the lift reaches the entity
        await bot.SendAsync(new QuantumCore.API.Packets.ChatIncoming { MessageType = ChatMessageType.NORMAL, Message = "ola" }, ct);
        await Task.Delay(300, ct);
        Blocked(bot).Should().Be(before, "after the lift the line goes through");
    }
}
