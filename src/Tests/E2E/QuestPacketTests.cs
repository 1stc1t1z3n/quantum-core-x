using QuantumCore.API.Game.Types;
using QuantumCore.API.Packets;
using QuantumCore.API.Packets.Quest;
using QuantumCore.HeadlessClient;
using Xunit;

namespace E2E;

/// <summary>
/// Quest packets a normal client sends must not close the connection: a click on a quest letter (CG 66, still
/// ignored) and an answer to a dialog that is not open (stale or forged).
/// </summary>
public sealed class QuestPacketTests(TestServer server) : IClassFixture<TestServer>
{
    [Fact]
    public async Task QuestLetterClickAndStrayAnswers_KeepTheConnectionAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (bot, _) = await server.EnterGameAsync("carta", "Carta", ct);
        await using var _ = bot;

        await bot.SendAsync(new ScriptButton { Index = 0x80000001 }, ct); // letter info
        await bot.SendAsync(new ScriptButton { Index = 1 }, ct); // letter click
        await bot.SendAsync(new QuestAnswer { Answer = 7 }, ct);
        await bot.SendAsync(new QuestAnswer { Answer = 254 }, ct);

        // unknown command: answered on the same connection only if it is still open
        await bot.SendAsync(new ChatIncoming { MessageType = ChatMessageType.NORMAL, Message = "/depois" }, ct);
        await bot.WaitForAsync<ChatOutcoming>(m => m.Message.Contains("depois"), HeadlessClient.DefaultTimeout, ct);
    }
}
