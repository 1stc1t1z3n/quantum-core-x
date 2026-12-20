using QuantumCore.API;
using QuantumCore.API.Game.Party;
using QuantumCore.API.PluginTypes;
using QuantumCore.Core.Event;
using QuantumCore.Game.Extensions;
using QuantumCore.API.Packets.Party;

namespace QuantumCore.Game.PacketHandlers.Game.Party;

public class PartyInviteHandler : IGamePacketHandler<PartyInviteRequest>
{
    private readonly IPartyManager _partyManager;
    private readonly EventSystem _events;

    public PartyInviteHandler(IPartyManager partyManager, EventSystem events)
    {
        _partyManager = partyManager;
        _events = events;
    }

    public Task ExecuteAsync(GamePacketContext<PartyInviteRequest> ctx, CancellationToken token = default)
    {
        var inviter = ctx.Connection.Player;
        if (inviter is null) return Task.CompletedTask;

        var world = inviter.Map!.World;
        var target = world.GetPlayerById(ctx.Packet.Vid);
        if (target is null)
        {
            inviter.SendChatInfo("<Grupo> Jogador não encontrado.");
            return Task.CompletedTask;
        }

        if (target.Player.Id == inviter.Player.Id) return Task.CompletedTask;

        var inviterParty = _partyManager.GetPartyByMemberId(inviter.Player.Id);
        if (inviterParty is not null && inviterParty.LeaderId != inviter.Player.Id)
        {
            inviter.SendChatInfo("<Grupo> Só o líder pode convidar membros para o grupo.");
            return Task.CompletedTask;
        }

        // ponytail: the original also refuses when the target blocks party invites; add it with the messenger block list
        var error = PartyRules.CheckJoin(inviter, target, _partyManager);
        if (error != PartyJoinError.None)
        {
            inviter.SendChatInfo(error switch
            {
                PartyJoinError.DifferentEmpire => "<Grupo> Não podes formar um grupo com jogadores de outro reino.",
                PartyJoinError.LevelGap => PartyRules.LevelGapMessage,
                PartyJoinError.AlreadyInParty => $"<Grupo> {target.Player.Name} já está num grupo.",
                _ => PartyRules.FullMessage
            });
            return Task.CompletedTask;
        }

        // An invite that is still pending is not sent again (no spam)
        uint inviteeId = target.Player.Id, leaderId = inviter.Player.Id;
        if (!_partyManager.TryAddPendingInvite(inviteeId, leaderId, out var invite)) return Task.CompletedTask;

        // Like the original's party_invite_event: after 10 s without an answer the leader is told it was declined.
        // Runs in the tick and handles only this invite: answered or replaced, the timer ends (no pile-up of timers).
        var name = target.Player.Name;
        _events.EnqueueEvent(() =>
        {
            var left = _partyManager.ExpireInvite(inviteeId, leaderId, invite);
            if (left == TimeSpan.Zero) world.GetPlayerByPid(leaderId)?.SendChatInfo(PartyRules.DeclinedMessage(name));
            return left ?? TimeSpan.Zero;
        }, PartyManager.InviteTimeout);

        target.Connection.Send(new PartyInvite { LeaderVid = inviter.Vid });
        return Task.CompletedTask;
    }
}
