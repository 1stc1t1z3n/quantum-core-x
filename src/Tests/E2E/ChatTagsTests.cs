using AwesomeAssertions;
using QuantumCore.API;
using QuantumCore.API.Game.Types;
using QuantumCore.API.Packets;
using QuantumCore.Game.Persistence.Entities;
using QuantumCore.HeadlessClient;
using Xunit;

namespace E2E;

/// <summary>
/// The original's ProcessTextTag in the chat and the whispers, GMs too: colour without an item link is refused,
/// each link uses up a prism (Vidro da Perspicácia), refused without enough of them.
/// </summary>
public sealed class ChatTagsTests(TestServer server) : IClassFixture<TestServer>
{
    private const string Needed = "Precisas de Vidro da Perspicácia.";
    private const string Link = "|cfff1e6c0|Hitem:10:0:0:0:0|h[Espada]|h|r";

    [Fact]
    public async Task ColourWithoutLink_IsRefused_TwoLinksUseUpTwoPrismsAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (bot, _) = await server.EnterGameAsync("prisma1", "Prisma", ct);
        await using var _ = bot;
        var player = server.Player("Prisma");

        await bot.ChatAsync("|cFFFF0000vermelho|r", ct);
        await bot.WaitForAsync<ChatOutcoming>(m => m.MessageType == ChatMessageType.INFO && m.Message == Needed,
            HeadlessClient.DefaultTimeout, ct);
        await bot.ChatAsync(Link, ct);
        await bot.WaitForAsync<ChatOutcoming>(m => m.MessageType == ChatMessageType.INFO && m.Message == Needed,
            HeadlessClient.DefaultTimeout, ct);

        var prisms = await server.GiveItemAsync(player, TestServer.Prism, i => i.Count = 3);
        await bot.ChatAsync(Link + " e " + Link, ct);

        await bot.WaitForAsync<ChatOutcoming>(m => m.MessageType == ChatMessageType.NORMAL &&
                                                   m.Message == "Prisma: " + Link + " e " + Link,
            HeadlessClient.DefaultTimeout, ct);
        prisms.Count.Should().Be(1);
    }

    [Fact]
    public async Task Gm_IsNotExempt_AndAWhisperWithoutPrismIsAnErrorAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (gm, _) = await server.EnterGameAsync("prisma2", "PrismaGm", ct);
        await using var _ = gm;
        var (to, _) = await server.EnterGameAsync("prisma3", "Destino", ct);
        await using var __ = to;
        server.Player("PrismaGm").Groups.Add(PermGroup.OperatorGroup);

        await gm.ChatAsync("|cFFFF0000vermelho|r", ct);
        await gm.WaitForAsync<ChatOutcoming>(m => m.MessageType == ChatMessageType.INFO && m.Message == Needed,
            HeadlessClient.DefaultTimeout, ct);
        await gm.SendAsync(new WhisperIncoming { NameTo = "Destino", Message = Link }, ct);

        var error = await gm.WaitForAsync<WhisperOutcoming>(w => w.Type == WhisperType.ERROR,
            HeadlessClient.DefaultTimeout, ct);
        error.NameFrom.Should().Be("Destino");
        error.Message.Should().Be(Needed);
    }
}
