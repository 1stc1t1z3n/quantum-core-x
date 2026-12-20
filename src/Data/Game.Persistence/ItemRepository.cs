using Microsoft.EntityFrameworkCore;
using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Game.Types.Items;
using QuantumCore.Game.Persistence.Entities;
using QuantumCore.Game.Persistence.Extensions;

namespace QuantumCore.Game.Persistence;

/// <summary>
/// Reads from the database after the write-behind queue has committed what was enqueued before (read your own
/// writes); writes go through the queue, which also updates the <c>item:{id}</c> cache after the commit.
/// </summary>
public class ItemRepository : IItemRepository
{
    private readonly GameDbContext _db;
    private readonly WriteBehindQueue _writeBehind;

    public ItemRepository(GameDbContext db, WriteBehindQueue writeBehind)
    {
        _db = db;
        _writeBehind = writeBehind;
    }

    public async Task<IEnumerable<Guid>> GetItemIdsForPlayerAsync(uint playerId, WindowType window)
    {
        await _writeBehind.FlushAsync();
        return await _db.Items
            .Where(x => x.PlayerId == playerId && x.Window == (byte)window)
            .Select(x => x.Id)
            .ToArrayAsync();
    }

    public async Task<ItemInstance?> GetItemAsync(Guid id)
    {
        await _writeBehind.FlushAsync();
        return await _db.Items
            .Where(x => x.Id == id)
            .SelectInstance()
            .FirstOrDefaultAsync();
    }

    public async Task DeletePlayerItemsAsync(uint playerId)
    {
        await _writeBehind.FlushAsync(); // queued changes of these items would come after the delete
        await _db.Items.Where(x => x.PlayerId == playerId).ExecuteDeleteAsync();
    }

    public Task DeleteItemAsync(Guid id)
    {
        _writeBehind.DeleteItem(id);
        return Task.CompletedTask;
    }

    /// <summary>Gives the item its <see cref="ItemInstance.Id"/> now if it has none; the row is written later</summary>
    public Task SaveItemAsync(ItemInstance item)
    {
        _writeBehind.SaveItem(item);
        return Task.CompletedTask;
    }
}
