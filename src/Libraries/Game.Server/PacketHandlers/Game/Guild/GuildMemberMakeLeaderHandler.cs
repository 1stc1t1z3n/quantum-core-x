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
            ctx.Connection.Player.SendChatInfo("[Guild] Não pertences a nenhuma guild.");
            return;
        }

        var playerId = ctx.Connection.Player.Player.Id;
        if (!await _guildManager.IsLeaderAsync(playerId, token))
        {
            ctx.Connection.Player.SendChatInfo("[Guild] Não tens permissão para nomear um líder.");
            return;
        }

        var targetPlayerId = ctx.Packet.PlayerId;
        var guild = await _guildManager.GetGuildByIdAsync(guildId.Value, token);
        if (guild!.OwnerId == targetPlayerId)
        {
            ctx.Connection.Player.SendChatInfo("[Guild] Não podes alterar o estado de líder do dono da guild.");
            return;
        }

        // the target must belong to the requester's guild, else a leader of A could edit guild B (SEC-51)
        var isLeader = ctx.Packet.IsLeader;
        if (guild.Members.All(x => x.Id != targetPlayerId) ||
            !await _guildManager.SetLeaderAsync(guildId.Value, targetPlayerId, isLeader, token))
        {
            ctx.Connection.Player.SendChatInfo("[Guild] Esse jogador não é membro da tua guild.");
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
