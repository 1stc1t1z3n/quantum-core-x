using System.Collections.Immutable;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Game.World;
using QuantumCore.Game.Drops;
using QuantumCore.Game.World.Entities;

namespace QuantumCore.Game.Services;

/// <summary>A line of the file has a section per monster rank, pawn to super knight: <paramref name="Rank"/> is its index</summary>
public record struct CommonDropEntry(byte MinLevel, byte MaxLevel, uint ItemProtoId, float Chance, byte Rank = 0);

public record struct EtcItemDropEntry(uint ItemProtoId, float Multiplier);

/// <summary>A pile of monster gold (item 1 with <paramref name="Amount"/>), placed this far from the monster</summary>
public record struct GoldDrop(ItemInstance Item, uint Amount, int OffsetX, int OffsetY);

public interface IDropProvider
{
    MonsterItemGroup? GetMonsterDropsForMob(uint monsterProtoId);
    DropItemGroup? GetDropItemsGroupForMob(uint monsterProtoId);

    ImmutableArray<EtcItemDropEntry> EtcDrops { get; }

    ImmutableArray<CommonDropEntry> CommonDrops { get; }

    ImmutableArray<LevelItemGroup> LevelDrops { get; }
    (int deltaPercentage, int dropRange) CalculateDropPercentages(IPlayerEntity player, MonsterEntity monster);

    ImmutableArray<ItemInstance> CalculateCommonDropItems(IPlayerEntity player, MonsterEntity monster, int delta,
        int range);

    ImmutableArray<ItemInstance> CalculateDropItemGroupItems(MonsterEntity monster, int delta, int range);

    ImmutableArray<ItemInstance>
        CalculateMobDropItemGroupItems(IPlayerEntity player, MonsterEntity monster, int delta, int range);

    ImmutableArray<ItemInstance> CalculateLevelDropItems(IPlayerEntity player, MonsterEntity monster, int delta,
        int range);

    ImmutableArray<ItemInstance> CalculateEtcDropItems(MonsterEntity monster, int delta, int range);
    ImmutableArray<ItemInstance> CalculateMetinDropItems(MonsterEntity monsterEntity, int delta, int range);

    /// <summary>The gold a kill drops (the original's RewardGold): none, or one or more piles</summary>
    ImmutableArray<GoldDrop> CalculateGoldDrops(IPlayerEntity player, MonsterEntity monster);
}