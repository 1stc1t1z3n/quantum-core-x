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
    private readonly PlayerSession? _session; // the character of this scope; none: the queue finds the owner's

    public ItemRepository(GameDbContext db, WriteBehindQueue writeBehind, PlayerSession? session = null)
    {
        _db = db;
        _writeBehind = writeBehind;
        _session = session;
    }

    public async Task<IReadOnlyList<ItemInstance>> GetItemsForPlayerAsync(uint playerId, WindowType window)
    {
        await _writeBehind.FlushAsync();
        return await _db.Items
            .Where(x => x.PlayerId == playerId && x.Window == (byte)window)
            .SelectInstance()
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

    /// <summary>
    /// Completes when the row is deleted (throws if the database refused it): callers then show the item to
    /// others, on the ground (ADR-003). Inside a write-behind unit it joins the unit instead.
    /// </summary>
    public Task DeleteItemAsync(ItemInstance item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return _writeBehind.DeleteItemCommittedAsync(item.Id, item.PlayerId, _session);
    }

    /// <summary>Gives the item its <see cref="ItemInstance.Id"/> now if it has none; the row is written later</summary>
    public Task SaveItemAsync(ItemInstance item)
    {
        _writeBehind.SaveItem(item, _session);
        return Task.CompletedTask;
    }

    /// <summary>Completes when the row is committed (throws if the database refused it), like <see cref="DeleteItemAsync"/></summary>
    public Task SaveItemToDatabaseAsync(ItemInstance item) => _writeBehind.SaveItemCommittedAsync(item, _session);
}
