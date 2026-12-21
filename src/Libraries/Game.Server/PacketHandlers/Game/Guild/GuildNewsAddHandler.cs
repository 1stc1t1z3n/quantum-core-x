using Microsoft.Extensions.Logging;
using QuantumCore.API;
using QuantumCore.API.Game.Guild;
using QuantumCore.API.Game.Types.Guild;
using QuantumCore.API.Packets.Guild;
using QuantumCore.API.PluginTypes;
using QuantumCore.Game.Extensions;

namespace QuantumCore.Game.PacketHandlers.Game.Guild;

public class GuildNewsAddHandler : IGamePacketHandler<GuildNewsAddPacket>
{
    private readonly ILogger<GuildNewsAddHandler> _logger;
    private readonly IGuildManager _guildManager;

    public GuildNewsAddHandler(ILogger<GuildNewsAddHandler> logger, IGuildManager guildManager)
    {
        _logger = logger;
        _guildManager = guildManager;
    }

    public async Task ExecuteAsync(GamePacketContext<GuildNewsAddPacket> ctx, CancellationToken token = default)
    {
        if (ctx.Packet.Message.Length > GuildConstants.NEWS_MESSAGE_MAX_LENGTH)
        {
            _logger.LogWarning("Received a guild message that is too long: {Message}", ctx.Packet.Message);
            ctx.Connection.Close(); // equal behaviour as original implementation
            return;
        }

        var player = ctx.Connection.Player!.Player;
        var guildId = player.GuildId;
        if (guildId is null)
        {
            _logger.LogWarning("Player tried to post a message when he has no guild: {Player}", player.Id);
            ctx.Connection.Close(); // equal behaviour as original implementation
            return;
        }

        if (!await _guildManager.HasPermissionAsync(player.Id, GuildRankPermissions.MODIFY_NEWS, token))
        {
            ctx.Connection.Player.SendChatInfo("[Guild] Não tens permissão para criar notícias da guild.");
            return;
        }

        _logger.LogDebug("Received new guild news: {Value}", ctx.Packet.Message);
        var message = PlayerText.Clean(ctx.Packet.Message);
        if (message.Length == 0) return; // as the original's AddComment: no empty news
        await _guildManager.CreateNewsAsync(guildId.Value, message, player.Id, token);
        var news = await _guildManager.GetGuildNewsAsync(guildId.Value, token);
        ctx.Connection.SendGuildNews(news);
    }
}