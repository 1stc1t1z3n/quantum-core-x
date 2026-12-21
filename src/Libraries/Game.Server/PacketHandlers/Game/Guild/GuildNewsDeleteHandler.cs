using QuantumCore.API;
using QuantumCore.API.Game.Guild;
using QuantumCore.API.Packets.Guild;
using QuantumCore.API.PluginTypes;
using QuantumCore.Game.Extensions;

namespace QuantumCore.Game.PacketHandlers.Game.Guild;

public class GuildNewsDeleteHandler : IGamePacketHandler<GuildNewsDelete>
{
    private readonly IGuildManager _guildManager;

    public GuildNewsDeleteHandler(IGuildManager guildManager)
    {
        _guildManager = guildManager;
    }

    public async Task ExecuteAsync(GamePacketContext<GuildNewsDelete> ctx, CancellationToken token = default)
    {
        var guildId = ctx.Connection.Player!.Player.GuildId;

        if (guildId is null)
        {
            ctx.Connection.Player.SendChatInfo("[Guild] Não pertences a nenhuma guild.");
            return;
        }

        // leaders delete any news of their guild, everyone else only their own (like the original)
        var playerId = ctx.Connection.Player.Player.Id;
        uint? authorId = await _guildManager.IsLeaderAsync(playerId, token) ? null : playerId;
        if (!await _guildManager.DeleteNewsAsync(guildId.Value, ctx.Packet.Id, authorId, token))
        {
            ctx.Connection.Player.SendChatInfo("[Guild] Esta mensagem não pode ser apagada.");
            return;
        }

        var news = await _guildManager.GetGuildNewsAsync(guildId.Value, token);
        ctx.Connection.SendGuildNews(news);
    }
}
