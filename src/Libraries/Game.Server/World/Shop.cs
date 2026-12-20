using Microsoft.Extensions.Logging;
using QuantumCore.API;
using QuantumCore.API.Game.Types.Entities;
using QuantumCore.API.Game.World;
using QuantumCore.API.Packets.Shop;
using QuantumCore.Core.Utils;
using QuantumCore.Game.Extensions;
using QuantumCore.Game.Packets.General;
using QuantumCore.Game.World.Entities;
using ShopItem = QuantumCore.API.Core.Models.ShopItem;

namespace QuantumCore.Game.World;

public class Shop : IShop
{
    // todo: implement player shop, this require to remove an item on purchase
    //       and we also have to make sure to only execute one buy at a time
    //       to prevent an item from getting sold multiple times

    private const int SHOP_MAX_DISTANCE = 1000; // same as the original (shop.h)
    private const int SHOP_TRADE_MAX_DISTANCE = 2000; // same as the original (CShopManager::Buy/Sell)

    public uint Vid { get; set; }
    public string Name { get; set; } = "";

    public IReadOnlyList<ShopItem> Items => _items;

    // Locked: Open/Close run on the connection threads, despawn on the tick (ADR-001 not done yet).
    private readonly HashSet<IPlayerEntity> _visitors = [];

    public IReadOnlyCollection<IPlayerEntity> Visitors
    {
        get
        {
            lock (_visitors) return [.. _visitors];
        }
    }

    private Grid<ShopItem> _grid = new(5, 8);
    private readonly List<ShopItem> _items = new();
    private readonly IItemManager _itemManager;
    private readonly ILogger _logger;

    public Shop(IItemManager itemManager, ILogger logger)
    {
        _itemManager = itemManager;
        _logger = logger;
    }

    public void AddItem(uint itemId, byte count, uint price)
    {
        var proto = _itemManager.GetItem(itemId);
        if (proto is null)
        {
            return;
        }

        var (x, y) = _grid.GetFreePosition(1, proto.Size);
        if (x == -1)
        {
            return;
        }

        var position = (byte)(x + y * _grid.Width);
        var item = new ShopItem
        {
            ItemId = itemId, Count = count, Price = price == 0 ? proto.BuyPrice * count : price, Position = position
        };
        _items.Add(item);
        _grid.SetBlock((uint)x, (uint)y, 1, proto.Size, item);
    }

    public void Open(IPlayerEntity player, uint npcVid)
    {
        if (player is not PlayerEntity p)
        {
            return;
        }

        var npc = p.Map?.GetEntity(npcVid);
        if (npc is null || p.DistanceTo(npc) >= SHOP_MAX_DISTANCE)
        {
            return;
        }

        if (p.Shop != this)
        {
            p.Shop?.Close(p); // opening another shop leaves the previous one
        }

        p.Shop = this;
        p.ShopKeeper = npc;
        lock (_visitors) _visitors.Add(p);

        var shopStart = new ShopOpen { Vid = npcVid };
        foreach (var item in _items)
        {
            // For some reason the item also contains the position while the client uses the array index as position
            shopStart.Items[item.Position] = new API.Packets.Shop.ShopItem
            {
                Position = item.Position, ItemId = item.ItemId, Count = item.Count, Price = item.Price
            };
        }

        // fill null values
        for (var i = 0; i < shopStart.Items.Length; i++)
        {
            // ReSharper disable once ConditionIsAlwaysTrueOrFalseAccordingToNullableAPIContract
            if (shopStart.Items[i] is null)
            {
                shopStart.Items[i] = new API.Packets.Shop.ShopItem();
            }

            for (var ii = 0; ii < shopStart.Items[i].Bonuses.Length; ii++)
            {
                shopStart.Items[i].Bonuses[ii] = new ItemBonus();
            }
        }

        p.Connection.Send(shopStart);
    }

    // The shop stays open until ShopClose/respawn, so buy and sell check the NPC again (also another map).
    private static bool IsNearShopKeeper(PlayerEntity p) =>
        p.ShopKeeper is { } npc && npc.Map == p.Map && p.DistanceTo(npc) <= SHOP_TRADE_MAX_DISTANCE;

    public async Task BuyAsync(IPlayerEntity player, byte position, byte count)
    {
        if (player is not PlayerEntity p || !IsNearShopKeeper(p))
        {
            return;
        }

        // Look up item the player wants to buy
        var item = _items.Find(item => item.Position == position);
        if (item is null)
        {
            _logger.LogInformation("{Player} tried to buy non existing item", player);
            p.Connection.Close();
            return;
        }

        var proto = _itemManager.GetItem(item.ItemId);

        if (proto is null)
        {
            _logger.LogError("Couldn't find item proto for ID {ProtoId}. This shouldn't happen", item.ItemId);
            return;
        }

        var gold = p.GetPoint(EPoint.GOLD);
        if (gold < item.Price)
        {
            p.Connection.Send(new ShopNotEnoughMoney());
            return;
        }

        // Create item instance
        var playerItem = _itemManager.CreateItem(proto, item.Count);

        // todo set bonuses and sockets

        // Gold follows the item: charged exactly when it is in the inventory (so in the database), also when a
        // cache step after the write threw. A failed database write leaves both as they were. One write-behind
        // unit: item and gold reach the database in the same transaction or not at all (ADR-003).
        var placed = false;
        using var unit = p.BeginWriteUnit();
        try
        {
            placed = await p.Inventory.PlaceItemAsync(playerItem);
        }
        finally
        {
            if (p.Inventory.Items.Contains(playerItem))
            {
                p.AddPoint(EPoint.GOLD, -(int)item.Price);
                p.SendPoints();
                p.SendItem(playerItem);
            }
        }

        if (!placed)
        {
            p.Connection.Send(new ShopNoSpaceLeft()); // no item, no charge
        }
    }

    public async Task SellAsync(IPlayerEntity player, byte position)
    {
        if (player is not PlayerEntity p || !IsNearShopKeeper(p))
        {
            return;
        }

        var item = p.Inventory.GetItem(position);
        if (item is null)
        {
            return;
        }

        var proto = _itemManager.GetItem(item.ItemId);
        if (proto is null)
        {
            return;
        }

        // Gold follows the item: paid exactly when it left the inventory (its row is gone), also when the cache
        // cleanup after the delete threw. A failed database delete leaves both as they were. One write-behind
        // unit, like BuyAsync.
        using var unit = p.BeginWriteUnit();
        try
        {
            await p.DestroyItemAsync(item);
        }
        finally
        {
            if (!ReferenceEquals(p.Inventory.GetItem(position), item))
            {
                p.AddPoint(EPoint.GOLD, (int)proto.SellPrice);
                p.SendPoints();
            }
        }
    }

    public void Close(IPlayerEntity player, bool sendClose = false)
    {
        if (player is not PlayerEntity p)
        {
            return;
        }

        p.Shop = null;
        p.ShopKeeper = null;
        lock (_visitors) _visitors.Remove(p);

        // todo send close if flag specified
    }
}