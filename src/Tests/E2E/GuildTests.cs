using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using QuantumCore.API.Game.Guild;
using QuantumCore.API.Game.Types.Guild;
using QuantumCore.API.Packets.Guild;
using QuantumCore.HeadlessClient;
using Xunit;

namespace E2E;

/// <summary>
/// S1-73: a new guild sends its member list and its ranks (TPacketGCGuild with records), and the bot reads both
/// with the same generated code the server uses.
/// </summary>
public sealed class GuildTests(TestServer server) : IClassFixture<TestServer>
{
    [Fact]
    public async Task NewGuild_TheLeaderReadsTheMemberListAndTheRanksAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (bot, _) = await server.EnterGameAsync("guilda", "Guilda", ct);
        await using var _ = bot;
        var player = server.Player("Guilda");

        // like /makeguild, without a GM account
        using (var scope = server.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<IGuildManager>()
                .CreateGuildAsync("Testes", player.Player.Id, ct);
        }

        await server.OnTheTickAsync(player.RefreshGuildAsync); // as /makeguild does, from the GM's chat

        var members = await bot.WaitForAsync<GuildMemberPacket>(null, HeadlessClient.DefaultTimeout, ct);
        members.Members.Should().ContainSingle().Which.Name.Should().Be("Guilda");
        var ranks = await bot.WaitForAsync<GuildRankPacket>(null, HeadlessClient.DefaultTimeout, ct);
        ranks.Ranks.Should().HaveCount(GuildConstants.RANKS_LENGTH);
    }
}
