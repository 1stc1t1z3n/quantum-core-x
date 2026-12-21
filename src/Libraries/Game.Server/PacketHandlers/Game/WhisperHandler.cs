using Microsoft.Extensions.Logging;
using QuantumCore.API;
using QuantumCore.API.Packets;
using QuantumCore.API.PluginTypes;
using QuantumCore.Game.World.Entities;

namespace QuantumCore.Game.PacketHandlers.Game;

public class WhisperHandler : IGamePacketHandler<WhisperIncoming>
{
    private readonly ILogger<WhisperHandler> _logger;
    private readonly IItemManager _itemManager;
    private readonly ISanctionService? _sanctions;
    private readonly TimeProvider _time;

    public WhisperHandler(ILogger<WhisperHandler> logger, IItemManager itemManager, ISanctionService? sanctions = null,
        TimeProvider? time = null)
    {
        _logger = logger;
        _itemManager = itemManager;
        _sanctions = sanctions;
        _time = time ?? TimeProvider.System;
    }

    public async Task ExecuteAsync(GamePacketContext<WhisperIncoming> ctx, CancellationToken token = default)
    {
        var sender = ctx.Connection.Player;
        if (sender is null) return;
        var counted = sender as PlayerEntity;
        if (counted?.AllowWhisper() == false) return; // the original's PMCounter, its own and not the chat lines'
        if (counted?.IsChatBlocked(withTimeLeft: false) == true) return; // as the original: before it counts
        if (counted is not null && await AccountMute.BlocksAsync(counted, _sanctions, _time, _logger, token)) return; // S2-50

        // case-insensitive, as the original's FindPC
        var target = sender.Map!.World.GetPlayer(ctx.Packet.NameTo);
        if (target == sender) return; // as the original: nothing, and it does not count
        counted?.Whispered(); // even to a name that is not online, as there
        var message = PlayerText.Clean(ctx.Packet.Message); // #184 review: not for the ones to oneself

        if (target is null)
        {
            sender.Connection.Send(new WhisperOutcoming
            {
                Type = WhisperType.UNKNOWN_RECIPIENT,
                NameFrom = ctx.Packet.NameTo,
                Message = ""
            });
            _logger.LogDebug("Player tried to send a message to {Target}, but it does not exist", ctx.Packet.NameTo);
            return;
        }

        // The original's ProcessTextTag: refused as a whisper error from the target's name
        if (sender is PlayerEntity entity && !await ChatTags.PayAsync(entity, message))
        {
            sender.Connection.Send(new WhisperOutcoming
            {
                Type = WhisperType.ERROR, NameFrom = ctx.Packet.NameTo, Message = ChatTags.Needed(_itemManager)
            });
            return;
        }

        if (string.IsNullOrWhiteSpace(message)) return; // as the original (buflen > 0): nothing to whisper

        target.Connection.Send(new WhisperOutcoming
        {
            Type = WhisperType.CHAT,
            NameFrom = sender.Name,
            Message = message
        });
        _logger.LogDebug("Player sent a message to {Target}", ctx.Packet.NameTo);
    }
}