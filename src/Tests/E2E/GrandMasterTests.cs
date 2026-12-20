using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using QuantumCore.API;
using QuantumCore.API.Game.Skills;
using QuantumCore.API.Game.Types.Entities;
using QuantumCore.API.Game.Types.Players;
using QuantumCore.API.Game.Types.Skills;
using QuantumCore.API.Packets;
using QuantumCore.API.Packets.Quest;
using QuantumCore.API.Packets.Skills;
using QuantumCore.Game.Persistence;
using QuantumCore.Game.World.Entities;
using QuantumCore.HeadlessClient;
using Xunit;

namespace E2E;

/// <summary>
/// S1-111: a soul stone used from the client opens the training dialog; the bot picks the skill and confirms, and,
/// with the new character's alignment (0) under the cost, types the word in the text box (QuestInputString). The
/// skill goes up a grade, the stone is gone, the alignment pays the cost, and the read and the wait are saved
/// </summary>
public sealed class GrandMasterTests(TestServer server) : IClassFixture<TestServer>
{
    [Fact]
    public async Task SoulStone_ChosenAndConfirmed_TrainsTheSkillAndUsesTheStoneUpAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (bot, character) = await server.EnterGameAsync("graomestre", "GraoMestre", ct,
            EPlayerClassGendered.WARRIOR_MALE);
        var player = (PlayerEntity)server.Player("GraoMestre");
        await server.OnTheTickAsync(() =>
        {
            player.SetPoint(EPoint.LEVEL, 30); // a skill group from level 5
            player.Skills.SetSkillGroup(ESkillGroup.BRANCH_A);
            player.Skills.SetLevel(ESkill.THREE_WAY_CUT, ESkillLevel.GRAND_MASTER_G1);
            // past G1's maximum reads: the read cannot fail, whatever the server's random draws
            ((Skill)player.Skills[ESkill.THREE_WAY_CUT]!).GrandMasterReads = 5;
        });
        var stone = await server.GiveItemAsync(player, TestServer.SoulStone);
        var slot = await bot.WaitForAsync<SetItem>(i => i.ItemId == TestServer.SoulStone,
            HeadlessClient.DefaultTimeout, ct);

        await bot.SendAsync(new ItemUse { Window = slot.Window, Position = slot.Position }, ct);
        await bot.WaitForAsync<QuestScript>(s => s.Source.Contains("Three Way Cut"), HeadlessClient.DefaultTimeout,
            ct);
        await bot.SendAsync(new QuestAnswer { Answer = 0 }, ct); // the skill
        await bot.WaitForAsync<QuestScript>(s => s.Source.Contains("Train"), HeadlessClient.DefaultTimeout, ct);
        await bot.SendAsync(new QuestAnswer { Answer = 0 }, ct); // "Train"
        await bot.WaitForAsync<QuestScript>(s => s.Source.EndsWith("[INPUT]", StringComparison.Ordinal),
            HeadlessClient.DefaultTimeout, ct);
        await bot.SendAsync(new QuestInputString { Message = "train" }, ct);

        await bot.WaitForAsync<QuestScript>(s => s.Source.Contains("is now grade 2"), HeadlessClient.DefaultTimeout,
            ct);
        await bot.WaitForAsync<SkillLevels>(l => l.Skills[(int)ESkill.THREE_WAY_CUT].Level ==
                                                 ESkillLevel.GRAND_MASTER_G2, HeadlessClient.DefaultTimeout, ct);
        player.Inventory.Items.Should().NotContain(stone);
        player.Alignment.Should().Be(-10000, "G1's need, 1000, in internal units");
        player.Player.GrandMasterNextReadTime.Should().BeGreaterThan(
            (int)DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 8 * 3600 - 60);

        // the stone's removal was committed before the read; the read and the wait go with the save at the logout
        await bot.DisposeAsync();
        await TestServer.WaitUntilAsync(async () =>
        {
            using var scope = server.Services.CreateScope();
            var skills = await scope.ServiceProvider.GetRequiredService<IDbPlayerSkillsRepository>()
                .GetPlayerSkillsAsync(character.Id);
            var items = await scope.ServiceProvider.GetRequiredService<IItemRepository>()
                .GetItemAsync(stone.Id);
            var saved = await scope.ServiceProvider.GetRequiredService<IDbPlayerRepository>()
                .GetPlayerAsync(character.Id);
            return server.World.GetPlayer("GraoMestre") is null && items is null && saved?.Alignment == -10000 &&
                   skills.Any(s => s.SkillId == ESkill.THREE_WAY_CUT && s.Level == ESkillLevel.GRAND_MASTER_G2 &&
                                   s.GrandMasterReads == 6);
        }, "the stone is gone, and the trained skill (6 reads) and the alignment are saved", ct);
    }
}
