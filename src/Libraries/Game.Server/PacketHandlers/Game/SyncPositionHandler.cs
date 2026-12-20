using System.Buffers.Binary;
using Microsoft.Extensions.Logging;
using QuantumCore.API;
using QuantumCore.API.Game.Types.Entities;
using QuantumCore.API.Game.Types.Monsters;
using QuantumCore.API.Packets;
using QuantumCore.API.PluginTypes;
using QuantumCore.Game.World.Entities;

namespace QuantumCore.Game.PacketHandlers.Game;

/// <summary>
/// S2-08: the client syncs the positions of the characters it pushed (knockback). Checked and sent on to the
/// players around, like the original's <c>CInputMain::SyncPosition</c> (input_main.cpp).
/// </summary>
public class SyncPositionHandler : IGamePacketHandler<SyncPosition>
{
    private const int ElementSize = 12; // DWORD dwVID, long lX, long lY
    private const int MaxElements = 16;
    private const int HackLimit = 20; // g_iSyncHackLimitCount
    private const double MaxOwnerDistance = 2500 + 1000; // in hundreds of units, fLimitDistWithSyncOwner
    private const double MaxSyncDistance = 25; // in hundreds of units
    private const int MaxOwnerTakeDistance = 250; // SetSyncOwner
    private static readonly TimeSpan MinSyncInterval = TimeSpan.FromMilliseconds(50); // g_lValidSyncInterval
    private static readonly TimeSpan OwnerKept = TimeSpan.FromSeconds(3); // IsSyncOwner

    /// <summary>How long after a hit its knockback may be synced (not in the original, see <see cref="PushedBy"/>)</summary>
    internal static readonly TimeSpan KnockbackWindow = TimeSpan.FromSeconds(1);

    private readonly ILogger<SyncPositionHandler> _logger;
    private readonly PvpManager _pvp;

    public SyncPositionHandler(ILogger<SyncPositionHandler> logger, PvpManager pvp)
    {
        _logger = logger;
        _pvp = pvp;
    }

    public Task ExecuteAsync(GamePacketContext<SyncPosition> ctx, CancellationToken token = default)
    {
        Apply(ctx.Connection, ctx.Packet, _logger, _pvp);
        return Task.CompletedTask;
    }

    /// <summary>On the tick once it runs (S1-60, see <see cref="TickPacketHandlers"/>), here otherwise</summary>
    internal static void Apply(IGameConnection connection, SyncPosition packet, ILogger logger, PvpManager pvp)
    {
        if (connection.Player is not PlayerEntity owner || owner.Map is not { } map) return;

        var count = packet.Data.Length / ElementSize;
        if (count > MaxElements)
        {
            logger.LogWarning("Too many SyncPosition elements ({Count}) from {Name}", count, owner.Name);
            count = MaxElements;
        }

        var now = connection.Server.Clock.Elapsed;
        var synced = new byte[count * ElementSize];
        var length = 0;
        for (var i = 0; i < count; i++)
        {
            var element = packet.Data.AsSpan(i * ElementSize, ElementSize);
            var vid = BinaryPrimitives.ReadUInt32LittleEndian(element);
            var x = BinaryPrimitives.ReadInt32LittleEndian(element[4..]);
            var y = BinaryPrimitives.ReadInt32LittleEndian(element[8..]);

            if (map.GetEntity(vid) is not Entity victim) continue;
            // a MonsterEntity's Type is always MONSTER: an NPC, a warp or a goto is told by its proto
            if (victim is MonsterEntity { Proto.Type: EEntityType.NPC or EEntityType.WARP or EEntityType.GOTO }) continue;
            if (!PushedBy(victim, owner, now, pvp)) continue;
            if (!TakeSync(victim, owner, now)) continue;

            if (Distance100(victim.PositionX - owner.PositionX, victim.PositionY - owner.PositionY) >
                MaxOwnerDistance)
            {
                if (Forgive(owner)) continue;
                Refuse(logger, owner, "too far from the owner", victim, x, y);
                return;
            }

            if (victim.LastSyncAt is { } last && now - last < MinSyncInterval)
            {
                if (Forgive(owner)) continue;
                Refuse(logger, owner, "too often", victim, x, y);
                return;
            }

            if (Distance100(victim.PositionX - x, victim.PositionY - y) > MaxSyncDistance)
            {
                Refuse(logger, owner, "too far", victim, x, y);
                return;
            }

            // the original has no map limit here (it closes or kills on a position without a sectree): skip it
            if (!map.IsPositionInside(x, y)) continue;

            victim.LastSyncAt = now;
            victim.Sync(x, y);
            element.CopyTo(synced.AsSpan(length));
            length += ElementSize;
        }

        if (length == 0) return;

        var around = new SyncPositionOut { Data = synced[..length] };
        foreach (var entity in owner.NearbyEntities)
        {
            if (entity is PlayerEntity player) player.Connection.Send(around);
        }
    }

    /// <summary>
    /// Not in the original, which trusts the client here: a knockback comes from a hit, so only a victim the owner hit
    /// in the last <see cref="KnockbackWindow"/>, once for each hit, and a player only while the owner may attack it.
    /// Without it a client that once stood next to anyone could drag them 2500 units every 50 ms (review of #173).
    /// </summary>
    private static bool PushedBy(Entity victim, PlayerEntity owner, TimeSpan now, PvpManager pvp)
    {
        if (!ReferenceEquals(victim.LastAttacker, owner) || victim.LastHitAt is not { } hit ||
            now - hit > KnockbackWindow)
        {
            return false;
        }

        if (victim.LastSyncAt >= hit) return false; // that hit's knockback was synced already
        return victim is not PlayerEntity player || pvp.CanAttack(owner, player);
    }

    /// <summary>The original's SetSyncOwner: false if another client syncs the victim, or it cannot be moved</summary>
    private static bool TakeSync(Entity victim, PlayerEntity owner, TimeSpan now)
    {
        if (ReferenceEquals(victim, owner)) return false;
        if (victim is MonsterEntity monster && (monster.Proto.AiFlag & EAiFlags.NO_MOVE) != 0) return false;

        var isOwner = victim.SyncOwnerVid == owner.Vid;
        if (!isOwner && victim.SyncOwnerAt is { } since && now - since < OwnerKept) return false;

        var dx = (double)victim.PositionX - owner.PositionX;
        var dy = (double)victim.PositionY - owner.PositionY;
        if (Math.Sqrt(dx * dx + dy * dy) > MaxOwnerTakeDistance)
        {
            return isOwner; // only an owner keeps it from farther
        }

        if (!isOwner)
        {
            victim.SyncOwnerVid = owner.Vid;
            victim.LastSyncAt = null; // a new owner may sync at once
        }

        victim.SyncOwnerAt = now;

        var ownership = new SyncOwnership { OwnerVid = owner.Vid, VictimVid = victim.Vid };
        if (victim is PlayerEntity victimPlayer) victimPlayer.Connection.Send(ownership);
        foreach (var entity in victim.NearbyEntities)
        {
            if (entity is PlayerEntity player) player.Connection.Send(ownership);
        }

        return true;
    }

    private static bool Forgive(PlayerEntity owner)
    {
        if (owner.SyncHackCount >= HackLimit) return false;
        owner.SyncHackCount++;
        return true;
    }

    private static void Refuse(ILogger logger, PlayerEntity owner, string why, Entity victim, int x, int y)
    {
        logger.LogWarning(
            "Closing the connection of {Name}: SyncPosition {Why} ({Victim} at ({VictimX}, {VictimY}), synced to " +
            "({X}, {Y}), owner at ({OwnerX}, {OwnerY}))", owner.Name, why, victim.Vid, victim.PositionX,
            victim.PositionY, x, y, owner.PositionX, owner.PositionY);
        TickPacketHandlers.Close(owner.Connection);
    }

    /// <summary>DISTANCE_SQRT(dx / 100, dy / 100) of the original: integer hundreds of units</summary>
    private static double Distance100(int dx, int dy)
    {
        double hx = dx / 100, hy = dy / 100;
        return Math.Sqrt(hx * hx + hy * hy);
    }
}
