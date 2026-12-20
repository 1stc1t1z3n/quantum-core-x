using Microsoft.Extensions.Logging;
using QuantumCore.API;
using QuantumCore.API.Game.Types.Skills;
using QuantumCore.API.Packets;
using QuantumCore.API.PluginTypes;

namespace QuantumCore.Game.PacketHandlers.Game;

public class UseSkillHandler : IGamePacketHandler<PlayerUseSkill>
{
    private readonly ILogger<UseSkillHandler> _logger;

    public UseSkillHandler(ILogger<UseSkillHandler> logger)
    {
        _logger = logger;
    }

    public Task ExecuteAsync(GamePacketContext<PlayerUseSkill> ctx, CancellationToken token = default)
    {
        Apply(ctx.Connection, ctx.Packet, _logger);
        return Task.CompletedTask;
    }

    /// <summary>On the tick once it runs (S1-60, see <see cref="TickPacketHandlers"/>), here otherwise</summary>
    internal static void Apply(IGameConnection connection, PlayerUseSkill packet, ILogger logger)
    {
        var player = connection.Player;
        if (player is null) return;

        if (!Enum.IsDefined((ESkill)(byte)packet.SkillId))
        {
            if (logger.IsEnabled(LogLevel.Debug)) logger.LogDebug("Unknown skill id {SkillId}", packet.SkillId);
            return;
        }

        // the target the client aimed at, on the player's map (none, or not found: no distance to check)
        var target = packet.TargetVid == 0 ? null : player.Map?.GetEntity((uint)packet.TargetVid);
        player.Skills.UseActiveSkill((ESkill)(byte)packet.SkillId, target);
    }
}
