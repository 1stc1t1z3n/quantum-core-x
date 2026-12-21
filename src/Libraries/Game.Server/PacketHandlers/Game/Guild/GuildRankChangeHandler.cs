using QuantumCore.API;
using QuantumCore.API.Game.Guild;
using QuantumCore.API.Packets.Guild;
using QuantumCore.API.PluginTypes;
using QuantumCore.Game.Extensions;

namespace QuantumCore.Game.PacketHandlers.Game.Guild;

public class GuildRankChangeHandler : IGamePacketHandler<GuildRankChangePacket>
{
    private readonly IGuildManager _guildManager;

    public GuildRankChangeHandler(IGuildManager guildManager)
    {
        _guildManager = guildManager;
    }

    public async Task ExecuteAsync(GamePacketContext<GuildRankChangePacket> ctx, CancellationToken token = default)
    {
        if (ctx.Connection.Player!.Player.GuildId is null)
        {
            ctx.Connection.Player.SendChatInfo("[Guild] Não pertences a nenhuma guild.");
            return;
        }

        if (!await _guildManager.IsLeaderAsync(ctx.Connection.Player!.Player.Id, token))
        {
            ctx.Connection.Player.SendChatInfo("[Guild] Não tens permissão para alterar um cargo.");
            return;
        }
        else if (ctx.Packet.Position == GuildConstants.LEADER_RANK_POSITION)
        {
            ctx.Connection.Player.SendChatInfo("[Guild] Não podes alterar as permissões do líder da guild.");
            return;
        }

        var guildId = ctx.Connection.Player!.Player.GuildId.Value;
        await _guildManager.ChangePermissionAsync(guildId, ctx.Packet.Position, ctx.Packet.Permission, token);

        foreach (var member in ctx.Connection.Player!.Map!.World.GetGuildMembers(guildId))
            member.Connection.SendGuildRankPermissions(ctx.Packet.Position, ctx.Packet.Permission);
    }
}
