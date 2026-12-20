using Microsoft.EntityFrameworkCore;
using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Game.Types.Items;
using QuantumCore.Game.Persistence.Entities;
using QuantumCore.Game.Persistence.Extensions;

namespace QuantumCore.Game.Persistence;

public class ItemRepository : IItemRepository
{
    private readonly IRedisStore _cacheManager;
    private readonly GameDbContext _db;

    public ItemRepository(ICacheManager cacheManager, GameDbContext db)
    {
        ArgumentNullException.ThrowIfNull(cacheManager);
        _cacheManager = cacheManager.Server;
        _db = db;
    }

    public async Task<IEnumerable<Guid>> GetItemIdsForPlayerAsync(uint playerId, WindowType window)
    {
        return await _db.Items
            .Where(x => x.PlayerId == playerId && x.Window == (byte)window)
            .Select(x => x.Id)
            .ToArrayAsync();
    }

    public async Task<ItemInstance?> GetItemAsync(Guid id)
    {
        return await _db.Items
            .Where(x => x.Id == id)
            .SelectInstance()
            .FirstOrDefaultAsync();
    }

    public async Task DeletePlayerItemsAsync(uint playerId)
    {
        await _db.Items.Where(x => x.PlayerId == playerId).ExecuteDeleteAsync();
    }

    public async Task DeleteItemAsync(Guid id)
    {
        await _db.Items.Where(x => x.Id == id).ExecuteDeleteAsync();
    }

    public async Task SaveItemAsync(ItemInstance item)
    {
        await SaveItemToDatabaseAsync(item);
        var key = $"item:{item.Id}";
        await _cacheManager.SetAsync(key, item);
    }

    public async Task SaveItemToDatabaseAsync(ItemInstance item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (item.Id != Guid.Empty)
        {
            await _db.Items.Where(x => x.Id == item.Id)
                .ExecuteUpdateAsync(p => p
                    .SetProperty(x => x.PlayerId, x => item.PlayerId)
                    .SetProperty(x => x.Count, x => item.Count)
                    .SetProperty(x => x.Window, x => (byte)item.Window)
                    .SetProperty(x => x.Position, x => item.Position)
                );
        }
        else
        {
            var dbItem = new Item
            {
                Id = Guid.NewGuid(),
                PlayerId = item.PlayerId,
                ItemId = item.ItemId,
                Window = (byte)item.Window,
                Position = item.Position,
                Count = item.Count,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow,
            };
#pragma warning disable VSTHRD103 // use async overload - no because efcore
            _db.Items.Add(dbItem);
#pragma warning restore VSTHRD103
            try
            {
                await _db.SaveChangesAsync();
            }
            catch
            {
                // else the next SaveChanges of this context inserts it after all: an item nobody paid for
                _db.Entry(dbItem).State = EntityState.Detached;
                throw;
            }
            item.Id = dbItem.Id;
        }
    }
}