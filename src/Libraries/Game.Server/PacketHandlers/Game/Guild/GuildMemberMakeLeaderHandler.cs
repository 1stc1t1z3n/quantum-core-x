using QuantumCore.API;
using QuantumCore.API.Game.Guild;
using QuantumCore.API.Packets.Guild;
using QuantumCore.API.PluginTypes;
using QuantumCore.Game.Extensions;

namespace QuantumCore.Game.PacketHandlers.Game.Guild;

public class GuildMemberMakeLeaderHandler : IGamePacketHandler<GuildMemberMakeLeaderPacket>
{
    private readonly IGuildManager _guildManager;

    public GuildMemberMakeLeaderHandler(IGuildManager guildManager)
    {
        _guildManager = guildManager;
    }

    public async Task ExecuteAsync(GamePacketContext<GuildMemberMakeLeaderPacket> ctx,
        CancellationToken token = default)
    {
        var guildId = ctx.Connection.Player!.Player.GuildId;
        if (guildId is null)
        {
            ctx.Connection.Player.SendChatInfo("You are not in a guild.");
            return;
        }

        var playerId = ctx.Connection.Player.Player.Id;
        if (!await _guildManager.IsLeaderAsync(playerId, token))
        {
            ctx.Connection.Player.SendChatInfo("You don't have permission to set a leader.");
            return;
        }

        var targetPlayerId = ctx.Packet.PlayerId;
        var guild = await _guildManager.GetGuildByIdAsync(guildId.Value, token);
        if (guild!.OwnerId == targetPlayerId)
        {
            ctx.Connection.Player.SendChatInfo("You can't modify the leader state of the guild owner.");
            return;
        }

        // the target must belong to the requester's guild, else a leader of A could edit guild B (SEC-51)
        var isLeader = ctx.Packet.IsLeader;
        if (guild.Members.All(x => x.Id != targetPlayerId) ||
            !await _guildManager.SetLeaderAsync(guildId.Value, targetPlayerId, isLeader, token))
        {
            ctx.Connection.Player.SendChatInfo("The target is not a member of your guild.");
            return;
        }
        var members = ctx.Connection.Player.Map!.World.GetGuildMembers(guildId.Value);
        foreach (var member in members)
        {
            member.Connection.Send(new GuildMemberLeaderChangePacket
            {
                PlayerId = targetPlayerId, IsLeader = isLeader
            });
        }
    }
}
