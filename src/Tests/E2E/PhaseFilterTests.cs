using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using QuantumCore.API.Game.Types;
using QuantumCore.API.Game.Types.Players;
using QuantumCore.API.Game.World;
using QuantumCore.API.Packets;
using QuantumCore.API.Packets.Skills;
using QuantumCore.Core.Packets;
using QuantumCore.HeadlessClient;
using Xunit;

namespace E2E;

/// <summary>
/// S1-15: the dispatcher only hands a packet to its handler in the phase it belongs to (SEC-15 of
/// docs/qa/matriz-seguranca-e2e.md). After login, a packet of another phase is dropped and the connection stays.
/// </summary>
public sealed class PhaseFilterTests(TestServer server) : IClassFixture<TestServer>
{
    [Fact]
    public async Task GamePacketBeforeEnterGame_IsIgnoredAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        await server.CreateAccountAsync("carregar");
        await using var bot = await HeadlessClient.ConnectAsync(server.Auth, server.Game, "carregar",
            TestServer.Password, cancellationToken: ct);
        await TestServer.CharacterLoadLock.WaitAsync(ct);
        try
        {
            await bot.CreateOrSelectCharacterAsync("Carregar", EPlayerClassGendered.SURA_MALE, ct);

            // LOADING: the player exists but has not entered the game; a command would answer with chat info
            await bot.SendAsync(Command("antes"), ct);
            await bot.EnterGameAsync(ct);
        }
        finally
        {
            TestServer.CharacterLoadLock.Release();
        }

        await bot.WaitForAsync<SkillLevels>(null, HeadlessClient.DefaultTimeout, ct);
        await BarrierAsync(bot, "depois");

        Received(bot).OfType<ChatOutcoming>().Should().NotContain(m => m.Message.Contains("antes"));
    }

    [Fact]
    public async Task Sec15_LoginPacketsRepeatedInGame_AreIgnoredAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (bot, character) = await server.EnterNewCharacterAsync("repetir", "Repetir", ct);
        await using var _ = bot;
        var before = bot.PacketLog.Count;

        await bot.SendAsync(new TokenLogin { Username = "repetir", Key = 1 }, ct);
        await bot.SendAsync(new SelectCharacter { Slot = 0 }, ct);
        await bot.SendAsync(new EnterGame(), ct);
        await BarrierAsync(bot, "barreira");

        var after = Received(bot).Skip(Received(bot, before).Count()).ToArray();
        after.OfType<GcPhase>().Should().BeEmpty();
        after.OfType<Characters>().Should().BeEmpty();
        var players = server.Services.GetRequiredService<IWorld>().GetPlayers()
            .Where(p => p.Player.Id == character.Id).ToArray();
        players.Should().ContainSingle().Which.Connection.Phase.Should().Be(EPhase.GAME);
    }

    private static ChatIncoming Command(string name) =>
        new() { MessageType = ChatMessageType.NORMAL, Message = "/" + name };

    /// <summary>Unknown command: the server answers on the same connection after the packets sent before it</summary>
    private static async Task BarrierAsync(HeadlessClient bot, string name)
    {
        await bot.SendAsync(Command(name), TestContext.Current.CancellationToken);
        await bot.WaitForAsync<ChatOutcoming>(m => m.Message.Contains(name), HeadlessClient.DefaultTimeout,
            TestContext.Current.CancellationToken);
    }

    private static IEnumerable<object> Received(HeadlessClient bot, int take = int.MaxValue) =>
        bot.PacketLog.Take(take).Where(e => !e.Sent && e.Connection == "game").Select(e => e.Packet);
}
