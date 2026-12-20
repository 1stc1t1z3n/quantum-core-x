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

        /// <summary>
        /// The items of a player's window: which ones from the database (the source of truth), each from its cache
        /// entry if it has one. There is no cached list of ids: login rebuilt it from the database every time, so it
        /// was only written (S1-79).
        /// </summary>
        public async IAsyncEnumerable<ItemInstance> GetItemsAsync(ICacheManager cacheManager, uint player,
            WindowType window)
        {
            ArgumentNullException.ThrowIfNull(cacheManager);
            foreach (var id in await repository.GetItemIdsForPlayerAsync(player, window))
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
                await itemRepository.DeleteItemAsync(item);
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

        /// <summary>
        /// Sets the item position, window, and owner, persists the item and refreshes its cache entry
        /// </summary>
        public async Task SetAsync(ICacheManager cacheManager, uint owner, WindowType window,
            uint pos, IItemRepository itemRepository)
        {
            ArgumentNullException.ThrowIfNull(cacheManager);
            ArgumentNullException.ThrowIfNull(itemRepository);
            var previousOwner = item.PlayerId;
            var previousWindow = item.Window;
            var previousPosition = item.Position;

            item.PlayerId = owner;
            item.Window = window;
            item.Position = pos;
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

            // Removed, never written: inside a write unit the row is not committed yet, and a cache ahead of the
            // database is what the next login would load. The write-behind queue caches the row after the commit.
            await cacheManager.Server.DelAsync("item:" + item.Id);
        }
    }
}