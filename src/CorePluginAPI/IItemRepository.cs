using QuantumCore.API.Core.Models;
using QuantumCore.API.Game.Types.Items;

namespace QuantumCore.API;

public interface IItemRepository
{
    Task<IEnumerable<Guid>> GetItemIdsForPlayerAsync(uint playerId, WindowType window);
    Task<ItemInstance?> GetItemAsync(Guid id);
    Task DeletePlayerItemsAsync(uint playerId);
    Task DeleteItemAsync(Guid id);
    /// <summary>Writes the database row and then the item cache entry</summary>
    Task SaveItemAsync(ItemInstance item);

    /// <summary>
    /// Writes only the database row (assigns <see cref="ItemInstance.Id"/> to a new item). For callers that must
    /// tell a failed database write (nothing changed) from a failed cache write after it (the row is stored).
    /// </summary>
    Task SaveItemToDatabaseAsync(ItemInstance item);
}
