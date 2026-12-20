using AwesomeAssertions;
using QuantumCore.API.Game.World;
using QuantumCore.API.Packets;
using QuantumCore.API.Packets.Party;
using QuantumCore.HeadlessClient;
using Xunit;

namespace E2E;

/// <summary>S1-10: the party of the original, with three bots</summary>
public sealed class PartyTests(TestServer server) : IClassFixture<TestServer>
{
    private static readonly TimeSpan Timeout = HeadlessClient.DefaultTimeout;

    [Fact]
    public async Task ThreeJoin_OneDisconnects_OneLeaves_TheLeaderDisbandsAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (leader, _) = await server.EnterGameAsync("grupo1", "Grupo1", ct);
        await using var _ = leader;
        var (first, _) = await server.EnterGameAsync("grupo2", "Grupo2", ct);
        await using var __ = first;
        var (second, _) = await server.EnterGameAsync("grupo3", "Grupo3", ct);
        await using var ___ = second;
        IPlayerEntity lead = server.Player("Grupo1"), one = server.Player("Grupo2"), two = server.Player("Grupo3");

        await JoinAsync(leader, lead, first, one, ct);
        await JoinAsync(leader, lead, second, two, ct);
        await leader.WaitForAsync<ChatOutcoming>(c => c.Message == "<Grupo> Grupo3 entrou no grupo.", Timeout, ct);
        await second.WaitForAsync<PartyLink>(p => p.Pid == one.Player.Id && p.Vid == one.Vid, Timeout, ct);
        await first.WaitForAsync<PartyLink>(p => p.Pid == two.Player.Id && p.Vid == two.Vid, Timeout, ct);

        // Logging out unlinks: still a member, shown offline to the others
        var firstPid = one.Player.Id;
        await first.DisposeAsync();
        await leader.WaitForAsync<PartyUnlink>(p => p.Pid == firstPid, Timeout, ct);
        await second.WaitForAsync<PartyUnlink>(p => p.Pid == firstPid, Timeout, ct);

        // 3 -> 2 keeps the party (the leader and the offline member)
        await second.SendAsync(new PartyLeave { Pid = 0 }, ct);
        await second.WaitForAsync<ChatOutcoming>(c => c.Message == "<Grupo> Saíste do grupo.", Timeout, ct);
        await leader.WaitForAsync<PartyRemove>(p => p.Pid == two.Player.Id, Timeout, ct);
        lead.Party.Should().NotBeNull();

        // The leader leaving ends it
        await leader.SendAsync(new PartyLeave { Pid = 0 }, ct);
        await leader.WaitForAsync<PartyRemove>(p => p.Pid == lead.Player.Id, Timeout, ct);
        await leader.WaitForAsync<ChatOutcoming>(c => c.Message == "<Grupo> O grupo foi desfeito.", Timeout, ct);
        lead.Party.Should().BeNull();
    }

    [Fact]
    public async Task UnansweredInvite_After10Seconds_TheLeaderIsToldAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (leader, _) = await server.EnterGameAsync("grupo4", "Grupo4", ct);
        await using var _ = leader;
        var (guest, _) = await server.EnterGameAsync("grupo5", "Grupo5", ct);
        await using var __ = guest;
        var lead = server.Player("Grupo4");

        await leader.SendAsync(new PartyInviteRequest { Vid = server.Player("Grupo5").Vid }, ct);
        await guest.WaitForAsync<PartyInvite>(p => p.LeaderVid == lead.Vid, Timeout, ct);
        await leader.WaitForAsync<ChatOutcoming>(c => c.Message == "<Grupo> Grupo5 recusou o convite para o grupo.",
            Timeout + TimeSpan.FromSeconds(5), ct);

        await guest.SendAsync(new PartyInviteAnswer { LeaderVid = lead.Vid, Accept = 1 }, ct);
        await guest.SyncAsync(ct);
        lead.Party.Should().BeNull("the invite had expired");
    }

    private static async Task JoinAsync(HeadlessClient leader, IPlayerEntity lead, HeadlessClient guest,
        IPlayerEntity guestPlayer, CancellationToken ct)
    {
        await leader.SendAsync(new PartyInviteRequest { Vid = guestPlayer.Vid }, ct);
        await guest.WaitForAsync<PartyInvite>(p => p.LeaderVid == lead.Vid, Timeout, ct);
        await guest.SendAsync(new PartyInviteAnswer { LeaderVid = lead.Vid, Accept = 1 }, ct);
        await guest.WaitForAsync<PartyAdd>(p => p.Pid == lead.Player.Id, Timeout, ct);
        await leader.WaitForAsync<PartyLink>(p => p.Pid == guestPlayer.Player.Id, Timeout, ct);
    }
}
