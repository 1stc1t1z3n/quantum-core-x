using QuantumCore.API;
using QuantumCore.API.Game.Party;
using QuantumCore.API.PluginTypes;
using QuantumCore.Game.Extensions;
using QuantumCore.API.Packets.Party;

namespace QuantumCore.Game.PacketHandlers.Game.Party;

public class PartyInviteHandler : IGamePacketHandler<PartyInviteRequest>
{
    private readonly IPartyManager _partyManager;

    public PartyInviteHandler(IPartyManager partyManager)
    {
        _partyManager = partyManager;
    }

    public Task ExecuteAsync(GamePacketContext<PartyInviteRequest> ctx, CancellationToken token = default)
    {
        var inviter = ctx.Connection.Player;
        if (inviter is null) return Task.CompletedTask;

        var target = inviter.Map!.World.GetPlayerById(ctx.Packet.Vid);
        if (target is null)
        {
            inviter.SendChatInfo("Player not found.");
            return Task.CompletedTask;
        }

        if (target.Player.Id == inviter.Player.Id) return Task.CompletedTask;

        var inviterParty = _partyManager.GetPartyByMemberId(inviter.Player.Id);
        if (inviterParty is not null && inviterParty.LeaderId != inviter.Player.Id)
        {
            inviter.SendChatInfo("<Party> You do not have permission to invite party members.");
            return Task.CompletedTask;
        }

        // ponytail: the original also refuses when the target blocks party invites; add it with the messenger block list
        var error = PartyRules.CheckJoin(inviter, target, _partyManager);
        if (error != PartyJoinError.None)
        {
            inviter.SendChatInfo(error switch
            {
                PartyJoinError.DifferentEmpire => "<Party> You cannot form a party with another empire.",
                PartyJoinError.LevelGap => "<Party> You can only invite players within -30 ~ +30 levels.",
                PartyJoinError.AlreadyInParty => $"<Party> {target.Player.Name} is already in a party.",
                _ => "<Party> You cannot invite any more party members."
            });
            return Task.CompletedTask;
        }

        // An invite that is still pending is not sent again (no spam)
        if (!_partyManager.TryAddPendingInvite(target.Player.Id, inviter.Player.Id)) return Task.CompletedTask;

        target.Connection.Send(new PartyInvite { LeaderVid = inviter.Vid });
        return Task.CompletedTask;
    }
}
