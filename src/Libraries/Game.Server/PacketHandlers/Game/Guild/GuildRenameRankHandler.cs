using QuantumCore.API;
using QuantumCore.API.Game.Guild;
using QuantumCore.API.Packets.Guild;
using QuantumCore.API.PluginTypes;
using QuantumCore.Game.Extensions;

namespace QuantumCore.Game.PacketHandlers.Game.Guild;

public class GuildRenameRankHandler : IGamePacketHandler<GuildRenameRank>
{
    private readonly IGuildManager _guildManager;

    public GuildRenameRankHandler(IGuildManager guildManager)
    {
        _guildManager = guildManager;
    }

    public async Task ExecuteAsync(GamePacketContext<GuildRenameRank> ctx, CancellationToken token = default)
    {
        if (ctx.Connection.Player!.Player.GuildId is null)
        {
            ctx.Connection.Player.SendChatInfo("[Guild] Não pertences a nenhuma guild.");
            return;
        }

        if (!await _guildManager.IsLeaderAsync(ctx.Connection.Player.Player.Id, token))
        {
            ctx.Connection.Player.SendChatInfo("[Guild] Não tens permissão para mudar o nome de um cargo.");
            return;
        }

        if (ctx.Packet.Position == GuildConstants.LEADER_RANK_POSITION)
        {
            ctx.Connection.Player.SendChatInfo("[Guild] Não podes mudar o nome do cargo de líder da guild.");
            return;
        }

        var name = PlayerText.Clean(ctx.Packet.Name);
        if (string.IsNullOrWhiteSpace(name)) return; // no rank without a name

        var guildId = ctx.Connection.Player.Player.GuildId.Value;
        await _guildManager.RenameRankAsync(guildId, ctx.Packet.Position, name, token);
        var ranks = await _guildManager.GetRanksAsync(guildId, token);
        ctx.Connection.SendGuildRanks(ranks);
    }
}
