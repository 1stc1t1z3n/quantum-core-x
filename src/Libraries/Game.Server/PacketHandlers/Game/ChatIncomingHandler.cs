using Microsoft.Extensions.Logging;
using QuantumCore.API;
using QuantumCore.API.Game.Types;
using QuantumCore.API.Packets;
using QuantumCore.API.PluginTypes;

namespace QuantumCore.Game.PacketHandlers.Game;

public class ChatIncomingHandler : IGamePacketHandler<ChatIncoming>
{
    private readonly ICommandManager _commandManager;
    private readonly IChatManager _chatManager;
    private readonly ILogger<ChatIncomingHandler> _logger;

    public ChatIncomingHandler(ICommandManager commandManager, IChatManager chatManager,
        ILogger<ChatIncomingHandler> logger)
    {
        _commandManager = commandManager;
        _chatManager = chatManager;
        _logger = logger;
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
        if (text.Length == 0) return; // only control characters: nothing to say

        if (ctx.Packet.MessageType == ChatMessageType.NORMAL)
        {
            if (text.StartsWith('/'))
            {
                await _commandManager.HandleAsync(ctx.Connection, text);
            }
            else
            {
                var message = ctx.Connection.Player.Name + ": " + text;

                _chatManager.Talk(ctx.Connection.Player, message);
            }
        }

        if (ctx.Packet.MessageType == ChatMessageType.SHOUT)
        {
            // todo check 15 seconds cooldown
            var message = ctx.Connection.Player.Name + ": " + text;

            await _chatManager.ShoutAsync(message);
        }
    }
}