using Microsoft.Extensions.Logging;
using QuantumCore.API;
using QuantumCore.API.Packets.Quest;
using QuantumCore.API.PluginTypes;

namespace QuantumCore.Game.PacketHandlers.Game;

/// <summary>
/// Quest letters (CG 66). Registered so a click on a letter no longer closes the connection (unknown header);
/// ignored until the quest letters exist (QM-06).
/// </summary>
public class ScriptButtonHandler : IGamePacketHandler<ScriptButton>
{
    private readonly ILogger<ScriptButtonHandler> _logger;

    public ScriptButtonHandler(ILogger<ScriptButtonHandler> logger)
    {
        _logger = logger;
    }

    public Task ExecuteAsync(GamePacketContext<ScriptButton> ctx, CancellationToken token = default)
    {
        _logger.LogDebug("Ignored quest letter button {Index}", ctx.Packet.Index);
        return Task.CompletedTask;
    }
}
