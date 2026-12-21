using Microsoft.Extensions.Logging;
using QuantumCore.API;
using QuantumCore.API.Game.Types;
using QuantumCore.API.Game.World;
using QuantumCore.API.Packets;
using QuantumCore.API.PluginTypes;
using QuantumCore.Auth.Persistence;
using QuantumCore.Game.World.Entities;

namespace QuantumCore.Game.PacketHandlers.Game;

public class ChatIncomingHandler : IGamePacketHandler<ChatIncoming>
{
    private readonly ICommandManager _commandManager;
    private readonly IChatManager _chatManager;
    private readonly ILogger<ChatIncomingHandler> _logger;
    private readonly IItemManager _itemManager;
    private readonly ISanctionService? _sanctions;
    private readonly TimeProvider _time;

    public ChatIncomingHandler(ICommandManager commandManager, IChatManager chatManager,
        ILogger<ChatIncomingHandler> logger, IItemManager itemManager, ISanctionService? sanctions = null,
        TimeProvider? time = null)
    {
        _commandManager = commandManager;
        _chatManager = chatManager;
        _logger = logger;
        _itemManager = itemManager;
        _sanctions = sanctions;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>The original's ProcessTextTag, after the commands: colour needs a link, a link a prism</summary>
    private async Task<bool> PaidAsync(IPlayerEntity player, string text)
    {
        if (player is not PlayerEntity entity || await ChatTags.PayAsync(entity, text)) return true;

        player.SendChatInfo(ChatTags.Needed(_itemManager));
        return false;
    }

    public async Task ExecuteAsync(GamePacketContext<ChatIncoming> ctx, CancellationToken token = default)
    {
        if (ctx.Connection.Player is null)
        {
            _logger.LogCritical("Player is not set on connection. This must never happen");
            ctx.Connection.Close();
            return;
        }

        var text = PlayerText.Clean(ctx.Packet.Message);
        if (ctx.Packet.MessageType == ChatMessageType.NORMAL && text.StartsWith('/'))
        {
            await _commandManager.HandleAsync(ctx.Connection, text);
            return;
        }

        // S2-10: the lines count after the commands, as the original's CHAT_HACK counter, the empty ones too
        var entity = ctx.Connection.Player as PlayerEntity;
        if (entity is not null && !entity.AllowChat()) return;
        if (entity?.IsChatBlocked(withTimeLeft: true) == true) return; // after the counter, as the original

        // S2-50: a mute on the account. Read from the sanctions the first time and again when the message says it changed
        if (entity is not null && _sanctions is not null && ctx.Connection.AccountId is { } accountId)
        {
            if (!entity.Mute.Loaded) entity.Mute.Set(await _sanctions.GetMuteAsync(accountId, token));
            if (entity.Mute.IsMuted(_time.GetUtcNow().UtcDateTime, out var secondsLeft))
            {
                entity.SendChatInfo(PlayerEntity.ChatBlockMessage(secondsLeft));
                return;
            }
        }

        if (string.IsNullOrWhiteSpace(text)) return; // only control characters (or spaces): nothing to say

        if (ctx.Packet.MessageType == ChatMessageType.NORMAL)
        {
            if (await PaidAsync(ctx.Connection.Player, text))
            {
                var message = ctx.Connection.Player.Name + ": " + text;

                _chatManager.Talk(ctx.Connection.Player, message);
            }
        }

        // The level and the cooldown before the prisms: the original takes them for a shout it then refuses
        if (ctx.Packet.MessageType == ChatMessageType.SHOUT && entity?.CanShout() != false &&
            await PaidAsync(ctx.Connection.Player, text))
        {
            entity?.Shouted();
            var message = ctx.Connection.Player.Name + ": " + text;

            await _chatManager.ShoutAsync(message);
        }
    }
}