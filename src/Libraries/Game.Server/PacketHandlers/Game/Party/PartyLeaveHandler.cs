using QuantumCore.API;
using QuantumCore.API.Game.Party;
using QuantumCore.API.PluginTypes;
using QuantumCore.Game.Extensions;
using QuantumCore.API.Packets.Party;

namespace QuantumCore.Game.PacketHandlers.Game.Party;

public class PartyLeaveHandler : IGamePacketHandler<PartyLeave>
{
    private readonly IPartyManager _partyManager;

    public PartyLeaveHandler(IPartyManager partyManager)
    {
        _partyManager = partyManager;
    }

    public Task ExecuteAsync(GamePacketContext<PartyLeave> ctx, CancellationToken token = default)
    {
        var requester = ctx.Connection.Player;
        if (requester is null) return Task.CompletedTask;

        var party = _partyManager.GetPartyByMemberId(requester.Player.Id);
        if (party is null) return Task.CompletedTask;

        // ponytail: the original forbids leaving and kicking inside a dungeon; add it when dungeons exist

        // Pid == 0 means self-leave; otherwise it's a kick (leader only)
        var targetId = ctx.Packet.Pid == 0 ? requester.Player.Id : ctx.Packet.Pid;
        if (targetId != requester.Player.Id && party.LeaderId != requester.Player.Id)
        {
            requester.SendChatInfo("<Party> You cannot remove other members from the party.");
            return Task.CompletedTask;
        }

        // Disbands when the leader leaves or only 2 were left; does nothing if the target is not in this party
        var (before, disbanded) = _partyManager.RemoveMember(party, targetId);
        if (before.Count == 0) return Task.CompletedTask;

        var world = requester.Map!.World;
        if (!disbanded)
        {
            world.GetPlayerByPid(targetId)?.SendChatInfo(targetId == requester.Player.Id
                ? "<Party> You left the party."
                : "<Party> You have been kicked from the party.");
        }

        PartyRules.NotifyRemoval(before, disbanded, targetId, world);
        return Task.CompletedTask;
    }
}
