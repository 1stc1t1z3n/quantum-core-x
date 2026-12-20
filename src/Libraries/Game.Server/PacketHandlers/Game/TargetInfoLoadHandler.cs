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
/// commented out), only a monster or metin in the player's view gets an answer, at most once every 3 s.
/// </summary>
public class TargetInfoLoadHandler : IGamePacketHandler<TargetInfoLoad>
{
    internal static readonly TimeSpan Cooldown = TimeSpan.FromSeconds(3);

    // Handlers are scoped, so the last answer per player lives here; it goes away with the player
    private static readonly ConditionalWeakTable<IPlayerEntity, StrongBox<long>> LastAnswer = new();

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
                Proto.Type: EEntityType.MONSTER or EEntityType.METIN_STONE
            } monster || !player.NearbyEntities.Contains(monster))
        {
            return Task.CompletedTask;
        }

        var now = _time.GetTimestamp();
        var last = LastAnswer.GetOrAdd(player, _ => new StrongBox<long>(long.MinValue));
        if (last.Value != long.MinValue && _time.GetElapsedTime(last.Value, now) < Cooldown)
        {
            return Task.CompletedTask;
        }

        last.Value = now;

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
        foreach (var drop in _dropProvider.GetPossibleCommonDropsForPlayer(player))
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

        foreach (var drop in _dropProvider.GetPossibleLevelDropsForPlayer(player).SelectMany(x => x.Drops))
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
