using Microsoft.Extensions.DependencyInjection;
using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Game.World;
using QuantumCore.API.Packets;
using QuantumCore.API.Packets.Quest;
using QuantumCore.Game.Quest;
using QuantumCore.HeadlessClient;
using Xunit;

namespace E2E;

/// <summary>
/// A real dialog: the NPC talks, a [NEXT] page, then a choice, and the bot answers each one. The answers arrive
/// on the same connection that is running the dialog, so the dialog must not hold that connection's packet loop.
/// </summary>
public sealed class QuestDialogTests(TestServer server) : IClassFixture<TestServer>
{
    [Fact]
    public async Task NpcDialog_NextThenChoice_AnsweredByTheBotAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        server.Services.GetRequiredService<IQuestManager>().RegisterQuest(typeof(DialogQuest));
        var (bot, _) = await server.EnterGameAsync("dialogo", "Dialogo", ct);
        await using var _ = bot;
        var player = server.Player("Dialogo");
        var npc = server.SpawnMonster(TestServer.WildDog, player.PositionX + 100, player.PositionY);
        await bot.WaitForAsync<SpawnCharacter>(s => s.Vid == npc.Vid, HeadlessClient.DefaultTimeout, ct);

        await bot.SendAsync(new ClickNpc { Vid = npc.Vid }, ct);
        await bot.WaitForAsync<QuestScript>(s => s.Source.Contains("Bom dia"), HeadlessClient.DefaultTimeout, ct);
        await bot.SendAsync(new QuestAnswer { Answer = 254 }, ct); // [NEXT]
        await bot.WaitForAsync<QuestScript>(s => s.Source.Contains("[QUESTION"), HeadlessClient.DefaultTimeout,
            ct);
        await bot.SendAsync(new QuestAnswer { Answer = 1 }, ct);
        await bot.WaitForAsync<QuestScript>(s => s.Source.Contains("Escolheste 1"), HeadlessClient.DefaultTimeout,
            ct);
    }

    /// <summary>Dialog on the test monster (the seed has no NPC); registered only by this test class</summary>
    public sealed class DialogQuest(QuestState state, IPlayerEntity player) : Quest(state, player)
    {
        public override void Init() => RegisterNpcClickEvent("Dialogo", TestServer.WildDog, (_, _) => TalkAsync());

        private async Task TalkAsync()
        {
            Text("Bom dia, viajante.");
            await NextAsync();
            Text("Que caminho escolhes?");
            var choice = await ChoiceAsync(false, "O da floresta", "O do rio");
            Text($"Escolheste {choice}.");
            Done();
        }
    }
}
