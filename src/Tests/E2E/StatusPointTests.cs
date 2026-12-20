using AwesomeAssertions;
using QuantumCore.API.Game.Types.Entities;
using QuantumCore.API.Packets;
using QuantumCore.HeadlessClient;
using Xunit;

namespace E2E;

/// <summary>
/// S2-06: the status points as the original, through the client's commands: the reset item gives one
/// <c>/stat-</c> (point 112, which the client reads to show the - buttons), <c>/stat_val</c> takes more than 10 at once
/// and <c>/stat-</c> gives one back.
/// </summary>
public sealed class StatusPointTests(TestServer server) : IClassFixture<TestServer>
{
    [Fact]
    public async Task ResetItem_StatValAndStatMinusAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (bot, _) = await server.EnterGameAsync("pontos", "Pontos", ct);
        await using var _ = bot;
        var player = server.Player("Pontos");
        var ht = (int)player.GetPoint(EPoint.HT);
        player.Player.AvailableStatusPoints = 30;
        await server.GiveItemAsync(player, TestServer.StatReset);
        var slot = await bot.WaitForAsync<SetItem>(i => i.ItemId == TestServer.StatReset,
            HeadlessClient.DefaultTimeout, ct);

        await bot.SendAsync(new ItemUse { Window = slot.Window, Position = slot.Position }, ct);
        await bot.WaitForAsync<CharacterPoints>(p => p.Points[(int)EPoint.STAT_RESET_COUNT] == 1,
            HeadlessClient.DefaultTimeout, ct);
        player.Inventory.Items.Should().NotContain(i => i.ItemId == TestServer.StatReset, "it is used up");

        await bot.ChatAsync("/stat_val ht 25", ct);
        await bot.WaitForAsync<CharacterPoints>(p => p.Points[(int)EPoint.HT] == ht + 25 &&
                                                     p.Points[(int)EPoint.STATUS_POINTS] == 5,
            HeadlessClient.DefaultTimeout, ct);

        await bot.ChatAsync("/stat- ht", ct);
        await bot.WaitForAsync<CharacterPoints>(p => p.Points[(int)EPoint.HT] == ht + 24 &&
                                                     p.Points[(int)EPoint.STATUS_POINTS] == 6 &&
                                                     p.Points[(int)EPoint.STAT_RESET_COUNT] == 0,
            HeadlessClient.DefaultTimeout, ct);
    }
}
