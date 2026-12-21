using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Game.World;
using QuantumCore.API.Packets;
using QuantumCore.API.Packets.Quest;
using QuantumCore.Game.Persistence;
using QuantumCore.Game.Quest;
using QuantumCore.HeadlessClient;
using Xunit;

namespace E2E;

/// <summary>
/// QM-03: a quest in progress survives leaving the game. A counter quest on the test monster (the seed has no NPC):
/// the bot clicks it, leaves half way, comes back with the counter where it was, finishes it and gets the reward once.
/// </summary>
public sealed class QuestStateTests(TestServer server) : IClassFixture<TestServer>
{
    private const uint Reward = 1_000;

    /// <summary>5 clicks finish the quest: the 5th gives yang and a sword, in one step; later clicks give nothing</summary>
    [Quest("e2e_contador")]
    public sealed class CounterQuest(QuestState state, IPlayerEntity player, IItemManager items)
        : Quest(state, player)
    {
        public override void Init() => RegisterNpcClickEvent("Contador", TestServer.WildDog, (_, _) => ClickAsync());

        private async Task ClickAsync()
        {
            if (State.Name == "done")
            {
                Text("Ja acabaste.");
                Done();
                return;
            }

            State.SetName("hunting");
            var clicks = State.AddFlag("clicks", 1);
            Text($"Contagem {clicks}");
            if (clicks >= 5)
            {
                var sword = items.CreateItem(items.GetItem(TestServer.Sword)!);
                var result = await CompleteAsync("hunting", "done", new QuestReward(Reward, 0, [sword]));
                Text($"Resultado {result}");
            }

            Done();
        }
    }

    private async Task<(HeadlessClient Bot, uint NpcVid, uint CharacterId)> EnterAsync(CancellationToken ct)
    {
        var (bot, character) = await server.EnterGameAsync("contador", "Contador", ct);
        var player = server.Player("Contador");
        var npc = server.SpawnMonster(TestServer.WildDog, player.PositionX + 100, player.PositionY);
        await bot.WaitForAsync<SpawnCharacter>(s => s.Vid == npc.Vid, HeadlessClient.DefaultTimeout, ct);
        return (bot, npc.Vid, character.Id);
    }

    private static async Task ClickAsync(HeadlessClient bot, uint vid, string expected, CancellationToken ct)
    {
        await bot.SendAsync(new ClickNpc { Vid = vid }, ct);
        await bot.WaitForAsync<QuestScript>(s => s.Source.Contains(expected, StringComparison.Ordinal),
            HeadlessClient.DefaultTimeout, ct);
    }

    private async Task LeaveAsync(HeadlessClient bot, uint characterId, string state, int clicks, CancellationToken ct)
    {
        await bot.DisposeAsync();
        // the logout saves the player and takes it out of the world; the quest state was queued before it
        await TestServer.WaitUntilAsync(async () =>
        {
            if (server.World.GetPlayer("Contador") is not null) return false;
            using var scope = server.Services.CreateScope();
            var saved = (await scope.ServiceProvider.GetRequiredService<IQuestStateRepository>().GetAsync(characterId))
                .SingleOrDefault(x => x.QuestId == "e2e_contador");
            return saved is not null && saved.State == state &&
                   saved.Flags.Any(f => f is { Key: "clicks" } && f.Value == clicks);
        }, $"the logout of Contador saved the quest at {state} with {clicks} clicks", ct);
    }

    [Fact]
    public async Task LeavingHalfWay_TheCounterAndTheRewardAreWhereTheyWereAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        server.Services.GetRequiredService<IQuestManager>().RegisterQuest(typeof(CounterQuest));
        var (bot, vid, characterId) = await EnterAsync(ct);
        var goldBefore = server.Player("Contador").Player.Gold;
        for (var i = 1; i <= 3; i++)
        {
            await ClickAsync(bot, vid, $"Contagem {i}", ct);
        }

        await LeaveAsync(bot, characterId, "hunting", 3, ct);

        var (again, vid2, _) = await EnterAsync(ct);
        {
            await ClickAsync(again, vid2, "Contagem 4", ct);
            server.Player("Contador").Player.Gold.Should().Be(goldBefore, "the reward is for the 5th");
            await ClickAsync(again, vid2, "Resultado Granted", ct);
            // the reward: yang and the sword, and the step is done
            server.Player("Contador").Player.Gold.Should().Be(goldBefore + Reward);
            await again.WaitForAsync<SetItem>(i => i.ItemId == TestServer.Sword, HeadlessClient.DefaultTimeout, ct);
            await ClickAsync(again, vid2, "Ja acabaste", ct);
            server.Player("Contador").Player.Gold.Should().Be(goldBefore + Reward, "nothing is given twice");
            await LeaveAsync(again, characterId, "done", 5, ct);
        }

        var (last, vid3, _) = await EnterAsync(ct);
        await using (last)
        {
            await ClickAsync(last, vid3, "Ja acabaste", ct);
            var player = server.Player("Contador");
            player.Player.Gold.Should().Be(goldBefore + Reward);
            player.Inventory.Items.Count(x => x.ItemId == TestServer.Sword).Should().Be(1);
        }
    }
}
