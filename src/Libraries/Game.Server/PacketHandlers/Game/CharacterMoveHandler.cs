using EnumsNET;
using Microsoft.Extensions.Logging;
using QuantumCore.API;
using QuantumCore.API.Game.Types;
using QuantumCore.API.Game.Types.Players;
using QuantumCore.API.Game.Types.Skills;
using QuantumCore.API.Packets;
using QuantumCore.API.PluginTypes;
using QuantumCore.Game.World.Entities;

namespace QuantumCore.Game.PacketHandlers.Game;

// The original reads and ignores moves in the login phase: the client can still send some right after a warp
[PacketPhase(EPhase.GAME, IgnoredIn = new[] { EPhase.LOGIN })]
public class CharacterMoveHandler : IGamePacketHandler<CharacterMove>
{
    private readonly ILogger<CharacterMoveHandler> _logger;

    private const byte MASK_SKILL_MOTION = (byte)CharacterMovementType.SKILL_FLAG - 1;

    public CharacterMoveHandler(ILogger<CharacterMoveHandler> logger)
    {
        _logger = logger;
    }

    public Task ExecuteAsync(GamePacketContext<CharacterMove> ctx, CancellationToken token = default)
    {
        Apply(ctx.Connection, ctx.Packet, _logger);
        return Task.CompletedTask;
    }

    /// <summary>
    /// The move itself. On the tick once it runs (S1-60: the connection queues the packet, see
    /// <see cref="QuantumCore.Game.World.Entities.PlayerInbox"/>), or here when no tick runs (unit tests).
    /// </summary>
    internal static void Apply(IGameConnection connection, CharacterMove packet, ILogger logger)
    {
        var ctx = (Connection: connection, Packet: packet);
        if (!ctx.Packet.MovementType.IsDefined() &&
            !ctx.Packet.MovementType.HasAnyFlags(CharacterMovementType.SKILL_FLAG))
        {
            logger.LogError("Received unknown movement type ({MovementType})", ctx.Packet.MovementType);
            Close(ctx.Connection);
            return;
        }

        if (ctx.Connection.Player is null)
        {
            logger.LogCritical("Cannot move player that does not exist. This is a programmatic failure");
            Close(ctx.Connection);
            return;
        }

        // S1-05: every movement type reports the client's position; a refused one is neither used nor sent on
        if (ctx.Connection.Player is PlayerEntity mover &&
            !mover.AcceptClientPosition(ctx.Packet.PositionX, ctx.Packet.PositionY))
        {
            return;
        }

        if (logger.IsEnabled(LogLevel.Debug))
        {
            // without the check the call boxes the enum into a new object[] on every move, logged or not
            logger.LogDebug("Received movement packet with type {MovementType}", ctx.Packet.MovementType);
        }

        if (ctx.Packet.MovementType == CharacterMovementType.MOVE)
        {
            ctx.Connection.Player.Rotation = ctx.Packet.Rotation * 5;
            ctx.Connection.Player.Goto(ctx.Packet.PositionX, ctx.Packet.PositionY, ctx.Connection.Server.Clock.Now);
        }
        else
        {
            if (ctx.Packet.MovementType is CharacterMovementType.ATTACK or CharacterMovementType.COMBO)
            {
                // todo: cancel mining if actually mining
                // todo: clears some affects (such as invisibility when attacking)
            }
            else if (ctx.Packet.MovementType.HasAnyFlags(CharacterMovementType.SKILL_FLAG))
            {
                var rawMotion = (byte)ctx.Packet.MovementType & MASK_SKILL_MOTION;
                var motion = (ESkill)rawMotion;

                if (!ctx.Connection.Player.IsUsableSkillMotion(motion))
                {
                    logger.LogError("Player is not allowed to use skill motion {SkillMotion}", motion);
                    Close(ctx.Connection);
                    return;
                }

                // todo: cancel mining if actually mining
            }
        }

        if (ctx.Packet.MovementType == CharacterMovementType.WAIT)
        {
            ctx.Connection.Player.Wait(ctx.Packet.PositionX, ctx.Packet.PositionY);
        }

        var movement = new CharacterMoveOut
        {
            MovementType = ctx.Packet.MovementType,
            Argument = ctx.Packet.Argument,
            Rotation = ctx.Packet.Rotation,
            Vid = ctx.Connection.Player.Vid,
            PositionX = ctx.Packet.PositionX,
            PositionY = ctx.Packet.PositionY,
            Time = ctx.Packet.Time,
            Duration = ctx.Packet.MovementType == CharacterMovementType.MOVE
                ? ctx.Connection.Player.MovementDuration
                : 0
        };

        foreach (var entity in ctx.Connection.Player.NearbyEntities)
        {
            if (entity is PlayerEntity player)
            {
                player.Connection.Send(movement);
            }
        }
    }
    /// <summary>Off the tick when this runs on it (see <see cref="PlayerEntity.CloseConnection"/>)</summary>
    private static void Close(IGameConnection connection)
    {
        if (connection.Player is PlayerEntity player) player.CloseConnection();
        else connection.Close();
    }
}
