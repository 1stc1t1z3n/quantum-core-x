using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Extensions;
using QuantumCore.API.Game.Types.Entities;
using QuantumCore.API.Game.Types.Items;
using QuantumCore.API.Game.Types.Monsters;
using QuantumCore.API.Game.Types.Players;
using QuantumCore.API.Game.World;
using QuantumCore.Core.Utils;
using QuantumCore.Game.Drops;
using QuantumCore.Game.Extensions;
using QuantumCore.Game.World.Entities;


// the DI's Random: SecureRandom (crypto) in production, a seeded one in tests (S1-81)
#pragma warning disable CA5394
namespace QuantumCore.Game.Services;

internal sealed class DropProvider : IDropProvider, ILoadable
{
    private static readonly Encoding FileEncoding = Encoding.GetEncoding("EUC-KR");
    private readonly Dictionary<uint, MonsterItemGroup> _monsterDrops = new();
    private readonly Dictionary<uint, DropItemGroup> _itemDrops = new();

    private const string COMMON_DROP_ITEM_FILE = "common_drop_item.txt";
    private const string ETC_DROP_ITEM_FILE = "etc_drop_item.txt";
    private const string MOB_DROP_ITEM_FILE = "mob_drop_item.txt";

    private readonly ILogger<DropProvider> _logger;
    private readonly IItemManager _itemManager;
    private readonly IParserService _parserService;
    private readonly IFileProvider _fileProvider;
    private readonly DropOptions _options;
    private readonly Random _random; // the DI's Random: SecureRandom in production, a fixed one in tests

    public DropProvider(ILogger<DropProvider> logger, IOptions<GameOptions> gameOptions, IItemManager itemManager,
        IParserService parserService, IFileProvider fileProvider, Random random)
    {
        ArgumentNullException.ThrowIfNull(gameOptions);
        _random = random;
        _logger = logger;
        _options = gameOptions.Value.Drops;
        _itemManager = itemManager;
        _parserService = parserService;
        _fileProvider = fileProvider;
    }

    public MonsterItemGroup? GetMonsterDropsForMob(uint monsterProtoId)
    {
        return _monsterDrops.TryGetValue(monsterProtoId, out var arr) ? arr : null;
    }

    public DropItemGroup? GetDropItemsGroupForMob(uint monsterProtoId)
    {
        return _itemDrops.TryGetValue(monsterProtoId, out var arr) ? arr : null;
    }

    public ImmutableArray<CommonDropEntry> CommonDrops { get; private set; } = ImmutableArray<CommonDropEntry>.Empty;

    public ImmutableArray<EtcItemDropEntry> EtcDrops { get; private set; } = ImmutableArray<EtcItemDropEntry>.Empty;
    public ImmutableArray<LevelItemGroup> LevelDrops { get; private set; } = ImmutableArray<LevelItemGroup>.Empty;

    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        await _itemManager.LoadAsync(cancellationToken); // ensure _itemManager ready
        await Task.WhenAll(
            LoadCommonMobDropsAsync(cancellationToken),
            LoadSimpleMobDropsAsync(cancellationToken),
            LoadDropsForMonstersAsync(cancellationToken)
        );
    }

    #region Loading

    private async Task LoadCommonMobDropsAsync(CancellationToken cancellationToken)
    {
        var file = _fileProvider.GetFileInfo(COMMON_DROP_ITEM_FILE);
        if (!file.Exists) return;

        _logger.LogDebug("Loading common drops from {FilePath}", file);

        await using var fs = file.CreateReadStream();
        using var sr = new StreamReader(fs, FileEncoding);

        CommonDrops = await _parserService.GetCommonDropsAsync(sr, cancellationToken);

        _logger.LogDebug("Found {Count:D} common drops", CommonDrops.Length);
    }

    /// <summary>
    /// The parsed file contains an additional multiplier drop chance for some items.
    /// </summary>
    private async Task LoadSimpleMobDropsAsync(CancellationToken cancellationToken)
    {
        var file = _fileProvider.GetFileInfo(ETC_DROP_ITEM_FILE);
        if (!file.Exists) return;

        _logger.LogDebug("Loading item drop modifiers from {FilePath}", file);

        await using var fs = file.CreateReadStream();
        using var sr = new StreamReader(fs, FileEncoding);

        var lineIndex = 0;
        // loop while line is not null
        var etcDrops = new List<EtcItemDropEntry>();
        while ((await sr.ReadLineAsync(cancellationToken))! is { } line)
        {
            var result = ParseCommonLine(line, lineIndex, file);

            if (result is not null)
            {
                etcDrops.Add(new EtcItemDropEntry(result.Value.Key, result.Value.Value));
            }

            lineIndex++;
        }

        EtcDrops = etcDrops.ToImmutableArray();

        _logger.LogDebug("Found simple drops for {Count:D} items", EtcDrops.Length);
    }

    private KeyValuePair<uint, float>? ParseCommonLine(ReadOnlySpan<char> line, int lineIndex, IFileInfo file)
    {
        var i = line.IndexOf('\t');

        if (i == -1)
        {
            _logger.LogDebug("Line {LineNumber} of the file {FilePath} is not valid", lineIndex + 1, file.PhysicalPath);
            return null;
        }

        var itemName = line[..i];
        var chance = line[(i + 1)..];

        var item = _itemManager.GetItemByName(itemName);

        if (item is null)
        {
            _logger.LogDebug("Could find item for name {ItemName}", itemName.ToString());
            return null;
        }

        if (!float.TryParse(chance, CultureInfo.InvariantCulture, out var multiplierValue))
        {
            _logger.LogDebug("Cannot parse multiplier value {Value} of item {ItemName}", chance.ToString(),
                itemName.ToString());
            return null;
        }

        return new KeyValuePair<uint, float>(item.Id, multiplierValue * 10000.0f); // 1 to 1000
    }

    private async Task LoadDropsForMonstersAsync(CancellationToken token)
    {
        var file = _fileProvider.GetFileInfo(MOB_DROP_ITEM_FILE);
        if (!file.Exists) return;
        _logger.LogDebug("Loading drops from {FilePath}", file);

        await using var fs = file.CreateReadStream();
        using var sr = new StreamReader(fs, FileEncoding);
        var parsedGroups = new List<MonsterDropContainer>();
        var mobGroups = await _parserService.ParseFileGroupsAsync(sr, token);

        foreach (var mobGroup in mobGroups)
        {
            var container = _parserService.ParseMobGroup(mobGroup, _itemManager);
            if (container is not null)
            {
                parsedGroups.Add(container);
            }
            else
            {
                // a kill group of "no kills" (kill_drop 0) is skipped; a malformed one throws in the parser
                _logger.LogDebug("Skipping drop group {Group}", mobGroup.Name);
            }
        }

        var monsters = parsedGroups.OfType<MonsterItemGroup>();
        foreach (var monster in monsters)
        {
            if (!_monsterDrops.TryAdd(monster.MonsterProtoId, monster))
            {
                _logger.LogWarning("Duplicate monster drop entry for {MonsterProtoId}", monster.MonsterProtoId);
            }
        }

        var dropItems = parsedGroups.OfType<DropItemGroup>();
        foreach (var dropItem in dropItems)
        {
            if (_itemDrops.TryGetValue(dropItem.MonsterProtoId, out var drop))
            {
                // the drops of a repeated group join the first one's (ImmutableArray.AddRange returns a new array)
                _logger.LogWarning("Duplicate drop group for {MonsterProtoId}: its items join the first one's",
                    dropItem.MonsterProtoId);
                _itemDrops[dropItem.MonsterProtoId] = new DropItemGroup
                {
                    MonsterProtoId = drop.MonsterProtoId, Drops = [.. drop.Drops, .. dropItem.Drops]
                };
                continue;
            }

            _itemDrops[dropItem.MonsterProtoId] = dropItem;
        }

        // one limit group per monster, the first one: a repeated one is ignored
        var levelGroups = new List<LevelItemGroup>();
        foreach (var level in parsedGroups.OfType<LevelItemGroup>())
        {
            if (levelGroups.Exists(x => x.MonsterProtoId == level.MonsterProtoId))
            {
                _logger.LogWarning("Duplicate limit drop group for {MonsterProtoId}: the first one is kept",
                    level.MonsterProtoId);
                continue;
            }

            levelGroups.Add(level);
        }

        LevelDrops = [.. levelGroups];

        _logger.LogDebug("Found {Count:D} group drops", parsedGroups.Count);
    }

    #endregion

    public (int deltaPercentage, int dropRange) CalculateDropPercentages(IPlayerEntity player, MonsterEntity monster)
    {
        ArgumentNullException.ThrowIfNull(monster);
        ArgumentNullException.ThrowIfNull(player);

        // long: the rate, the bonuses and the premium multiply it, and a configured rate can be large
        long deltaPercentage = LevelDeltaPercent(player, monster, monster is { IsStone: false, Rank: >= EMonsterLevel.BOSS });

        if (1 == _random.Next(1, 50001))
            deltaPercentage += 1000;
        else if (1 == _random.Next(1, 10001))
            deltaPercentage += 500;

        _logger.LogDebug("CalculateDropPercentages for level: {Level} rank: {Rank} percentage: {DeltaPercentage}",
            player.GetPoint(EPoint.LEVEL), monster.Rank.ToString(), deltaPercentage);

        deltaPercentage = deltaPercentage * player.GetMobItemRate() / 100;

        if (player.GetPoint(EPoint.MALL_ITEM_BONUS) > 0)
        {
            deltaPercentage += deltaPercentage * player.GetPoint(EPoint.MALL_ITEM_BONUS) / 100;
        }

        const int UNIQUE_GROUP_DOUBLE_ITEM = 10002; // todo: magic numbers
        const int UNIQUE_ITEM_DOUBLE_ITEM = 70043; // todo: magic numbers

        // Premium
        if (player.GetPremiumRemainSeconds(EPremiumType.ITEM) > 0 ||
            player.HasUniqueGroupItemEquipped(UNIQUE_GROUP_DOUBLE_ITEM))
        {
            deltaPercentage += deltaPercentage;
        }
        // Premium end

        var bonus = 0;
        if (player.HasUniqueItemEquipped(UNIQUE_ITEM_DOUBLE_ITEM) &&
            player.GetPremiumRemainSeconds(EPremiumType.ITEM) > 0)
        {
            // irremovable gloves + mall item bonus
            bonus = 100;
            _logger.LogDebug("Player has irremovable gloves and mall item bonus");
        }
        else if (player.HasUniqueItemEquipped(UNIQUE_ITEM_DOUBLE_ITEM)
                 || (player.HasUniqueGroupItemEquipped(UNIQUE_GROUP_DOUBLE_ITEM) &&
                     player.GetPremiumRemainSeconds(EPremiumType.ITEM) > 0))
        {
            // irremovable gloves OR removeable gloves + mall item bonus
            bonus = 50;
            _logger.LogDebug("Player has irremovable gloves OR removeable gloves and mall item bonus");
        }

        var itemDropBonus = (int)Math.Min(100, player.GetPoint(EPoint.ITEM_DROP_BONUS));

        var empireBonusDrop = 0; // todo: implement server / empire rates

        var dropRange = 4_000_000;
        dropRange = dropRange * 100 / (100 + empireBonusDrop + bonus + itemDropBonus);

        return ((int)Math.Clamp(deltaPercentage, 0, int.MaxValue), dropRange);
    }

    /// <summary>
    /// The original's PERCENT_LVDELTA (or PERCENT_LVDELTA_BOSS): the table entry for
    /// <c>monster level + 15 - player level</c>, clamped to the table
    /// </summary>
    private uint LevelDeltaPercent(IPlayerEntity player, MonsterEntity monster, bool boss)
    {
        var table = boss ? _options.Delta.BossOrOriginal : _options.Delta.NormalOrOriginal;
        var index = (int)monster.GetPoint(EPoint.LEVEL) + 15 - (int)player.GetPoint(EPoint.LEVEL);
        return table[Math.Clamp(index, 0, table.Count - 1)];
    }

    #region Gold

    /// <summary>The original's MobRankStats: gold drop percentage by rank (pawn to king)</summary>
    private static readonly int[] GoldPercentByRank = [20, 20, 25, 30, 50, 100];

    private const uint GOLD_VNUM = 1;
    private const uint UNIQUE_GROUP_LUCKY_GOLD = 10024; // todo: magic numbers, like UNIQUE_GROUP_DOUBLE_ITEM

    /// <summary>
    /// Chance (1-100) that a kill drops gold, like the original's RewardGold: the rank's percentage, the mall
    /// gold bonus, doubled by premium gold or the lucky gold ring, at most 100, then the level-difference table.
    /// No empire privilege (PRIV_GOLD_DROP) and no server rate here yet: both are 100% in the original's default.
    /// </summary>
    internal int GoldDropPercent(IPlayerEntity player, MonsterEntity monster)
    {
        ArgumentNullException.ThrowIfNull(player);
        ArgumentNullException.ThrowIfNull(monster);

        long percent = GoldPercentByRank[Math.Clamp((int)monster.Rank, 0, GoldPercentByRank.Length - 1)];
        percent += percent * player.GetPoint(EPoint.MALL_GOLD_BONUS) / 100;
        if (player.GetPremiumRemainSeconds(EPremiumType.GOLD) > 0 ||
            player.HasUniqueGroupItemEquipped(UNIQUE_GROUP_LUCKY_GOLD))
        {
            percent += percent;
        }

        percent = Math.Min(percent, 100);
        return (int)(percent * LevelDeltaPercent(player, monster, monster.Rank >= EMonsterLevel.BOSS) / 100);
    }

    public ImmutableArray<GoldDrop> CalculateGoldDrops(IPlayerEntity player, MonsterEntity monster)
    {
        ArgumentNullException.ThrowIfNull(player);
        ArgumentNullException.ThrowIfNull(monster);

        var mob = monster.Proto;
        if (mob.MaxGold == 0 || _random.Next(1, 101) > GoldDropPercent(player, monster))
        {
            return [];
        }

        long multiplier = 1;
        if (Roll(1, 50_000) == 1)
            multiplier *= 10;
        else if (Roll(1, 10_000) == 1)
            multiplier *= 5;

        var doubleChance = player.GetPoint(EPoint.GOLD_DOUBLE_BONUS);
        if (doubleChance > 0 && Roll(1, 100) <= doubleChance)
            multiplier *= 2;

        var drops = new List<GoldDrop>(35); // at most 35 piles (a boss)

        void Add(long amount, int offsetX, int offsetY)
        {
            if (amount > 0)
            {
                // gold needs no proto: it never becomes an inventory item, the pickup adds the amount to the gold
                drops.Add(new GoldDrop(new ItemInstance { ItemId = GOLD_VNUM, Count = 1 },
                    (uint)Math.Min(amount, uint.MaxValue), offsetX, offsetY));
            }
        }

        if (monster is { IsStone: false, Rank: >= EMonsterLevel.BOSS })
        {
            // a boss bursts into 25-35 piles around it, 10 times the gold 1 in 100
            if (Roll(1, 100) == 1)
                multiplier *= 10;

            var split = Roll(25, 35);
            for (var i = 0; i < split; i++)
            {
                Add(RollGold(mob) / split * multiplier, (Roll(-14, 14) + Roll(-14, 14)) * 23,
                    (Roll(-14, 14) + Roll(-14, 14)) * 23);
            }
        }
        else if (Roll(1, 100) == 1)
        {
            // 1 in 100: 10 piles, each a whole roll
            for (var i = 0; i < 10; i++)
            {
                Add(RollGold(mob) * multiplier, Roll(-7, 7) * 20, Roll(-7, 7) * 20);
            }
        }
        else
        {
            // one roll in 1-3 piles (the original's boss split to 3-10 only applies below 3 gold, where it falls
            // back to one pile)
            var amount = RollGold(mob) * multiplier;
            var split = amount >= 3 ? Roll(1, 3) : 1;
            for (var i = 0; i < split; i++)
            {
                Add(amount / split, Roll(-7, 7) * 20, Roll(-7, 7) * 20);
            }
        }

        return [.. drops];
    }

    /// <summary>The original's number(min, max), both included</summary>
    private int Roll(int min, int max) => _random.Next(min, max + 1);

    private long RollGold(MonsterData mob)
    {
        var min = Math.Min(mob.MinGold, mob.MaxGold);
        var max = Math.Min(Math.Max(mob.MinGold, mob.MaxGold), uint.MaxValue - 1);
        return _random.NextInt64(min, (long)max + 1);
    }

    #endregion

    #region Drop Calculations

    public ImmutableArray<ItemInstance> CalculateCommonDropItems(IPlayerEntity player, MonsterEntity monster, int delta,
        int range)
    {
        ArgumentNullException.ThrowIfNull(player);
        ArgumentNullException.ThrowIfNull(monster);
        var items = new List<ItemInstance>();

        var commonDrops = this.GetPossibleCommonDropsForPlayer(player, monster.Rank);
        foreach (var drop in commonDrops)
        {
            var percent = (drop.Chance * delta) / 100;
            var target = _random.Next(1, range + 1);

            if (_logger.IsEnabled(LogLevel.Debug))
            {
                var realPercent = percent / range * 100;
                _logger.LogDebug("Drop chance for {Name} ({MobProtoId}) is {RealPercent}%",
                    monster.Proto.TranslatedName, monster.Proto.Id, realPercent);
            }

            if (percent >= target)
            {
                var itemProto = _itemManager.GetItem(drop.ItemProtoId);
                if (itemProto is null)
                {
                    _logger.LogWarning("Could not find item proto for {ItemProtoId}", drop.ItemProtoId);
                    continue;
                }

                _logger.LogDebug("Monster {Name} ({MobProtoId}) dropped an item group ({Item})",
                    monster.Proto.TranslatedName, monster.Proto.Id, itemProto.TranslatedName);

                var itemInstance = _itemManager.CreateItem(itemProto);

                if (itemProto.IsType(EItemType.POLYMORPH))
                {
                    if (monster.Proto.PolymorphItemId == itemProto.Id)
                    {
                        // todo: set item socket 0 value to monster proto id (when ItemInstance have sockets implemented)
                    }
                }

                items.Add(itemInstance);
            }
        }

        return [.. items];
    }

    public ImmutableArray<ItemInstance> CalculateDropItemGroupItems(MonsterEntity monster, int delta, int range)
    {
        ArgumentNullException.ThrowIfNull(monster);
        var items = new List<ItemInstance>();

        var mobItemGroupDrops = GetDropItemsGroupForMob(monster.Proto.Id);
        if (mobItemGroupDrops is not null)
        {
            foreach (var drop in mobItemGroupDrops.Drops)
            {
                var percent = drop.Chance * delta / 100;
                var target = _random.Next(1, range + 1);

                if (_logger.IsEnabled(LogLevel.Debug))
                {
                    var realPercent = percent / range * 100;
                    _logger.LogDebug("Drop chance for {Name} ({MobProtoId}) is {RealPercent}%",
                        monster.Proto.TranslatedName, monster.Proto.Id, realPercent);
                }

                if (percent >= target)
                {
                    var itemProto = _itemManager.GetItem(drop.ItemProtoId);
                    if (itemProto is null)
                    {
                        _logger.LogWarning("Could not find item proto for {ItemProtoId}", drop.ItemProtoId);
                        continue;
                    }

                    _logger.LogDebug("Monster {Name} ({MobProtoId}) dropped an item group ({Item})",
                        monster.Proto.TranslatedName, monster.Proto.Id, itemProto.TranslatedName);

                    if (itemProto.IsType(EItemType.POLYMORPH))
                    {
                        if (monster.Proto.PolymorphItemId == itemProto.Id)
                        {
                            // todo: set item socket 0 value to monster proto id (when ItemInstance have sockets implemented)
                        }
                    }

                    var itemInstance = _itemManager.CreateItem(itemProto, (byte)drop.Amount);
                    items.Add(itemInstance);
                }
            }
        }

        return [.. items];
    }

    public ImmutableArray<ItemInstance> CalculateMobDropItemGroupItems(IPlayerEntity player, MonsterEntity monster,
        int delta,
        int range)
    {
        ArgumentNullException.ThrowIfNull(monster);
        var mobDrops = this.GetPossibleMobDropsForPlayer(monster.Proto.Id);
        if (mobDrops is not { IsEmpty: false }) return [];

        var items = new List<ItemInstance>();
        var percent = 40000 * delta / mobDrops.MinKillCount;
        var target = _random.Next(1, range + 1);

        if (_logger.IsEnabled(LogLevel.Debug))
        {
            var realPercent = (float)percent / range * 100;
            _logger.LogDebug("Drop chance for {Name} ({MobProtoId}) is {RealPercent}%",
                monster.Proto.TranslatedName, monster.Proto.Id, realPercent);
        }

        if (percent >= target)
        {
            var randomDrop = mobDrops.GetDrop(_random);
            var itemProto = _itemManager.GetItem(randomDrop?.ItemProtoId ?? 0);
            if (itemProto is not null)
            {
                _logger.LogDebug("Monster {Name} ({MobProtoId}) dropped an item group ({Item})",
                    monster.Proto.TranslatedName, monster.Proto.Id, itemProto.TranslatedName);
                var itemInstance = _itemManager.CreateItem(itemProto, (byte)randomDrop!.Amount);
                items.Add(itemInstance);
            }
            else
            {
                _logger.LogWarning("Could not find item proto for {ItemProtoId}", randomDrop?.ItemProtoId);
            }
        }

        return [.. items];
    }

    public ImmutableArray<ItemInstance> CalculateLevelDropItems(IPlayerEntity player, MonsterEntity monster, int delta,
        int range)
    {
        ArgumentNullException.ThrowIfNull(monster);
        var items = new List<ItemInstance>();

        var levelDrops = this.GetPossibleLevelDropsForPlayer(player, monster.Proto.Id);

        foreach (var levelDrop in levelDrops)
        {
            foreach (var drop in levelDrop.Drops)
            {
                var percent = drop.Chance;
                var target = _random.Next(1, 1_000_000 + 1);

                if (_logger.IsEnabled(LogLevel.Debug))
                {
                    var realPercent = percent / range * 100;
                    _logger.LogDebug("Drop chance for {Name} ({MobProtoId}) is {RealPercent}%",
                        monster.Proto.TranslatedName, monster.Proto.Id, realPercent);
                }

                if (percent >= target)
                {
                    var itemProto = _itemManager.GetItem(drop.ItemProtoId);
                    if (itemProto is null)
                    {
                        _logger.LogWarning("Could not find item proto for {ItemProtoId}", drop.ItemProtoId);
                        continue;
                    }

                    _logger.LogDebug("Monster {Name} ({MobProtoId}) dropped an item group ({Item})",
                        monster.Proto.TranslatedName, monster.Proto.Id, itemProto.TranslatedName);

                    var itemInstance = _itemManager.CreateItem(itemProto, (byte)drop.Amount);
                    items.Add(itemInstance);
                }
            }
        }

        return [.. items];
    }

    public ImmutableArray<ItemInstance> CalculateEtcDropItems(MonsterEntity monster, int delta, int range)
    {
        ArgumentNullException.ThrowIfNull(monster);
        var items = new List<ItemInstance>();
        var etcDrops = EtcDrops.Where(x => x.ItemProtoId == monster.Proto.DropItemId);
        foreach (var drop in etcDrops)
        {
            var percent = drop.Multiplier * delta / 100;
            var target = _random.Next(1, range + 1);

            if (_logger.IsEnabled(LogLevel.Debug))
            {
                var realPercent = percent / range * 100;
                _logger.LogDebug("Drop chance for {Name} ({MobProtoId}) is {RealPercent}%",
                    monster.Proto.TranslatedName, monster.Proto.Id, realPercent);
            }

            if (percent >= target)
            {
                var itemProto = _itemManager.GetItem(drop.ItemProtoId);
                if (itemProto is null)
                {
                    _logger.LogWarning("Could not find item proto for {ItemProtoId}", drop.ItemProtoId);
                    continue;
                }

                _logger.LogDebug("Monster {Name} ({MobProtoId}) dropped an item group ({Item})",
                    monster.Proto.TranslatedName, monster.Proto.Id, itemProto.TranslatedName);

                var itemInstance = _itemManager.CreateItem(itemProto);
                items.Add(itemInstance);
            }
        }

        return [.. items];
    }

    private (int SpiritStoneId, int Chance) DetermineDropMetinStone(MonsterEntity monster)
    {
        var metinStoneId = (int)monster.Proto.Id;

        // calculate the lower bound
        var index = 0;
        var upper = _options.MetinStones.Count - 1;
        while (index < upper)
        {
            var middle = index + (upper - index) / 2;
            if (_options.MetinStones[middle].MonsterProtoId.CompareTo(metinStoneId) < 0)
            {
                index = middle + 1;
            }
            else
            {
                upper = middle;
            }
        }

        if (index >= _options.MetinStones.Count || _options.MetinStones[index].MonsterProtoId != metinStoneId)
        {
            return (0, 0);
        }

        var stoneInfo = _options.MetinStones[index];

        // ItemProtoId of the spirit stone
        var spiritStoneId = (int)_options.SpiritStones[_random.Next(0, _options.SpiritStones.Count)];
        var rank = _random.Next(0, 101);

        // determine the rank (+0, +1, +2...)
        foreach (var rankChance in stoneInfo.RankChance)
        {
            if (rank <= rankChance)
            {
                break;
            }

            rank -= rankChance;
            spiritStoneId += 100; // each rank is 100+ higher than the previous one
        }

        return (spiritStoneId, stoneInfo.DropChance);
    }

    public ImmutableArray<ItemInstance> CalculateMetinDropItems(MonsterEntity monster, int delta, int range)
    {
        ArgumentNullException.ThrowIfNull(monster);
        if (!monster.IsStone) return [];

        var (spiritStoneId, chance) = DetermineDropMetinStone(monster);

        if (spiritStoneId == 0) return [];

        var percent = chance * delta * 400;
        var target = _random.Next(1, range + 1);

        if (_logger.IsEnabled(LogLevel.Debug))
        {
            var realPercent = percent / range * 100;
            _logger.LogDebug("Drop chance for {Name} ({MobProtoId}) is {RealPercent}%",
                monster.Proto.TranslatedName, monster.Proto.Id, realPercent);
        }

        if (percent >= target)
        {
            var itemProto = _itemManager.GetItem((uint)spiritStoneId);
            if (itemProto is null)
            {
                _logger.LogWarning("Could not find item proto for {ItemProtoId}", spiritStoneId);
                return [];
            }

            _logger.LogDebug("Monster {Name} ({MobProtoId}) dropped an item group ({Item})",
                monster.Proto.TranslatedName, monster.Proto.Id, itemProto.TranslatedName);

            var itemInstance = _itemManager.CreateItem(itemProto);
            return [itemInstance];
        }

        return [];
    }

    #endregion
}