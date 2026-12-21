using System.Collections.ObjectModel;
using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Extensions;
using QuantumCore.API.Game.Types.Items;
using QuantumCore.Core.Utils;
using QuantumCore.Game.Persistence;
using Serilog;

namespace QuantumCore.Game.PlayerUtils;

public static class InventoryConstants
{
    public const ushort DEFAULT_INVENTORY_WIDTH = 5;
    public const ushort DEFAULT_INVENTORY_HEIGHT = 9;
    public const ushort DEFAULT_INVENTORY_PAGES = 4;
}

public class Inventory : IInventory
{
    private class Page
    {
        private readonly IItemManager _itemManager;
        private ushort _width;
        private ushort _height;

        private readonly Grid<ItemInstance?> _grid;

        public Page(IItemManager itemManager, ushort width, ushort height)
        {
            _itemManager = itemManager;
            _width = width;
            _height = height;

            _grid = new Grid<ItemInstance?>(_width, _height);
        }

        public ItemInstance? GetItem(long position)
        {
            if (position < 0) return null;
            if (position >= _width * _height) return null;

            var x = (uint)(position % _width);
            var y = (uint)(position / _width);

            return _grid.Get(x, y);
        }

        public bool RemoveItem(long position)
        {
            if (position < 0) return false;
            if (position >= _width * _height) return false;

            var x = (uint)(position % _width);
            var y = (uint)(position / _width);

            var item = _grid.Get(x, y);
            if (item is null) return false;

            var proto = _itemManager.GetItem(item.ItemId);
            if (proto is null) return false;

            var itemSize = Math.Max(proto.Size, (byte)1);
            for (byte i = 0; i < itemSize; i++)
            {
                _grid.Set(x, y + i, null);
            }

            return true;
        }

        /// <summary>
        /// Tries to place the given item in the inventory page
        /// </summary>
        /// <param name="item">Item to place</param>
        /// <returns>Position it got asserted or -1 if no space was found</returns>
        public long Place(ItemInstance item)
        {
            for (uint y = 0; y < _height; y++)
            {
                for (uint x = 0; x < _width; x++)
                {
                    if (Place(item, x, y)) return x + y * _width;
                }
            }

            return -1;
        }

        public bool Place(ItemInstance item, uint x, uint y)
        {
            var proto = _itemManager.GetItem(item.ItemId);
            if (proto is null) return false;
            var itemSize = Math.Max(proto.Size, (byte)1);

            // Check if all required positions are free and in bounds
            if (!IsSpaceAvailable(x, y, itemSize)) return false;

            // Place the item
            for (byte i = 0; i < itemSize; i++)
            {
                _grid.Set(x, y + i, item);
            }

            return true;
        }

        public bool Place(ItemInstance item, long position)
        {
            if (position < 0) return false;
            if (position >= _width * _height) return false;

            var x = (uint)(position % _width);
            var y = (uint)(position / _width);

            return Place(item, x, y);
        }

        public bool IsSpaceAvailable(ItemInstance item, long position)
        {
            if (position < 0) return false;
            if (position >= _width * _height) return false;

            var x = (uint)(position % _width);
            var y = (uint)(position / _width);

            var proto = _itemManager.GetItem(item.ItemId);
            if (proto is null) return false;

            return IsSpaceAvailable(x, y, Math.Max(proto.Size, (byte)1));
        }

        public bool IsSpaceAvailable(uint x, uint y, byte size)
        {
            if (size == 0) size = 1;
            for (byte i = 0; i < size; i++)
            {
                if (y + i >= _height) return false;

                if (_grid.Get(x, y + i) is not null)
                {
                    return false;
                }
            }

            return true;
        }
    }

    public event EventHandler<SlotChangedEventArgs>? OnSlotChanged;
    public uint Owner { get; private set; }
    public WindowType Window { get; private set; }

    public ReadOnlyCollection<ItemInstance> Items
    {
        get { return _items.AsReadOnly(); }
    }

    public IEquipment EquipmentWindow { get; private set; }

    /// <summary>The bag's items without the wrapper <see cref="Items"/> makes (read in the tick)</summary>
    internal IReadOnlyList<ItemInstance> ItemList => _items;


    public long Size
    {
        get { return _width * _height * _pages.Length; }
    }

    private readonly Page[] _pages;
    private readonly IItemManager _itemManager;
    private ushort _width;
    private ushort _height;
    private readonly List<ItemInstance> _items = new List<ItemInstance>();
    private readonly ICacheManager _cacheManager;
    private readonly IItemRepository _itemRepository;

    public Inventory(IItemManager itemManager, ICacheManager cacheManager,
        IItemRepository itemRepository, uint owner, WindowType window, ushort width, ushort height, ushort pages)
    {
        Owner = owner;
        Window = window;

        _itemManager = itemManager;
        _cacheManager = cacheManager;
        _itemRepository = itemRepository;
        _width = width;
        _height = height;

        // Initialize pages
        _pages = new Page[pages];
        for (var i = 0; i < pages; i++)
        {
            _pages[i] = new Page(_itemManager, width, height);
        }

        // Initialize equipment
        EquipmentWindow = new Equipment(Owner, Size);
    }

    public async Task LoadAsync()
    {
        _items.Clear();

        var pageSize = _width * _height;
        // one query for the database rows, never item:{id}: an entry left behind by a crash would win over them
        foreach (var item in await _itemRepository.GetItemsForPlayerAsync(Owner, Window))
        {
            // Calculate page
            var page = item.Position / pageSize;
            if (page >= _pages.Length)
            {
                if (!EquipmentWindow.SetItem(item))
                {
                    Log.Warning("Failed to load item {Id} in position {Position} as it is outside the inventory!",
                        item.Id, item.Position);
                }

                continue;
            }

            if (!_pages[page].Place(item, item.Position - page * pageSize))
            {
                Log.Warning($"Failed to place item in inventory");
            }
            else
            {
                _items.Add(item);
            }
        }
    }

    /// <summary>
    /// Places an item in the inventory in the first possible slot. Equipment items will be placed in the inventory
    /// too and not be equipped by default. If no space is available items may be equipped.
    /// </summary>
    /// <param name="item"></param>
    /// <returns>True if placement was successful. False if no space is available</returns>
    public async Task<bool> PlaceItemAsync(ItemInstance item)
    {
        ArgumentNullException.ThrowIfNull(item);
        Mark(item); // before the first await: nothing else moves, uses or takes it until the write is decided
        try
        {
            return await PlaceMarkedAsync(item);
        }
        finally
        {
            Unmark(item);
        }
    }

    private async Task<bool> PlaceMarkedAsync(ItemInstance item)
    {
        for (var i = 0; i < _pages.Length; i++)
        {
            var page = _pages[i];

            var position = page.Place(item);
            if (position != -1)
            {
                var slot = (uint)(position + i * _width * _height);
                var refused = false;
                try
                {
                    await item.SetAsync(_cacheManager, Owner, Window, slot, _itemRepository);
                }
                catch (Exception e) when (e is DeadLetterException or WriteBehindStoppedException)
                {
                    refused = true;
                    throw;
                }
                finally
                {
                    // SetAsync puts the item back when the database write fails: then free the slot again.
                    // If only a cache step after the write threw, the item is stored, so it stays. A refusal
                    // decides alone: put back, the item can look stored here (dropped from this very slot).
                    if (!refused && IsStoredAt(item, slot))
                        _items.Add(item);
                    else if (ReferenceEquals(page.GetItem(position), item))
                        page.RemoveItem(position); // only the reservation of this item
                }


                var wearSlot = _itemManager.GetWearSlot(item.ItemId);
                if (wearSlot is not null && position == EquipmentWindow.GetWearPosition(_itemManager, item.ItemId))
                {
                    // if item is now "equipped"
                    OnSlotChanged?.Invoke(this, new SlotChangedEventArgs(item, wearSlot.Value));
                }

                return true;
            }
        }

        // No space left in inventory
        return false;
    }

    /// <summary>
    /// Places an item in the inventory at the given position. The position must be inside a valid inventory window.
    /// Equipment window is not valid.
    /// </summary>
    /// <param name="item">Instance to place in inventory</param>
    /// <param name="position">Where to place it</param>
    /// <returns>True if placement was successful. May be false if the slot is occupied</returns>
    public async Task<bool> PlaceItemAsync(ItemInstance item, ushort position)
    {
        ArgumentNullException.ThrowIfNull(item);
        Mark(item);
        try
        {
            return await PlaceMarkedAsync(item, position);
        }
        finally
        {
            Unmark(item);
        }
    }

    private async Task<bool> PlaceMarkedAsync(ItemInstance item, ushort position)
    {
        var pageSize = _width * _height;
        var page = position / pageSize;
        if (page >= _pages.Length)
        {
            return false;
        }

        if (_pages[page].Place(item, position - page * pageSize))
        {
            var refused = false;
            try
            {
                await item.SetAsync(_cacheManager, Owner, Window, position, _itemRepository);
            }
            catch (Exception e) when (e is DeadLetterException or WriteBehindStoppedException)
            {
                refused = true;
                throw;
            }
            finally
            {
                // like above: the slot follows the database write
                if (!refused && IsStoredAt(item, position))
                    _items.Add(item);
                else if (ReferenceEquals(_pages[page].GetItem(position - page * pageSize), item))
                    _pages[page].RemoveItem(position - page * pageSize);
            }

            return true;
        }

        return false;
    }

    /// <summary>
    /// Puts an item back at its own position, in memory only: the database already has it there. If another item
    /// took that slot meanwhile (a GM give while the refused write waited, S1-80), the first free slot, also in
    /// memory only: this comes after a dead letter or a stopped queue, so the session writes nothing more and the
    /// next login loads the database's slot. False only with no free slot at all.
    /// </summary>
    internal bool PutBack(ItemInstance item)
    {
        var pageSize = _width * _height;
        var page = item.Position / pageSize;
        if (page < _pages.Length && _pages[page].Place(item, item.Position - page * pageSize))
        {
            _items.Add(item);
            return true;
        }

        for (var i = 0; i < _pages.Length; i++)
        {
            var position = _pages[i].Place(item);
            if (position == -1) continue;

            item.Position = (uint)(position + i * pageSize);
            _items.Add(item);
            return true;
        }

        return false;
    }

    /// <summary>
    /// Puts an item in the first free slot, in memory only: no I/O, so it can run in the tick between a check and a
    /// change (a trade). The item takes this inventory's owner, window and the slot; the caller writes the row.
    /// False, and nothing changed, when no slot of its real size is free.
    /// </summary>
    internal bool TryPlaceFirstFree(ItemInstance item)
    {
        var pageSize = _width * _height;
        for (var i = 0; i < _pages.Length; i++)
        {
            var position = _pages[i].Place(item);
            if (position == -1) continue;

            (item.PlayerId, item.Window, item.Position) = (Owner, Window, (uint)(position + i * pageSize));
            _items.Add(item);
            return true;
        }

        return false;
    }

    // Items with a write in flight (use, take, place, move, drop, destroy): one place that says so, read by
    // PlayerEntity.IsHeld. Counted, as a flow may hold an item inside another that holds it. Only the tick changes it.
    private readonly Dictionary<ItemInstance, int> _busy = new(ReferenceEqualityComparer.Instance);

    internal bool IsBusy(ItemInstance item) => _busy.ContainsKey(item);

    internal void Mark(ItemInstance item) => _busy[item] = _busy.GetValueOrDefault(item) + 1;

    internal void Unmark(ItemInstance item)
    {
        var left = _busy.GetValueOrDefault(item) - 1;
        if (left > 0) _busy[item] = left;
        else _busy.Remove(item);
    }

    private bool IsStoredAt(ItemInstance item, uint position) =>
        item.PlayerId == Owner && item.Window == Window && item.Position == position;

    public void RemoveItem(ItemInstance item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var pageSize = _width * _height;
        var page = item.Position / pageSize;
        if (page >= _pages.Length)
        {
            return;
        }

        _items.Remove(item);
        _pages[page].RemoveItem(item.Position - page * pageSize);
    }

    public ItemInstance? GetItem(ushort position)
    {
        var pageSize = _width * _height;
        var page = position / pageSize;
        if (page >= _pages.Length)
        {
            return null;
        }

        return _pages[page].GetItem(position - page * pageSize);
    }

    public bool IsSpaceAvailable(ItemInstance item, ushort position)
    {
        ArgumentNullException.ThrowIfNull(item);
        var pageSize = _width * _height;
        var page = position / pageSize;
        if (page >= _pages.Length)
        {
            return false;
        }

        return _pages[page].IsSpaceAvailable(item, position - page * pageSize);
    }

    public void MoveItem(ItemInstance item, ushort fromPosition, ushort position)
    {
        var pageSize = _width * _height;

        var fromPage = fromPosition / pageSize;
        if (fromPage >= _pages.Length)
        {
            Log.Debug("Invalid from position");
            return;
        }

        var toPage = position / pageSize;
        if (toPage >= _pages.Length)
        {
            Log.Debug("Invalid to position");
            return;
        }

        if (!_pages[fromPage].RemoveItem(fromPosition - fromPage * pageSize))
        {
            Log.Debug("Failed to remove item");
        }

        if (!_pages[toPage].Place(item, position - toPage * pageSize))
        {
            Log.Debug("Failed to place item");
        }
    }

    public void SetEquipment(ItemInstance item, ushort position)
    {
        ArgumentNullException.ThrowIfNull(item);
        var equippedSuccesfully = EquipmentWindow.SetItem(item, position);

        if (equippedSuccesfully)
        {
            OnSlotChanged?.Invoke(this, new SlotChangedEventArgs(item, _itemManager.GetWearSlot(item.ItemId)!.Value));
        }
    }

    public void RemoveEquipment(ItemInstance item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var removedSuccessfully = EquipmentWindow.RemoveItem(item);

        if (removedSuccessfully)
        {
            OnSlotChanged?.Invoke(this, new SlotChangedEventArgs(null, _itemManager.GetWearSlot(item.ItemId)!.Value));
        }
    }
}