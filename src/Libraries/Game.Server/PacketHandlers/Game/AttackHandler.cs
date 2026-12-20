using Microsoft.Extensions.Logging;
using QuantumCore.API;
using QuantumCore.API.Game.World;
using QuantumCore.API.Packets;
using QuantumCore.API.PluginTypes;

namespace QuantumCore.Game.PacketHandlers.Game;

public class AttackHandler : IGamePacketHandler<Attack>
{
    private readonly ILogger<AttackHandler> _logger;
    private readonly PvpManager _pvp;

    public AttackHandler(ILogger<AttackHandler> logger, PvpManager pvp)
    {
        _logger = logger;
        _pvp = pvp;
    }

    public Task ExecuteAsync(GamePacketContext<Attack> ctx, CancellationToken token = default)
    {
        Apply(ctx.Connection, ctx.Packet, _logger, _pvp);
        return Task.CompletedTask;
    }

    /// <summary>On the tick once it runs (S1-60, see <see cref="TickPacketHandlers"/>), here otherwise</summary>
    internal static void Apply(IGameConnection connection, Attack packet, ILogger logger, PvpManager pvp)
    {
        var ctx = (Connection: connection, Packet: packet);
        var attacker = ctx.Connection.Player;
        if (attacker is null)
        {
            logger.LogWarning("Attack without having a player instance");
            TickPacketHandlers.Close(ctx.Connection);
            return;
        }

        var entity = attacker.Map?.GetEntity(ctx.Packet.Vid);
        if (entity is null)
        {
            return;
        }

        if (entity is IPlayerEntity victim && !pvp.CanAttack(attacker, victim))
        {
            // PlayerEntity.Damage refuses the hit anyway; this only keeps a refused hit out of the attack broadcast
            return;
        }

        if (logger.IsEnabled(LogLevel.Debug))
        {
            logger.LogDebug("Attack from {Attacker} with type {SkillMotion} target {TargetId}", attacker.Name,
                ctx.Packet.SkillMotion, ctx.Packet.Vid);
        }

        attacker.Attack(entity);

        // Broadcast attack sync data to nearby clients so they can update the
        // victim's push position in real time instead of waiting for SYNC_POSITION.
        var broadcast = new AttackBroadcast
        {
            AttackerVid   = attacker.Vid,
            VictimVid     = ctx.Packet.Vid,
            Packet        = ctx.Packet.Packet,
            DestX         = ctx.Packet.DestX,
            DestY         = ctx.Packet.DestY,
            SyncDestX     = ctx.Packet.SyncDestX,
            SyncDestY     = ctx.Packet.SyncDestY,
            BlendDuration = ctx.Packet.BlendDuration,
        };

        foreach (var nearby in attacker.NearbyEntities)
        {
            if (nearby is IPlayerEntity player)
            {
                player.Connection.Send(broadcast);
            }
        }
    }
}
