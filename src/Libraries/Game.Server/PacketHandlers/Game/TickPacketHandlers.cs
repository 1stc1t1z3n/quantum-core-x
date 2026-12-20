using Microsoft.Extensions.Logging;
using QuantumCore.API;
using QuantumCore.API.Packets;
using QuantumCore.Game.World.Entities;
using QuantumCore.Networking;

namespace QuantumCore.Game.PacketHandlers.Game;

/// <summary>
/// S1-60 (ADR-001): the packets a player's connection hands to the tick (<see cref="PlayerInbox"/>), and what runs
/// them there: movement (step 1) and combat (step 2, the bow too). Their order is the client's: a move and the attack after it
/// run in that order, so the attack sees the position the client had.
/// </summary>
internal sealed class TickPacketHandlers(
    ILogger<CharacterMoveHandler> moveLogger,
    ILogger<AttackHandler> attackLogger,
    ILogger<UseSkillHandler> skillLogger,
    ILogger<TargetChangeHandler> targetLogger,
    ILogger<SyncPositionHandler> syncLogger,
    PvpManager pvp)
{
    /// <summary>The packet goes to the tick instead of its handler</summary>
    public static bool RunsOnTheTick(IPacketSerializable packet) =>
        packet is CharacterMove or Attack or PlayerUseSkill or TargetChange or SyncPosition or FlyTargeting or
            AddFlyTargeting or Shoot;

    /// <summary>Tick only. A placement (no packet) is the caller's.</summary>
    public void Apply(IGameConnection connection, IPacketSerializable packet)
    {
        switch (packet)
        {
            case CharacterMove move:
                CharacterMoveHandler.Apply(connection, move, moveLogger);
                break;
            case Attack attack:
                AttackHandler.Apply(connection, attack, attackLogger, pvp);
                break;
            case PlayerUseSkill skill:
                UseSkillHandler.Apply(connection, skill, skillLogger);
                break;
            case TargetChange target:
                TargetChangeHandler.Apply(connection, target, targetLogger);
                break;
            case FlyTargeting fly:
                FlyTargetingHandler.Apply(connection, fly);
                break;
            case AddFlyTargeting fly:
                AddFlyTargetingHandler.Apply(connection, fly);
                break;
            case Shoot shoot:
                ShootHandler.Apply(connection, shoot, pvp);
                break;
            case SyncPosition sync:
                SyncPositionHandler.Apply(connection, sync, syncLogger, pvp);
                break;
        }
    }

    /// <summary>Off the tick when this runs on it (see <see cref="PlayerEntity.CloseConnection"/>)</summary>
    public static void Close(IGameConnection connection)
    {
        if (connection.Player is PlayerEntity player) player.CloseConnection();
        else connection.Close();
    }
}
