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

    /// <summary>S2-07: an invite is answered within 10 s, as in the original; a late answer is ignored</summary>
    [Fact]
    public async Task Invite_ExpiresAfterTenSecondsThenANewOneJoinsAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (leaderBot, _) = await server.EnterGameAsync("convida", "Convida", ct);
        await using var _ = leaderBot;
        var (memberBot, _) = await server.EnterGameAsync("convidado", "Convidado", ct);
        await using var __ = memberBot;
        var leader = server.Player("Convida");
        var member = server.Player("Convidado");
        GuildData guild;
        using (var scope = server.Services.CreateScope())
        {
            guild = await scope.ServiceProvider.GetRequiredService<IGuildManager>()
                .CreateGuildAsync("Convites", leader.Player.Id, ct);
        }

        await leader.RefreshGuildAsync();

        await leaderBot.SendAsync(new GuildInviteIncoming { InvitedPlayerId = member.Vid }, ct);
        var invite = await memberBot.WaitForAsync<GuildInviteOutgoing>(null, HeadlessClient.DefaultTimeout, ct);
        invite.GuildId.Should().Be(guild.Id);

        // too late: the invite is gone, the answer is ignored
        await Task.Delay(GuildConstants.INVITE_TIMEOUT + TimeSpan.FromMilliseconds(500), ct);
        await memberBot.SendAsync(new GuildInviteResponse { GuildId = guild.Id, WantsToJoin = true }, ct);
        // handled before the next invite, which goes on another connection: or it would answer that one, in time
        await memberBot.SyncAsync(ct);

        // a new invite, answered in time, puts the player in the guild
        await leaderBot.SendAsync(new GuildInviteIncoming { InvitedPlayerId = member.Vid }, ct);
        await memberBot.WaitForAsync<GuildInviteOutgoing>(p => p.GuildId == guild.Id, HeadlessClient.DefaultTimeout,
            ct);
        member.Player.GuildId.Should().BeNull("the late answer did nothing");
        await memberBot.SendAsync(new GuildInviteResponse { GuildId = guild.Id, WantsToJoin = true }, ct);
        await TestServer.WaitUntilAsync(() => Task.FromResult(member.Player.GuildId == guild.Id),
            "Convidado joined the guild", ct);
    }
}
