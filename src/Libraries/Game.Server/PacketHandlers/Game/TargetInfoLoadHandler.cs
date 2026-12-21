using System.Runtime.CompilerServices;
using QuantumCore.API;
using QuantumCore.API.Extensions;
using QuantumCore.API.Game.Types.Entities;
using QuantumCore.API.Game.Types.Items;
using QuantumCore.API.Game.World;
using QuantumCore.API.PluginTypes;
using QuantumCore.API.Packets;
using QuantumCore.Game.Extensions;
using QuantumCore.Game.Services;
using QuantumCore.Game.World.Entities;

namespace QuantumCore.Game.PacketHandlers.Game;

/// <summary>
/// The target board's drop list. Unlike the original (which crashes on an unknown VID and has its limit
/// commented out), only a monster or metin in the player's view gets an answer: once per target every 3 s, and
/// at most 5 targets per player in those 3 s, so the packet cannot sweep the map.
/// </summary>
public class TargetInfoLoadHandler : IGamePacketHandler<TargetInfoLoad>
{
    internal static readonly TimeSpan Window = TimeSpan.FromSeconds(3);
    internal const int MaxTargetsPerWindow = 5;

    // Handlers are scoped, so each player's answers of the last 3 s (oldest first) live here and go away with
    // the player. A connection's packets are handled in order, so no lock.
    private static readonly ConditionalWeakTable<IPlayerEntity, Queue<(uint Vid, long At)>> RecentAnswers = new();

    private readonly IDropProvider _dropProvider;
    private readonly IItemManager _itemManager;
    private readonly TimeProvider _time;

    public TargetInfoLoadHandler(IDropProvider dropProvider, IItemManager itemManager, TimeProvider time)
    {
        _dropProvider = dropProvider;
        _itemManager = itemManager;
        _time = time;
    }

    public Task ExecuteAsync(GamePacketContext<TargetInfoLoad> ctx, CancellationToken token = default)
    {
        var player = ctx.Connection.Player;
        if (player is null)
        {
            ctx.Connection.Close();
            return Task.CompletedTask;
        }

        // Unknown or stale VID, players, NPCs and anything out of view: ignore without an error
        if (player.Map?.GetEntity(ctx.Packet.Vid) is not MonsterEntity
            {
                Proto.Type: EEntityType.MONSTER or EEntityType.STONE
            } monster || !player.NearbyEntities.Contains(monster))
        {
            return Task.CompletedTask;
        }

        var now = _time.GetTimestamp();
        var recent = RecentAnswers.GetOrAdd(player, _ => new Queue<(uint, long)>());
        while (recent.TryPeek(out var oldest) && _time.GetElapsedTime(oldest.At, now) >= Window)
        {
            recent.Dequeue();
        }

        if (recent.Count >= MaxTargetsPerWindow || recent.Any(x => x.Vid == monster.Vid))
        {
            return Task.CompletedTask;
        }

        recent.Enqueue((monster.Vid, now));

        foreach (var (vnum, count) in GetPossibleDrops(player, monster))
        {
            player.Connection.Send(new TargetInfo
            {
                Vid = monster.Vid, Race = monster.Proto.Id, ItemVnum = vnum, Count = count
            });
        }

        return Task.CompletedTask;
    }

    // The tables the kill uses (MonsterEntity.CalculateDrops), without the chances. The spirit stone of a
    // metin is left out: it is drawn at random on each kill.
    private IEnumerable<(uint Vnum, byte Count)> GetPossibleDrops(IPlayerEntity player, MonsterEntity monster)
    {
        foreach (var drop in _dropProvider.GetPossibleCommonDropsForPlayer(player, monster.Rank))
        {
            var item = _itemManager.GetItem(drop.ItemProtoId);
            // like the original: a polymorph marble only for its own monster
            if (item is null || (item.IsType(EItemType.POLYMORPH) && item.Id != monster.Proto.PolymorphItemId))
            {
                continue;
            }

            yield return (drop.ItemProtoId, 1);
        }

        foreach (var drop in _dropProvider.GetDropItemsGroupForMob(monster.Proto.Id)?.Drops ?? [])
        {
            yield return (drop.ItemProtoId, ToCount(drop.Amount));
        }

        foreach (var drop in _dropProvider.GetMonsterDropsForMob(monster.Proto.Id)?.Drops ?? [])
        {
            yield return (drop.ItemProtoId, ToCount(drop.Amount));
        }

        foreach (var drop in _dropProvider.GetPossibleLevelDropsForPlayer(player, monster.Proto.Id).SelectMany(x => x.Drops))
        {
            yield return (drop.ItemProtoId, ToCount(drop.Amount));
        }

        var etcVnum = monster.Proto.DropItemId;
        if (etcVnum != 0 && _dropProvider.EtcDrops.Any(x => x.ItemProtoId == etcVnum))
        {
            yield return (etcVnum, 1);
        }
    }

    private static byte ToCount(uint amount) => (byte)Math.Min(amount, byte.MaxValue);
}
