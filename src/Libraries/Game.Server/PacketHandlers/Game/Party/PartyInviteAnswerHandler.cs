using QuantumCore.API;
using QuantumCore.API.Game.Party;
using QuantumCore.API.PluginTypes;
using QuantumCore.Game.Extensions;
using QuantumCore.API.Packets.Party;

namespace QuantumCore.Game.PacketHandlers.Game.Party;

public class PartyInviteAnswerHandler : IGamePacketHandler<PartyInviteAnswer>
{
    private readonly IPartyManager _partyManager;

    public PartyInviteAnswerHandler(IPartyManager partyManager)
    {
        _partyManager = partyManager;
    }

    public Task ExecuteAsync(GamePacketContext<PartyInviteAnswer> ctx, CancellationToken token = default)
    {
        var invitee = ctx.Connection.Player;
        if (invitee is null) return Task.CompletedTask;

        // The client answers with the leader's VID (it got it in PartyInvite); pending invites are kept by PID
        var world = invitee.Map!.World;
        var leader = world.GetPlayerById(ctx.Packet.LeaderVid);
        if (leader is null)
        {
            invitee.SendChatInfo("<Grupo> Não foi possível encontrar quem te convidou.");
            return Task.CompletedTask;
        }

        // Not invited, or the invite is older than 10 s
        if (!_partyManager.TakePendingInvite(invitee.Player.Id, leader.Player.Id)) return Task.CompletedTask;

        if (ctx.Packet.Accept == 0)
        {
            leader.SendChatInfo(PartyRules.DeclinedMessage(invitee.Player.Name));
            return Task.CompletedTask;
        }

        var leaderParty = _partyManager.GetPartyByMemberId(leader.Player.Id);
        if (leaderParty is not null && leaderParty.LeaderId != leader.Player.Id)
        {
            leader.SendChatInfo("<Grupo> Só o líder pode convidar membros para o grupo.");
            return Task.CompletedTask;
        }

        PartyData? party = null;
        var created = false;
        var error = PartyRules.CheckJoin(leader, invitee, _partyManager);
        if (error == PartyJoinError.None)
        {
            // Join re-checks "already in a party" and "full" under the lock, in case another answer got there first
            party = _partyManager.Join(leader.Player.Id, leader.Player.Name, invitee.Player.Id, invitee.Player.Name,
                out created);
            if (party is null) error = PartyJoinError.AlreadyInParty;
        }

        switch (error)
        {
            case PartyJoinError.None:
                break;
            case PartyJoinError.LevelGap:
                invitee.SendChatInfo(PartyRules.LevelGapMessage);
                return Task.CompletedTask;
            case PartyJoinError.PartyFull:
                leader.SendChatInfo(PartyRules.FullMessage);
                invitee.SendChatInfo("<Grupo> O grupo está cheio, não te podes juntar.");
                return Task.CompletedTask;
            default:
                invitee.SendChatInfo("<Grupo> Não podes aceitar o convite para o grupo.");
                return Task.CompletedTask;
        }

        if (created)
        {
            PartyRules.Link(party!, leader, world);
        }
        else
        {
            leader.SendChatInfo($"<Grupo> {invitee.Player.Name} entrou no grupo.");
            invitee.SendChatInfo($"<Grupo> Entraste no grupo de {leader.Player.Name}.");
        }

        PartyRules.Link(party!, invitee, world);
        return Task.CompletedTask;
    }
}
