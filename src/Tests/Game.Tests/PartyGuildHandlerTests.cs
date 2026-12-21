using AwesomeAssertions;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Game.Guild;
using QuantumCore.API.Game.Party;
using QuantumCore.API.Game.Types;
using QuantumCore.API.Game.Types.Guild;
using QuantumCore.API.Core.Timekeeping;
using QuantumCore.API.Game.World;
using QuantumCore.API.Packets;
using QuantumCore.API.Packets.Guild;
using QuantumCore.API.Packets.Party;
using QuantumCore.Core.Event;
using QuantumCore.Game;
using QuantumCore.Game.Commands;
using QuantumCore.Game.Commands.Guild;
using QuantumCore.Game.PacketHandlers.Game.Guild;
using QuantumCore.Game.PacketHandlers.Game.Party;

namespace Game.Tests;

public class PartyGuildHandlerTests
{
    private readonly IWorld _world = Substitute.For<IWorld>();
    private readonly FakeTimeProvider _time = new();
    private readonly PartyManager _parties;
    private readonly EventSystem _events = new();
    private readonly ServerClock _clock;

    public PartyGuildHandlerTests()
    {
        _parties = new PartyManager(_time);
        _clock = new ServerClock(_time);
    }

    /// <summary>Time passes and the tick runs the timed events</summary>
    private void Wait(TimeSpan time)
    {
        _time.Advance(time);
        _events.Update(new TickContext(_clock, time, _clock.Now));
    }

    private static void Told(IPlayerEntity player, string message, int times = 1) =>
        player.Connection.Received(times).Send(Arg.Is<ChatOutcoming>(c => c.Message == message));

    // Pid (database id) and Vid (entity id) deliberately differ: party code must look players up by Pid.
    private IPlayerEntity Player(uint pid, uint vid, EEmpire empire = EEmpire.SHINSOO, uint? guildId = null,
        byte level = 10)
    {
        var map = Substitute.For<IMap>();
        map.World.Returns(_world);
        var player = Substitute.For<IPlayerEntity>();
        player.Player.Returns(new PlayerData
        {
            Id = pid, Name = $"p{pid}", Empire = empire, GuildId = guildId, Level = level
        });
        player.Vid.Returns(vid);
        player.Map.Returns(map);
        player.Connection.Returns(Substitute.For<IGameConnection>());
        player.Connection.Player.Returns(player);
        player.CurrentQuest.Returns((IQuest?)null); // not the auto-substitute: no quest running
        _world.GetPlayerByPid(pid).Returns(player);
        _world.GetPlayerById(vid).Returns(player);
        return player;
    }

    private void Offline(IPlayerEntity player)
    {
        _world.GetPlayerByPid(player.Player.Id).Returns((IPlayerEntity?)null);
        _world.GetPlayerById(player.Vid).Returns((IPlayerEntity?)null);
    }

    private PartyData Party(IPlayerEntity leader, params IPlayerEntity[] members)
    {
        PartyData? party = null;
        foreach (var m in members)
            party = _parties.Join(leader.Player.Id, leader.Player.Name, m.Player.Id, m.Player.Name, out _);
        return party!;
    }

    private Task InviteAsync(IPlayerEntity from, IPlayerEntity to) =>
        new PartyInviteHandler(_parties, _events).ExecuteAsync(
            new GamePacketContext<PartyInviteRequest>(new PartyInviteRequest { Vid = to.Vid }, from.Connection),
            TestContext.Current.CancellationToken);

    private Task AnswerAsync(IPlayerEntity invitee, IPlayerEntity leader, bool accept = true) =>
        new PartyInviteAnswerHandler(_parties).ExecuteAsync(
            new GamePacketContext<PartyInviteAnswer>(
                new PartyInviteAnswer { LeaderVid = leader.Vid, Accept = (byte)(accept ? 1 : 0) },
                invitee.Connection), TestContext.Current.CancellationToken);

    private Task LeaveAsync(IPlayerEntity requester, uint pid) =>
        new PartyLeaveHandler(_parties).ExecuteAsync(
            new GamePacketContext<PartyLeave>(new PartyLeave { Pid = pid }, requester.Connection),
            TestContext.Current.CancellationToken);

    private static void ShouldNotHaveBeenInvited(IPlayerEntity player) =>
        player.Connection.DidNotReceive().Send(Arg.Any<PartyInvite>());

    [Fact]
    public async Task InviteThenAccept_FormsPartyAsync()
    {
        // Like the original protocol: the client answers with the leader's VID; the party is kept by PID
        var leader = Player(pid: 100, vid: 7);
        var invitee = Player(pid: 200, vid: 8);

        await InviteAsync(leader, invitee);
        invitee.Connection.Received().Send(Arg.Is<PartyInvite>(p => p.LeaderVid == 7));
        await AnswerAsync(invitee, leader);

        var party = _parties.GetPartyByMemberId(200);
        party.Should().NotBeNull();
        party!.LeaderId.Should().Be(100u);
        party.Members.Select(m => m.Id).Should().BeEquivalentTo([100u, 200u]);
        leader.Received().SetParty(party);
        invitee.Received().SetParty(party);
        leader.Connection.Received().Send(Arg.Is<PartyLink>(p => p.Pid == 200 && p.Vid == 8));
        invitee.Connection.Received().Send(Arg.Is<PartyLink>(p => p.Pid == 100 && p.Vid == 7));
    }

    [Fact]
    public async Task Invite_OtherEmpire_IsRefusedAsync()
    {
        var leader = Player(pid: 1, vid: 11, EEmpire.SHINSOO);
        var target = Player(pid: 2, vid: 12, EEmpire.JINNO);

        await InviteAsync(leader, target);

        ShouldNotHaveBeenInvited(target);
        _parties.TakePendingInvite(2, 1).Should().BeFalse();
        Told(leader, "<Grupo> Não podes formar um grupo com jogadores de outro reino.");
    }

    [Theory]
    [InlineData(41, 10, false)]
    [InlineData(10, 41, false)]
    [InlineData(40, 10, true)]
    [InlineData(10, 40, true)]
    public async Task Invite_LevelGapAbove30_IsRefusedAsync(byte leaderLevel, byte targetLevel, bool invited)
    {
        var leader = Player(pid: 1, vid: 11, level: leaderLevel);
        var target = Player(pid: 2, vid: 12, level: targetLevel);

        await InviteAsync(leader, target);

        if (invited) target.Connection.Received().Send(Arg.Any<PartyInvite>());
        else ShouldNotHaveBeenInvited(target);
    }

    [Fact]
    public async Task Invite_Self_IsIgnoredAsync()
    {
        var player = Player(pid: 1, vid: 11);

        await InviteAsync(player, player);

        ShouldNotHaveBeenInvited(player);
        _parties.TakePendingInvite(1, 1).Should().BeFalse();
    }

    [Fact]
    public async Task Invite_TargetAlreadyInParty_IsRefusedAsync()
    {
        var leader = Player(pid: 1, vid: 11);
        var target = Player(pid: 2, vid: 12);
        Party(Player(pid: 3, vid: 13), target);

        await InviteAsync(leader, target);

        ShouldNotHaveBeenInvited(target);
    }

    [Fact]
    public async Task Invite_ByNonLeader_IsRefusedAsync()
    {
        var leader = Player(pid: 1, vid: 11);
        var member = Player(pid: 2, vid: 12);
        var target = Player(pid: 3, vid: 13);
        Party(leader, member);

        await InviteAsync(member, target);

        ShouldNotHaveBeenInvited(target);
    }

    [Fact]
    public async Task Party_HasAtMost8MembersAsync()
    {
        var leader = Player(pid: 1, vid: 101);
        var party = Party(leader, [.. Enumerable.Range(2, 7).Select(i => Player((uint)i, (uint)(100 + i)))]);
        party.Members.Should().HaveCount(PartyData.MaxMembers);
        var ninth = Player(pid: 9, vid: 109);

        await InviteAsync(leader, ninth);
        ShouldNotHaveBeenInvited(ninth);

        // An invite sent before the party filled up is refused on accept
        _parties.TryAddPendingInvite(9, 1, out _).Should().BeTrue();
        await AnswerAsync(ninth, leader);
        _parties.GetPartyByMemberId(9).Should().BeNull();
        _parties.Join(1, "p1", 9, "p9", out _).Should().BeNull();
    }

    [Fact]
    public async Task Accept_After10Seconds_IsIgnoredAsync()
    {
        var leader = Player(pid: 1, vid: 11);
        var invitee = Player(pid: 2, vid: 12);
        await InviteAsync(leader, invitee);

        _time.Advance(PartyManager.InviteTimeout);
        await AnswerAsync(invitee, leader);

        _parties.GetPartyByMemberId(2).Should().BeNull();
    }

    [Fact]
    public async Task Invite_UnansweredFor10Seconds_LeaderIsToldItWasDeclinedAsync()
    {
        // The original's party_invite_event: PartyInviteDeny after 10 s
        const string declined = "<Grupo> p2 recusou o convite para o grupo.";
        var leader = Player(pid: 1, vid: 11);
        var invitee = Player(pid: 2, vid: 12);
        await InviteAsync(leader, invitee);

        Wait(TimeSpan.FromSeconds(9));
        Told(leader, declined, times: 0);
        Wait(TimeSpan.FromSeconds(1));
        Told(leader, declined);

        await AnswerAsync(invitee, leader);
        _parties.GetPartyByMemberId(2).Should().BeNull();
        Wait(PartyManager.InviteTimeout);
        Told(leader, declined);
    }

    [Fact]
    public async Task Invite_Answered_TheTimerSaysNothingAsync()
    {
        var leader = Player(pid: 1, vid: 11);
        var invitee = Player(pid: 2, vid: 12);
        await InviteAsync(leader, invitee);
        await AnswerAsync(invitee, leader);

        Wait(PartyManager.InviteTimeout);

        Told(leader, "<Grupo> p2 recusou o convite para o grupo.", times: 0);
        Told(leader, "<Grupo> p2 entrou no grupo.", times: 0); // the party was created: no "joined" line, as the original
        _parties.GetPartyByMemberId(2).Should().NotBeNull();
    }

    [Fact]
    public async Task Invite_SentAgainAfterExpiry_TheOldTimerLeavesTheNewOneAsync()
    {
        var leader = Player(pid: 1, vid: 11);
        var invitee = Player(pid: 2, vid: 12);
        await InviteAsync(leader, invitee);
        _time.Advance(PartyManager.InviteTimeout); // expired before its timer ran
        await InviteAsync(leader, invitee);
        invitee.Connection.Received(2).Send(Arg.Any<PartyInvite>());

        _time.Advance(TimeSpan.FromSeconds(1));
        _events.Update(new TickContext(_clock, PartyManager.InviteTimeout, _clock.Now)); // both timers run

        Told(leader, "<Grupo> p2 recusou o convite para o grupo.", times: 0);
        await AnswerAsync(invitee, leader);
        _parties.GetPartyByMemberId(2).Should().NotBeNull();
    }

    [Fact]
    public async Task InviteAndDecline_OverAndOver_LeavesNoPileOfTimersAsync()
    {
        // The original cancels the timer on accept and deny; here a timer only handles its own invite
        var leader = Player(pid: 1, vid: 11);
        var invitee = Player(pid: 2, vid: 12);
        for (var i = 0; i < 30; i++)
        {
            await InviteAsync(leader, invitee);
            Wait(TimeSpan.FromSeconds(5));
            await AnswerAsync(invitee, leader, accept: false);
        }

        _events.Count.Should().BeLessThanOrEqualTo(1);
    }

    [Fact]
    public async Task Accept_Within10Seconds_JoinsAsync()
    {
        var leader = Player(pid: 1, vid: 11);
        var invitee = Player(pid: 2, vid: 12);
        await InviteAsync(leader, invitee);

        _time.Advance(TimeSpan.FromSeconds(9));
        await AnswerAsync(invitee, leader);

        _parties.GetPartyByMemberId(2).Should().NotBeNull();
    }

    [Fact]
    public async Task Invite_WhilePending_IsNotResentAsync()
    {
        var leader = Player(pid: 1, vid: 11);
        var target = Player(pid: 2, vid: 12);

        await InviteAsync(leader, target);
        await InviteAsync(leader, target);
        target.Connection.Received(1).Send(Arg.Any<PartyInvite>());

        _time.Advance(PartyManager.InviteTimeout);
        await InviteAsync(leader, target);
        target.Connection.Received(2).Send(Arg.Any<PartyInvite>());
    }

    [Fact]
    public async Task Answer_Decline_DoesNotJoinAsync()
    {
        var leader = Player(pid: 1, vid: 11);
        var invitee = Player(pid: 2, vid: 12);
        await InviteAsync(leader, invitee);

        await AnswerAsync(invitee, leader, accept: false);

        _parties.GetPartyByMemberId(1).Should().BeNull();
        _parties.GetPartyByMemberId(2).Should().BeNull();
    }

    [Fact]
    public async Task Answer_WithoutInvite_IsIgnoredAsync()
    {
        var leader = Player(pid: 1, vid: 11);
        var invitee = Player(pid: 2, vid: 12);

        await AnswerAsync(invitee, leader);

        _parties.GetPartyByMemberId(2).Should().BeNull();
    }

    [Fact]
    public async Task Leave_ByLeader_DisbandsPartyAsync()
    {
        var leader = Player(pid: 1, vid: 11);
        var a = Player(pid: 2, vid: 12);
        var b = Player(pid: 3, vid: 13);
        Party(leader, a, b);

        await LeaveAsync(leader, 1);

        foreach (var p in new[] { leader, a, b })
        {
            _parties.GetPartyByMemberId(p.Player.Id).Should().BeNull();
            p.Received().SetParty(null);
            p.Connection.Received().Send(Arg.Is<PartyRemove>(r => r.Pid == p.Player.Id));
            Told(p, "<Grupo> O grupo foi desfeito.");
        }
    }

    [Fact]
    public async Task Leave_ByMember_KeepsPartyOf2Async()
    {
        var leader = Player(pid: 1, vid: 11);
        var a = Player(pid: 2, vid: 12);
        var b = Player(pid: 3, vid: 13);
        var party = Party(leader, a, b);

        await LeaveAsync(b, 3);

        party.Members.Select(m => m.Id).Should().BeEquivalentTo([1u, 2u]);
        _parties.GetPartyByMemberId(3).Should().BeNull();
        b.Received().SetParty(null);
        leader.Connection.Received().Send(Arg.Is<PartyRemove>(r => r.Pid == 3));
        leader.DidNotReceive().SetParty(null);
        Told(b, "<Grupo> Saíste do grupo.");
    }

    [Fact]
    public async Task Leave_ByMember_DisbandsPartyOf2Async()
    {
        var leader = Player(pid: 1, vid: 11);
        var member = Player(pid: 2, vid: 12);
        Party(leader, member);

        await LeaveAsync(member, 2);

        _parties.GetPartyByMemberId(1).Should().BeNull();
        leader.Received().SetParty(null);
        leader.Connection.Received().Send(Arg.Is<PartyRemove>(r => r.Pid == 1));
    }

    [Fact]
    public async Task Leave_MemberCannotKickOthersAsync()
    {
        var leader = Player(pid: 1, vid: 11);
        var a = Player(pid: 2, vid: 12);
        var b = Player(pid: 3, vid: 13);
        var party = Party(leader, a, b);

        await LeaveAsync(a, 3);

        party.Members.Should().HaveCount(3);
    }

    [Fact]
    public async Task Leave_LeaderCannotKickMemberOfAnotherPartyAsync()
    {
        var leaderA = Player(pid: 1, vid: 11);
        var memberA = Player(pid: 2, vid: 12);
        var leaderB = Player(pid: 3, vid: 13);
        var stranger = Player(pid: 4, vid: 14);
        Party(leaderA, memberA);
        var partyB = Party(leaderB, stranger);

        await LeaveAsync(leaderA, 4);

        _parties.GetPartyByMemberId(4).Should().BeSameAs(partyB);
        partyB.Members.Select(m => m.Id).Should().BeEquivalentTo([3u, 4u]);
        stranger.DidNotReceive().SetParty(Arg.Any<PartyData?>());
        leaderB.Connection.DidNotReceive().Send(Arg.Any<PartyRemove>());
    }

    [Fact]
    public async Task Leave_LeaderKicksMember_DisbandsTwoPersonPartyAsync()
    {
        var leader = Player(pid: 1, vid: 11);
        var member = Player(pid: 2, vid: 12);
        Party(leader, member);

        await LeaveAsync(leader, 2);

        _parties.GetPartyByMemberId(1).Should().BeNull();
        _parties.GetPartyByMemberId(2).Should().BeNull();
        member.Received().SetParty(null);
    }

    [Fact]
    public async Task Leave_LeaderKicksOfflineMemberAsync()
    {
        var leader = Player(pid: 1, vid: 11);
        var a = Player(pid: 2, vid: 12);
        var b = Player(pid: 3, vid: 13);
        var party = Party(leader, a, b);
        Offline(b);

        await LeaveAsync(leader, 3);

        party.Members.Select(m => m.Id).Should().BeEquivalentTo([1u, 2u]);
    }

    [Fact]
    public async Task Logout_UnlinksAndLogin_RelinksWithoutGettingStuckAsync()
    {
        var leader = Player(pid: 1, vid: 11);
        var a = Player(pid: 2, vid: 12);
        var b = Player(pid: 3, vid: 13);
        var party = Party(leader, a, b);
        _parties.TryAddPendingInvite(9, 3, out _).Should().BeTrue();

        // Disconnect: stays in the party as offline, the others see an unlink
        Offline(b);
        PartyRules.OnLogout(b, _parties, _world);
        party.Members.Should().HaveCount(3);
        b.Received().SetParty(null);
        leader.Connection.Received().Send(Arg.Is<PartyUnlink>(u => u.Pid == 3 && u.Vid == 13));
        _parties.TakePendingInvite(9, 3).Should().BeFalse();

        // Come back with a new VID: the client is shown the party again and the others see the link
        var back = Player(pid: 3, vid: 23);
        PartyRules.OnLogin(back, _parties, _world);
        back.Received().SetParty(party);
        foreach (var m in party.Members)
            back.Connection.Received().Send(Arg.Is<PartyAdd>(p => p.Pid == m.Id && p.Name == m.Name));
        leader.Connection.Received().Send(Arg.Is<PartyLink>(l => l.Pid == 3 && l.Vid == 23));

        // ...and can leave it like anyone else
        await LeaveAsync(back, 3);
        _parties.GetPartyByMemberId(3).Should().BeNull();
        party.Members.Select(m => m.Id).Should().BeEquivalentTo([1u, 2u]);
    }

    [Fact]
    public void Login_SeesOfflineMembersAsOffline()
    {
        var leader = Player(pid: 1, vid: 11);
        var member = Player(pid: 2, vid: 12);
        Party(leader, member);
        Offline(leader);

        PartyRules.OnLogin(member, _parties, _world);

        member.Connection.Received().Send(Arg.Is<PartyAdd>(p => p.Pid == 1 && p.Name == "p1"));
        member.Connection.Received().Send(Arg.Is<PartyUpdate>(p => p.Pid == 1 && p.PercentHp == 255));
        member.Connection.DidNotReceive().Send(Arg.Is<PartyLink>(p => p.Pid == 1));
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

    // SEC-51: leader of guild A (id 5) must not touch the leader flag of anyone outside guild A
    private (IGuildManager Manager, IPlayerEntity Leader, IPlayerEntity Member) GuildA()
    {
        var leader = Player(pid: 1, vid: 11, guildId: 5);
        var member = Player(pid: 2, vid: 12, guildId: 5);
        var outsider = Player(pid: 3, vid: 13, guildId: 6);
        _world.GetPlayers().Returns([leader, member, outsider]);
        var guildManager = Substitute.For<IGuildManager>();
        guildManager.IsLeaderAsync(1, Arg.Any<CancellationToken>()).Returns(true);
        guildManager.GetGuildByIdAsync(5, Arg.Any<CancellationToken>()).Returns(new GuildData
        {
            Id = 5, OwnerId = 1, Members = [new GuildMemberData { Id = 1 }, new GuildMemberData { Id = 2 }]
        });
        guildManager.SetLeaderAsync(5, 2, Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(true);
        return (guildManager, leader, member);
    }

    [Theory]
    [InlineData(3u, true)] // give leadership to a member of guild B
    [InlineData(3u, false)] // take leadership from the owner of guild B
    [InlineData(99u, true)] // pid in no guild at all
    public async Task GuildMakeLeader_TargetOutsideGuild_IsRefusedAsync(uint targetPid, bool isLeader)
    {
        var (guildManager, leader, member) = GuildA();

        await new GuildMemberMakeLeaderHandler(guildManager).ExecuteAsync(
            new GamePacketContext<GuildMemberMakeLeaderPacket>(
                new GuildMemberMakeLeaderPacket { PlayerId = targetPid, IsLeader = isLeader }, leader.Connection),
            TestContext.Current.CancellationToken);

        await guildManager.DidNotReceive().SetLeaderAsync(Arg.Any<uint>(), Arg.Any<uint>(), Arg.Any<bool>(),
            Arg.Any<CancellationToken>());
        member.Connection.DidNotReceive().Send(Arg.Any<GuildMemberLeaderChangePacket>());
    }

    [Fact]
    public async Task GuildMakeLeader_OwnMember_IsPromotedAsync()
    {
        var (guildManager, leader, member) = GuildA();

        await new GuildMemberMakeLeaderHandler(guildManager).ExecuteAsync(
            new GamePacketContext<GuildMemberMakeLeaderPacket>(
                new GuildMemberMakeLeaderPacket { PlayerId = 2, IsLeader = true }, leader.Connection),
            TestContext.Current.CancellationToken);

        await guildManager.Received(1).SetLeaderAsync(5, 2, true, Arg.Any<CancellationToken>());
        member.Connection.Received(1)
            .Send(Arg.Is<GuildMemberLeaderChangePacket>(p => p.PlayerId == 2 && p.IsLeader));
    }

    // S1-29: like the original, a guild leader deletes any news of the guild, other members only their own
    [Theory]
    [InlineData(false, 2u)]
    [InlineData(true, null)]
    public async Task GuildNewsDelete_ScopesByAuthorUnlessLeaderAsync(bool isLeader, uint? expectedAuthor)
    {
        var player = Player(pid: 2, vid: 12, guildId: 5);
        var guildManager = Substitute.For<IGuildManager>();
        guildManager.IsLeaderAsync(2, Arg.Any<CancellationToken>()).Returns(isLeader);
        guildManager.DeleteNewsAsync(5, 7, expectedAuthor, Arg.Any<CancellationToken>()).Returns(true);
        guildManager.GetGuildNewsAsync(5, Arg.Any<CancellationToken>()).Returns([]);

        await new GuildNewsDeleteHandler(guildManager).ExecuteAsync(
            new GamePacketContext<GuildNewsDelete>(new GuildNewsDelete { Id = 7 }, player.Connection),
            TestContext.Current.CancellationToken);

        await guildManager.Received(1).DeleteNewsAsync(5, 7, expectedAuthor, Arg.Any<CancellationToken>());
        player.Connection.Received(1).Send(Arg.Any<GuildNewsPacket>());
    }

    [Fact]
    public async Task GuildNewsDelete_NotDeleted_SendsOriginalMessageAsync()
    {
        var player = Player(pid: 2, vid: 12, guildId: 5);
        var guildManager = Substitute.For<IGuildManager>();
        guildManager.DeleteNewsAsync(5, 7, 2, Arg.Any<CancellationToken>()).Returns(false);

        await new GuildNewsDeleteHandler(guildManager).ExecuteAsync(
            new GamePacketContext<GuildNewsDelete>(new GuildNewsDelete { Id = 7 }, player.Connection),
            TestContext.Current.CancellationToken);

        player.Connection.Received(1)
            .Send(Arg.Is<ChatOutcoming>(c => c.Message == "[Guild] Esta mensagem não pode ser apagada."));
        player.Connection.DidNotReceive().Send(Arg.Any<GuildNewsPacket>());
    }

    // S2-07: the original's guild invite (CGuild::Invite, InviteAccept): conditions in its order, 10 s to answer
    private static GuildData Guild(int members, ushort max = 32) => new()
    {
        Id = 5, Name = "g", MaxMemberCount = max,
        Members = [.. Enumerable.Range(100, members).Select(i => new GuildMemberData { Id = (uint)i })]
    };

    private (IGuildManager Manager, IPlayerEntity Inviter, IPlayerEntity Invitee) InviteSetup(GuildData guild,
        uint? inviteeGuild = null)
    {
        var guildManager = Substitute.For<IGuildManager>();
        guildManager.HasPermissionAsync(1, GuildRankPermissions.ADD_MEMBER, Arg.Any<CancellationToken>()).Returns(true);
        guildManager.GetGuildByIdAsync(5, Arg.Any<CancellationToken>()).Returns(guild);
        guildManager.TrackInvite(2, 5, 1).Returns(true);
        var inviter = Player(pid: 1, vid: 11, guildId: 5);
        var invitee = Player(pid: 2, vid: 12, guildId: inviteeGuild);
        invitee.Empire.Returns(EEmpire.SHINSOO);
        return (guildManager, inviter, invitee);
    }

    private static Task InviteAsync(IGuildManager guildManager, IPlayerEntity inviter) =>
        new GuildInviteHandler(guildManager).ExecuteAsync(
            new GamePacketContext<GuildInviteIncoming>(new GuildInviteIncoming { InvitedPlayerId = 12 },
                inviter.Connection), TestContext.Current.CancellationToken);

    private static Task AnswerAsync(IGuildManager guildManager, IPlayerEntity invitee, bool join = true) =>
        new GuildInviteResponseHandler(guildManager).ExecuteAsync(
            new GamePacketContext<GuildInviteResponse>(new GuildInviteResponse { GuildId = 5, WantsToJoin = join },
                invitee.Connection), TestContext.Current.CancellationToken);

    [Fact]
    public async Task GuildInvite_AllowedIsTrackedAndSentAsync()
    {
        var (guildManager, inviter, invitee) = InviteSetup(Guild(members: 3));

        await InviteAsync(guildManager, inviter);

        guildManager.Received(1).TrackInvite(2, 5, 1);
        invitee.Connection.Received(1).Send(Arg.Is<GuildInviteOutgoing>(p => p.GuildId == 5 && p.GuildName == "g"));
    }

    [Fact]
    public async Task GuildInvite_InviterInQuest_IsRefusedWithTheOriginalMessageAsync()
    {
        var (guildManager, inviter, invitee) = InviteSetup(Guild(members: 3));
        inviter.CurrentQuest.Returns(Substitute.For<IQuest>());

        await InviteAsync(guildManager, inviter);

        inviter.Connection.Received(1).Send(Arg.Is<ChatOutcoming>(c =>
            c.Message == "[Guild] O outro jogador não pode receber convites neste momento."));
        guildManager.DidNotReceive().TrackInvite(Arg.Any<uint>(), Arg.Any<uint>(), Arg.Any<uint>());
        invitee.Connection.DidNotReceive().Send(Arg.Any<GuildInviteOutgoing>());
    }

    [Fact]
    public async Task GuildInvite_InviteeInQuest_IsDroppedSilentlyAsync()
    {
        var (guildManager, inviter, invitee) = InviteSetup(Guild(members: 3));
        invitee.CurrentQuest.Returns(Substitute.For<IQuest>());

        await InviteAsync(guildManager, inviter);

        inviter.Connection.DidNotReceive().Send(Arg.Any<ChatOutcoming>());
        guildManager.DidNotReceive().TrackInvite(Arg.Any<uint>(), Arg.Any<uint>(), Arg.Any<uint>());
        invitee.Connection.DidNotReceive().Send(Arg.Any<GuildInviteOutgoing>());
    }

    [Theory]
    [InlineData(32, null, "[Guild] A guild já tem o número máximo de membros.")]
    [InlineData(3, 6u, "[Guild] O outro jogador já pertence a outra guild.")]
    public async Task GuildInvite_FullOrInviteeInAGuild_IsRefusedAsync(int members, uint? inviteeGuild,
        string message)
    {
        var (guildManager, inviter, invitee) = InviteSetup(Guild(members), inviteeGuild);

        await InviteAsync(guildManager, inviter);

        inviter.Connection.Received(1).Send(Arg.Is<ChatOutcoming>(c => c.Message == message));
        guildManager.DidNotReceive().TrackInvite(Arg.Any<uint>(), Arg.Any<uint>(), Arg.Any<uint>());
        invitee.Connection.DidNotReceive().Send(Arg.Any<GuildInviteOutgoing>());
    }

    [Fact]
    public async Task GuildInvite_AlreadyPending_SendsNothingAgainAsync()
    {
        var (guildManager, inviter, invitee) = InviteSetup(Guild(members: 3));
        guildManager.TrackInvite(2, 5, 1).Returns(false); // a live invite of this guild

        await InviteAsync(guildManager, inviter);

        invitee.Connection.DidNotReceive().Send(Arg.Any<GuildInviteOutgoing>());
        inviter.Connection.DidNotReceive().Send(Arg.Any<ChatOutcoming>());
    }

    [Fact]
    public async Task GuildInviteAccept_WithoutLiveInvite_IsIgnoredAsync()
    {
        var (guildManager, _, invitee) = InviteSetup(Guild(members: 3));
        guildManager.GetPendingInvite(2, 5).Returns((false, 0u)); // never sent, answered or expired

        await AnswerAsync(guildManager, invitee);

        await guildManager.DidNotReceive().GetGuildByIdAsync(Arg.Any<uint>(), Arg.Any<CancellationToken>());
        await guildManager.DidNotReceive().AddMemberAsync(Arg.Any<uint>(), Arg.Any<uint>(), Arg.Any<byte>(),
            Arg.Any<CancellationToken>());
        invitee.Connection.DidNotReceive().Send(Arg.Any<ChatOutcoming>());
    }

    [Fact]
    public async Task GuildInviteAccept_LastSlotTakenMeanwhile_IsRefusedAsFullAsync()
    {
        var (guildManager, _, invitee) = InviteSetup(Guild(members: 31));
        guildManager.GetPendingInvite(2, 5).Returns((true, 1u));
        guildManager.AddMemberAsync(5, 2, GuildConstants.DEFAULT_JOIN_RANK, Arg.Any<CancellationToken>())
            .Returns(false); // the count with the write saw the guild full

        await AnswerAsync(guildManager, invitee);

        invitee.Connection.Received(1)
            .Send(Arg.Is<ChatOutcoming>(c => c.Message == "[Guild] A guild já tem o número máximo de membros."));
        invitee.Player.GuildId.Should().BeNull();
    }

    [Fact]
    public async Task GuildInviteAccept_GuildFullMeanwhile_IsRefusedAndTheInviteGoneAsync()
    {
        var (guildManager, _, invitee) = InviteSetup(Guild(members: 32));
        guildManager.GetPendingInvite(2, 5).Returns((true, 1u));

        await AnswerAsync(guildManager, invitee);

        guildManager.Received(1).ClearInvite(2, 5);
        invitee.Connection.Received(1)
            .Send(Arg.Is<ChatOutcoming>(c => c.Message == "[Guild] A guild já tem o número máximo de membros."));
        await guildManager.DidNotReceive().AddMemberAsync(Arg.Any<uint>(), Arg.Any<uint>(), Arg.Any<byte>(),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task GuildInviteDecline_EndsTheInviteAndTellsNobodyAsync()
    {
        var (guildManager, inviter, invitee) = InviteSetup(Guild(members: 3));
        guildManager.GetPendingInvite(2, 5).Returns((true, 1u));

        await AnswerAsync(guildManager, invitee, join: false);

        guildManager.Received(1).ClearInvite(2, 5);
        inviter.Connection.DidNotReceive().Send(Arg.Any<ChatOutcoming>());
        invitee.Connection.DidNotReceive().Send(Arg.Any<ChatOutcoming>());
        await guildManager.DidNotReceive().AddMemberAsync(Arg.Any<uint>(), Arg.Any<uint>(), Arg.Any<byte>(),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public void GuildManager_InviteLivesTenSecondsOnePerGuild()
    {
        var time = new FakeTimeProvider();
        var guilds = new GuildManager(null!, Substitute.For<IGuildExperienceManager>(), time,
            Microsoft.Extensions.Options.Options.Create(new QuantumCore.Game.Extensions.GameOptions()));
        const uint invitee = 9_000_001; // the invites are static: an id no other test uses

        guilds.TrackInvite(invitee, 5, 1).Should().BeTrue();
        guilds.TrackInvite(invitee, 5, 2).Should().BeFalse("the first invite of this guild is still live");
        guilds.TrackInvite(invitee, 6, 3).Should().BeTrue("another guild may invite the same player");
        guilds.GetPendingInvite(invitee, 5).Should().Be((true, 1u));

        time.Advance(GuildConstants.INVITE_TIMEOUT - TimeSpan.FromMilliseconds(1));
        guilds.GetPendingInvite(invitee, 5).Exists.Should().BeTrue();
        time.Advance(TimeSpan.FromMilliseconds(1));
        guilds.GetPendingInvite(invitee, 5).Exists.Should().BeFalse("10 s without an answer");
        guilds.TrackInvite(invitee, 5, 2).Should().BeTrue("an expired invite is replaced");
        guilds.GetPendingInvite(invitee, 5).Should().Be((true, 2u));

        guilds.ClearInvite(invitee, 5);
        guilds.GetPendingInvite(invitee, 5).Exists.Should().BeFalse();
        guilds.GetPendingInvite(invitee, 6).Exists.Should().BeFalse("guild 6 invited at the start: expired too");
    }

    // S1-31: like the original, a player who left or disbanded a guild cannot join or create one for some days
    private const string INVITE_WITHDRAW = "[Guild] Quem saiu de uma guild há menos de 1 dia(s) não pode ser convidado.";
    private const string INVITE_DISBAND = "[Guild] Quem dissolveu uma guild há menos de 1 dia(s) não pode ser convidado.";

    [Theory]
    [InlineData(1, 0, INVITE_WITHDRAW)]
    [InlineData(0, 1, INVITE_DISBAND)]
    [InlineData(1, 1, INVITE_WITHDRAW)]
    public async Task GuildInvite_InviteePenalty_IsRefusedAsync(int withdrawDays, int disbandDays, string message)
    {
        var guildManager = Substitute.For<IGuildManager>();
        guildManager.HasPermissionAsync(Arg.Any<uint>(), GuildRankPermissions.ADD_MEMBER, Arg.Any<CancellationToken>())
            .Returns(true);
        guildManager.GetJoinPenaltyAsync(2, Arg.Any<CancellationToken>())
            .Returns(new GuildJoinPenalty(withdrawDays, disbandDays));
        guildManager.GetGuildByIdAsync(5, Arg.Any<CancellationToken>()).Returns(Guild(members: 0));
        var inviter = Player(pid: 1, vid: 11, guildId: 5);
        Player(pid: 2, vid: 12).Empire.Returns(EEmpire.SHINSOO);

        await new GuildInviteHandler(guildManager).ExecuteAsync(
            new GamePacketContext<GuildInviteIncoming>(new GuildInviteIncoming { InvitedPlayerId = 12 },
                inviter.Connection), TestContext.Current.CancellationToken);

        inviter.Connection.Received(1).Send(Arg.Is<ChatOutcoming>(c => c.Message == message));
        guildManager.DidNotReceive().TrackInvite(Arg.Any<uint>(), Arg.Any<uint>(), Arg.Any<uint>());
    }

    [Theory]
    [InlineData(1, 0, INVITE_WITHDRAW)]
    [InlineData(0, 1, INVITE_DISBAND)]
    public async Task GuildInviteAccept_Penalty_IsRefusedAsync(int withdrawDays, int disbandDays, string message)
    {
        var guildManager = Substitute.For<IGuildManager>();
        guildManager.GetGuildByIdAsync(5, Arg.Any<CancellationToken>())
            .Returns(new GuildData { Id = 5, Name = "g", MaxMemberCount = 32, Members = [] });
        guildManager.GetPendingInvite(2, 5).Returns((true, 1u));
        guildManager.GetJoinPenaltyAsync(2, Arg.Any<CancellationToken>())
            .Returns(new GuildJoinPenalty(withdrawDays, disbandDays));
        var invitee = Player(pid: 2, vid: 12);

        await new GuildInviteResponseHandler(guildManager).ExecuteAsync(
            new GamePacketContext<GuildInviteResponse>(new GuildInviteResponse { GuildId = 5, WantsToJoin = true },
                invitee.Connection), TestContext.Current.CancellationToken);

        invitee.Connection.Received(1).Send(Arg.Is<ChatOutcoming>(c => c.Message == message));
        await guildManager.DidNotReceive().AddMemberAsync(Arg.Any<uint>(), Arg.Any<uint>(), Arg.Any<byte>(),
            Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(0, 1, "[Guild] After disbanding a guild, you cannot create a new one for 1 days.")]
    [InlineData(1, 1, "[Guild] After disbanding a guild, you cannot create a new one for 1 days.")]
    [InlineData(1, 0, "[Guild] After leaving a guild, you cannot create a new one for 1 days.")]
    public async Task GuildCreate_Penalty_IsRefusedAsync(int withdrawDays, int disbandDays, string message)
    {
        var guildManager = Substitute.For<IGuildManager>();
        guildManager.GetJoinPenaltyAsync(2, Arg.Any<CancellationToken>())
            .Returns(new GuildJoinPenalty(withdrawDays, disbandDays));
        var player = Player(pid: 2, vid: 12);

        await new GuildCreateCommand(guildManager).ExecuteAsync(
            new CommandContext<GuildCreateCommandOptions>(player, new GuildCreateCommandOptions { Name = "guild" }));

        player.Connection.Received(1).Send(Arg.Is<ChatOutcoming>(c => c.Message == message));
        await guildManager.DidNotReceive().CreateGuildAsync(Arg.Any<string>(), Arg.Any<uint>(),
            Arg.Any<CancellationToken>());
    }

    /// <summary>Another create took the name in between (the database's unique index decided): same answer</summary>
    [Fact]
    public async Task GuildCreate_NameTakenByARacingCreate_AnswersNameInUseAsync()
    {
        var guildManager = Substitute.For<IGuildManager>();
        guildManager.GetJoinPenaltyAsync(2, Arg.Any<CancellationToken>()).Returns(new GuildJoinPenalty(0, 0));
        guildManager.CreateGuildAsync("Lobos", 2, Arg.Any<CancellationToken>()).ThrowsAsync(new NameInUseException());
        var player = Player(pid: 2, vid: 12);

        await new GuildCreateCommand(guildManager).ExecuteAsync(
            new CommandContext<GuildCreateCommandOptions>(player, new GuildCreateCommandOptions { Name = "Lobos" }));

        player.Connection.Received(1).Send(Arg.Is<ChatOutcoming>(c => c.Message == "Guild name already in use"));
        player.Connection.DidNotReceive().Send(Arg.Any<GuildName>());
    }
}
