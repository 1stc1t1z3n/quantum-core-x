using AwesomeAssertions;
using NSubstitute;
using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Game.Guild;
using QuantumCore.API.Game.Types;
using QuantumCore.API.Game.Types.Guild;
using QuantumCore.API.Game.World;
using QuantumCore.API.Packets.Guild;
using QuantumCore.API.Packets.Party;
using QuantumCore.Game;
using QuantumCore.Game.PacketHandlers.Game.Guild;
using QuantumCore.Game.PacketHandlers.Game.Party;

namespace Game.Tests;

public class PartyGuildHandlerTests
{
    private readonly IWorld _world = Substitute.For<IWorld>();
    private readonly PartyManager _parties = new();

    // Pid (database id) and Vid (entity id) deliberately differ: party code must look players up by Pid.
    private IPlayerEntity Player(uint pid, uint vid, EEmpire empire = EEmpire.SHINSOO, uint? guildId = null)
    {
        var map = Substitute.For<IMap>();
        map.World.Returns(_world);
        var player = Substitute.For<IPlayerEntity>();
        player.Player.Returns(new PlayerData { Id = pid, Name = $"p{pid}", Empire = empire, GuildId = guildId });
        player.Vid.Returns(vid);
        player.Map.Returns(map);
        player.Connection.Returns(Substitute.For<IGameConnection>());
        player.Connection.Player.Returns(player);
        _world.GetPlayerByPid(pid).Returns(player);
        _world.GetPlayerById(vid).Returns(player);
        return player;
    }

    [Fact]
    public async Task InviteAnswer_Accept_FormsPartyAsync()
    {
        // Like the original protocol: the client answers with the leader's VID; the party is kept by PID
        var leader = Player(pid: 100, vid: 7);
        var invitee = Player(pid: 200, vid: 8);
        _parties.SetPendingInvite(invitee.Player.Id, leader.Player.Id);

        await new PartyInviteAnswerHandler(_parties).ExecuteAsync(
            new GamePacketContext<PartyInviteAnswer>(new PartyInviteAnswer { LeaderVid = 7, Accept = 1 },
                invitee.Connection), TestContext.Current.CancellationToken);

        var party = _parties.GetPartyByMemberId(200);
        party.Should().NotBeNull();
        party!.LeaderId.Should().Be(100u);
        party.MemberIds.Should().BeEquivalentTo([100u, 200u]);
        leader.Received().SetParty(party);
        invitee.Received().SetParty(party);
    }

    [Fact]
    public async Task Leave_LeaderCannotKickMemberOfAnotherPartyAsync()
    {
        var leaderA = Player(pid: 1, vid: 11);
        Player(pid: 2, vid: 12);
        var leaderB = Player(pid: 3, vid: 13);
        var stranger = Player(pid: 4, vid: 14);
        var partyA = _parties.CreateParty(1);
        _parties.AddMember(partyA.Id, 2);
        var partyB = _parties.CreateParty(3);
        _parties.AddMember(partyB.Id, 4);

        await new PartyLeaveHandler(_parties).ExecuteAsync(
            new GamePacketContext<PartyLeave>(new PartyLeave { Pid = 4 }, leaderA.Connection), TestContext.Current.CancellationToken);

        _parties.GetPartyByMemberId(4).Should().BeSameAs(partyB);
        partyB.MemberIds.Should().BeEquivalentTo([3u, 4u]);
        stranger.DidNotReceive().SetParty(Arg.Any<QuantumCore.API.Game.Party.PartyData?>());
        leaderB.Connection.DidNotReceive().Send(Arg.Any<PartyRemove>());
    }

    [Fact]
    public async Task Leave_LeaderKicksOwnMember_DisbandsTwoPersonPartyAsync()
    {
        var leader = Player(pid: 1, vid: 11);
        var member = Player(pid: 2, vid: 12);
        var party = _parties.CreateParty(1);
        _parties.AddMember(party.Id, 2);

        await new PartyLeaveHandler(_parties).ExecuteAsync(
            new GamePacketContext<PartyLeave>(new PartyLeave { Pid = 2 }, leader.Connection), TestContext.Current.CancellationToken);

        _parties.GetPartyByMemberId(1).Should().BeNull();
        _parties.GetPartyByMemberId(2).Should().BeNull();
        member.Received().SetParty(null);
        leader.Connection.Received().Send(Arg.Is<PartyRemove>(p => p.Pid == 2));
    }

    [Fact]
    public async Task GuildInvite_OtherEmpire_IsNotTrackedAsync()
    {
        var guildManager = Substitute.For<IGuildManager>();
        guildManager.HasPermissionAsync(Arg.Any<uint>(), GuildRankPermissions.ADD_MEMBER, Arg.Any<CancellationToken>())
            .Returns(true);
        var inviter = Player(pid: 1, vid: 11, EEmpire.SHINSOO, guildId: 5);
        Player(pid: 2, vid: 12, EEmpire.JINNO);

        await new GuildInviteHandler(guildManager).ExecuteAsync(
            new GamePacketContext<GuildInviteIncoming>(new GuildInviteIncoming { InvitedPlayerId = 12 },
                inviter.Connection), TestContext.Current.CancellationToken);

        guildManager.DidNotReceive().TrackInvite(Arg.Any<uint>(), Arg.Any<uint>(), Arg.Any<uint>());
        await guildManager.DidNotReceive().GetGuildByIdAsync(Arg.Any<uint>(), Arg.Any<CancellationToken>());
    }
}
