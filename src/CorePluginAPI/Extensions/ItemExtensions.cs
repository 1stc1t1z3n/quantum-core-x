using QuantumCore.API.Core.Models;
using QuantumCore.API.Game.Types.Items;
using QuantumCore.API.Game.Types.Players;
using static QuantumCore.API.ItemConstants;

namespace QuantumCore.API.Extensions;

public static class ItemExtensions
{
    extension(ItemData item)
    {
        public uint MinWeaponBaseDamage => (uint)item.Values[3];
        public uint MaxWeaponBaseDamage => (uint)item.Values[4];
        public uint MinMagicWeaponBaseDamage => (uint)item.Values[1];
        public uint MaxMagicWeaponBaseDamage => (uint)item.Values[2];

        /// <summary>
        /// Weapon damage added additionally to the base damage
        /// </summary>
        /// <returns></returns>
        public uint AdditionalWeaponDamage => (uint)item.Values[5];

        public uint MinWeaponDamage => item.MinWeaponBaseDamage + item.AdditionalWeaponDamage;
        public uint MaxWeaponDamage => item.MaxWeaponBaseDamage + item.AdditionalWeaponDamage;
        public uint MinMagicWeaponDamage => item.MinMagicWeaponBaseDamage + item.AdditionalWeaponDamage;
        public uint MaxMagicWeaponDamage => item.MaxMagicWeaponBaseDamage + item.AdditionalWeaponDamage;

        public int GetApplyValue(EApplyType type)
        {
            var apply = item.Applies.FirstOrDefault(x => (EApplyType)x.Type == type);

            return (int)(apply?.Value ?? 0);
        }

        public bool IsType(EItemType type)
        {
            return (EItemType)item.Type == type;
        }

        public bool IsSubtype(EItemSubtype subtype)
        {
            return (EItemSubtype)item.Subtype == subtype;
        }

        public EquipmentSlot? GetWearSlot()
        {
            if (item.IsType(EItemType.COSTUME))
            {
                if (item.IsSubtype(EItemSubtype.COSTUME_BODY))
                {
                    return EquipmentSlot.COSTUME;
                }

                if (item.IsSubtype(EItemSubtype.COSTUME_HAIR))
                {
                    return EquipmentSlot.HAIR;
                }
            }

            return ((EWearFlags)item.WearFlags).GetWearSlot();
        }
    }

    extension(ItemInstance? itemInstance)
    {
        public uint GetHairPartOffsetForClient(EPlayerClass playerClass)
        {
            if (itemInstance is null)
            {
                return 0;
            }

            var itemId = itemInstance.ItemId;
            if (itemId < HairPartIdOffsets.WAR_OFFSET_BASE)
            {
                return 0;
            }

            switch (playerClass)
            {
                case EPlayerClass.WARRIOR:
                    return itemId - HairPartIdOffsets.WAR_OFFSET_BASE; // 73001 - 72000 = 1001 start hair number from
                case EPlayerClass.NINJA:
                    return itemId - HairPartIdOffsets.NINJA_OFFSET_BASE;
                case EPlayerClass.SURA:
                    return itemId - HairPartIdOffsets.SURA_OFFSET_BASE;
                case EPlayerClass.SHAMAN:
                    return itemId - HairPartIdOffsets.SHAMAN_OFFSET_BASE;
                default:
                    throw new NotImplementedException();
            }
        }
    }

    extension(IItemManager itemManager)
    {
        public EquipmentSlot? GetWearSlot(uint itemId)
        {
            var proto = itemManager.GetItem(itemId);
            if (proto is null)
            {
                return null;
            }

            return proto.GetWearSlot();
        }
    }

    private static EquipmentSlot? GetWearSlot(this EWearFlags wearFlags)
    {
        if (wearFlags.HasFlag(EWearFlags.HEAD))
        {
            return EquipmentSlot.HEAD;
        }

        if (wearFlags.HasFlag(EWearFlags.SHOES))
        {
            return EquipmentSlot.SHOES;
        }

        if (wearFlags.HasFlag(EWearFlags.BRACELET))
        {
            return EquipmentSlot.BRACELET;
        }

        if (wearFlags.HasFlag(EWearFlags.WEAPON))
        {
            return EquipmentSlot.WEAPON;
        }

        if (wearFlags.HasFlag(EWearFlags.NECKLACE))
        {
            return EquipmentSlot.NECKLACE;
        }

        if (wearFlags.HasFlag(EWearFlags.EARRINGS))
        {
            return EquipmentSlot.EARRING;
        }

        if (wearFlags.HasFlag(EWearFlags.BODY))
        {
            return EquipmentSlot.BODY;
        }

        if (wearFlags.HasFlag(EWearFlags.SHIELD))
        {
            return EquipmentSlot.SHIELD;
        }

        // Unknown wear flags: not equippable (avoid crashing the packet handler on odd protos)
        return null;
    }

    extension(IItemRepository repository)
    {
        public async Task<ItemInstance?> GetItemAsync(ICacheManager cacheManager,
            Guid id)
        {
            ArgumentNullException.ThrowIfNull(cacheManager);
            var key = "item:" + id;

            if (await cacheManager.Server.ExistsAsync(key) > 0)
            {
                try
                {
                    return await cacheManager.Server.GetAsync<ItemInstance>(key);
                }
                catch (Exception) // stale or corrupt cache entry: evict and re-populate from DB
                {
                    await cacheManager.Server.DelAsync(key);
                }
            }

            var item = await repository.GetItemAsync(id);
            if (item is not null)
            {
                await cacheManager.Server.SetAsync(key, item);
            }

            return item;
        }

        public async IAsyncEnumerable<ItemInstance> GetItemsAsync(ICacheManager cacheManager, uint player,
            WindowType window)
        {
            ArgumentNullException.ThrowIfNull(cacheManager);
            var key = "items:" + player + ":" + (byte)window;

            var list = cacheManager.Server.CreateList<Guid>(key);

            // Fast path: use the cached list only if its entries are internally consistent.
            if (await cacheManager.Server.ExistsAsync(key) > 0)
            {
                var cachedIds = (await list.RangeAsync(0, -1)).ToArray();
                var cacheInvalid = cachedIds.Length == 0;
                var seenIds = new HashSet<Guid>();
                var cachedItems = new List<ItemInstance>(cachedIds.Length);

                foreach (var id in cachedIds)
                {
                    if (!seenIds.Add(id))
                    {
                        cacheInvalid = true;
                        continue;
                    }

                    var item = await GetItemAsync(repository, cacheManager, id);
                    if (item is null || item.PlayerId != player || item.Window != window)
                    {
                        cacheInvalid = true;
                        continue;
                    }

                    cachedItems.Add(item);
                }

                if (!cacheInvalid)
                {
                    foreach (var item in cachedItems)
                    {
                        yield return item;
                    }

                    yield break;
                }
            }

            // Cache is stale or partial: rebuild the list from the DB (source of truth).
            var ids = (await repository.GetItemIdsForPlayerAsync(player, window)).ToArray();

            await cacheManager.Server.DelAsync(key);
            list = cacheManager.Server.CreateList<Guid>(key);
            foreach (var id in ids)
            {
                await list.PushAsync(id);
            }

            foreach (var id in ids)
            {
                var item = await GetItemAsync(repository, cacheManager, id);
                if (item is not null)
                {
                    yield return item;
                }
            }
        }
    }

    extension(ItemInstance item)
    {
        public async Task<bool> DestroyAsync(ICacheManager cacheManager, IItemRepository? itemRepository = null)
        {
            ArgumentNullException.ThrowIfNull(cacheManager);
            var key = "item:" + item.Id;

            // The database first: login rebuilds the inventory from it, and if it throws nothing changed yet.
            if (itemRepository is not null)
            {
                await itemRepository.DeleteItemAsync(item.Id);
            }

            if (item.PlayerId != 0)
            {
                var oldList = cacheManager.Server.CreateList<Guid>($"items:{item.PlayerId}:{item.Window}");
                await oldList.RemAsync(1, item.Id);
            }

            var removedFromCache = await cacheManager.Server.DelAsync(key) != 0;

            // Without the database delete the item only disappears from Redis and comes back on next login.
            return itemRepository is not null || removedFromCache;
        }

        public Task PersistAsync(IItemRepository itemRepository)
        {
            ArgumentNullException.ThrowIfNull(itemRepository);
            return itemRepository.SaveItemAsync(item);
        }

        /// <summary>Writes the item cache entry (the database row is written by the repository)</summary>
        public async Task CacheAsync(ICacheManager cacheManager)
        {
            ArgumentNullException.ThrowIfNull(cacheManager);
            await cacheManager.Server.SetAsync("item:" + item.Id, item);
        }

        /// <summary>
        /// Sets the item position, window, and owner.
        /// Refresh the cache lists if needed, and persists the item
        /// </summary>
        public async Task SetAsync(ICacheManager cacheManager, uint owner, WindowType window,
            uint pos, IItemRepository itemRepository)
        {
            ArgumentNullException.ThrowIfNull(cacheManager);
            var previousOwner = item.PlayerId;
            var previousWindow = item.Window;
            var previousPosition = item.Position;
            var isPlayerDifferent = item.PlayerId != owner;
            var isWindowDifferent = item.Window != window;

            item.PlayerId = owner;
            item.Window = window;
            item.Position = pos;
            ArgumentNullException.ThrowIfNull(itemRepository);
            try
            {
                await itemRepository.SaveItemToDatabaseAsync(item);
            }
            catch
            {
                // nothing was written, so the item stays where it was (callers check this)
                item.PlayerId = previousOwner;
                item.Window = previousWindow;
                item.Position = previousPosition;
                throw;
            }

            // From here the row is stored: a cache failure never undoes it (login rebuilds from the database).
            await item.CacheAsync(cacheManager);

            if (isPlayerDifferent || isWindowDifferent)
            {
                if (previousOwner != 0)
                {
                    // Remove from the previous list (uses the values from BEFORE the move)
                    var oldKey = $"items:{previousOwner}:{previousWindow}";
                    if (await cacheManager.Server.ExistsAsync(oldKey) > 0)
                    {
                        var oldList = cacheManager.Server.CreateList<Guid>(oldKey);
                        await oldList.RemAsync(1, item.Id);
                    }
                }

                if (owner != 0)
                {
                    // Only mutate an existing list: creating one with a single item would hide the
                    // player's other items until the next rebuild.
                    var newKey = $"items:{owner}:{window}";
                    if (await cacheManager.Server.ExistsAsync(newKey) > 0)
                    {
                        var newList = cacheManager.Server.CreateList<Guid>(newKey);
                        await newList.RemAsync(1, item.Id);
                        await newList.PushAsync(item.Id);
                    }
                }
            }
        }
    }
}