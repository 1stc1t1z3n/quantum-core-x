using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using BinarySerialization;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Game.Types.Items;
using QuantumCore.Game.Extensions;
using QuantumCore.Game.Types;

namespace QuantumCore.Game;

/// <summary>
/// Manage all static data related to items
/// </summary>
internal sealed class ItemManager : IItemManager, ILoadable
{
    private readonly ILogger<ItemManager> _logger;
    private readonly IFileProvider _fileProvider;
    private readonly IOptions<GameOptions> _options;
    private ImmutableArray<ItemData> _items;
    private FrozenDictionary<uint, ItemData> _byId = FrozenDictionary<uint, ItemData>.Empty; // read in the tick

    static ItemManager()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance); // register korean locale
    }

    public ItemManager(ILogger<ItemManager> logger, IFileProvider fileProvider, IOptions<GameOptions> options)
    {
        _logger = logger;
        _fileProvider = fileProvider;
        _options = options;
    }

    /// <summary>
    /// Query for a specific item definition by it's id
    /// </summary>
    /// <param name="id">Item ID</param>
    /// <returns>The item definition or null if the item is not known</returns>
    public ItemData? GetItem(uint id)
    {
        return _byId.GetValueOrDefault(id);
    }

    public bool TryGetItem(uint id, [NotNullWhen(true)] out ItemData? data)
    {
        data = GetItem(id);
        return data is not null;
    }

    public ItemData? GetItemByName(ReadOnlySpan<char> name)
    {
        foreach (var dataItem in _items)
        {
            if (name.Equals(dataItem.Name, StringComparison.InvariantCulture))
            {
                return dataItem;
            }
        }

        return null;
    }

    /// <summary>
    /// Try to load the item_proto file
    /// </summary>
    public async Task LoadAsync(CancellationToken token = default)
    {
        var file = _fileProvider.GetFileInfo("item_proto");
        if (!file.Exists)
        {
            _logger.LogWarning("{Path} does not exist, items not loaded", file.PhysicalPath);
            _items = [];
            return;
        }

        _logger.LogInformation("Loading item_proto");

        await using var fs = file.CreateReadStream();
        var bs = new BinarySerializer { Options = SerializationOptions.ThrowOnEndOfStream };
        var result = await bs.DeserializeAsync<ItemDataContainer>(fs);
        var items = new LzoXtea(result.Payload.RealSize, result.Payload.EncryptedSize, 0x2A4A1, 0x45415AA,
            0x185A8BE7,
            0x1AAD6AB);
        var itemsRaw = items.Decode([.. result.Payload.EncryptedPayload]);
        var data = await bs.DeserializeAsync<ItemData[]>(itemsRaw);

        _items = data.Select(proto => new ItemData
        {
            Applies = [.. proto.Applies.Select(x => new ItemApplyData { Type = x.Type, Value = x.Value })],
            Flags = proto.Flags,
            Id = proto.Id,
            Limits = [.. proto.Limits.Select(x => new ItemLimitData { Type = x.Type, Value = x.Value })],
            Name = proto.Name,
            Size = proto.Size,
            Sockets = proto.Sockets,
            Specular = proto.Specular,
            Subtype = proto.Subtype,
            Type = proto.Type,
            Unknown = proto.Unknown,
            Unknown2 = proto.Unknown2,
            Values = proto.Values,
            AntiFlags = proto.AntiFlags,
            BuyPrice = proto.BuyPrice,
            ImmuneFlags = proto.ImmuneFlags,
            SellPrice = proto.SellPrice,
            SocketPercentage = proto.SocketPercentage,
            TranslatedName = proto.TranslatedName,
            UpgradeId = proto.UpgradeId,
            UpgradeSet = proto.UpgradeSet,
            WearFlags = proto.WearFlags,
            MagicItemPercentage = proto.MagicItemPercentage
        }).ToImmutableArray();
        _byId = _items.DistinctBy(x => x.Id).ToFrozenDictionary(x => x.Id); // the first of a repeated id, as before
        WarnElementAppliesAboveCap(_logger, _items, _options.Value.Battle.ElementApplyCap);
    }

    /// <summary>
    /// One warning per proto whose highest element apply (attack bonus against an element or element resistance)
    /// is above the cap: the server computes every element bonus from the protos, so an absurd value in the data
    /// is the risk (docs/design/sistemas-do-client.md, section 1)
    /// </summary>
    internal static void WarnElementAppliesAboveCap(ILogger logger, IEnumerable<ItemData> items, int cap)
    {
        if (!logger.IsEnabled(LogLevel.Warning))
        {
            return;
        }

        foreach (var item in items)
        {
            ItemApplyData? highest = null;
            foreach (var apply in item.Applies)
            {
                if (IsElementApply((EApplyType)apply.Type) && apply.Value > (uint)cap &&
                    (highest is null || apply.Value > highest.Value))
                {
                    highest = apply;
                }
            }

            if (highest is not null)
            {
                logger.LogWarning(
                    "Item proto {Id} ({Name}) has {Apply} {Value}, above the element cap {Cap} " +
                    "(Game:Battle:ElementApplyCap)", item.Id, item.Name, (EApplyType)highest.Type, highest.Value, cap);
            }
        }
    }

    private static bool IsElementApply(EApplyType type) => type is EApplyType.RESIST_FIRE or EApplyType.RESIST_ELEC
        or EApplyType.RESIST_WIND or EApplyType.RESIST_ICE or EApplyType.RESIST_EARTH or EApplyType.RESIST_DARK
        or (>= EApplyType.ATTACK_BONUS_ELEC and <= EApplyType.ATTACK_BONUS_DARK);

    /// <summary>
    /// Create an instance for the given item definition.
    /// The owner, window, position will left empty.
    /// Also the object won't get stored without calling Item.Persist()!
    /// </summary>
    /// <param name="proto">Item definition to create</param>
    /// <param name="count">Number of items on this stack</param>
    /// <returns>Item instance</returns>
    public ItemInstance CreateItem(ItemData proto, byte count = 1)
    {
        ArgumentNullException.ThrowIfNull(proto);
        return new ItemInstance { ItemId = proto.Id, Count = count };
    }
}