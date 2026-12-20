using QuantumCore.API.Core.Models;
using QuantumCore.API.Game.Types.Items;

namespace QuantumCore.API;

public interface IItemRepository
{
    /// <summary>
    /// The items of a player's window, in one query to the database (the source of truth, never the cache): login
    /// loads them from here (S1-79)
    /// </summary>
    Task<IReadOnlyList<ItemInstance>> GetItemsForPlayerAsync(uint playerId, WindowType window);
    Task<ItemInstance?> GetItemAsync(Guid id);
    Task DeletePlayerItemsAsync(uint playerId);
    /// <summary>Deletes the row of this instance (by <see cref="ItemInstance.Id"/>; its owner is <see cref="ItemInstance.PlayerId"/>)</summary>
    Task DeleteItemAsync(ItemInstance item);
    /// <summary>Writes the database row and then the item cache entry</summary>
    Task SaveItemAsync(ItemInstance item);

    /// <summary>
    /// Writes only the database row (assigns <see cref="ItemInstance.Id"/> to a new item). For callers that must
    /// tell a failed database write (nothing changed) from a failed cache write after it (the row is stored).
    /// </summary>
    Task SaveItemToDatabaseAsync(ItemInstance item);
}
