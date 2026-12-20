using QuantumCore.API.Core.Models;
using QuantumCore.API.Game.World;

namespace QuantumCore.API;

public interface IShop
{
    uint Vid { get; set; }
    string Name { get; set; }
    IReadOnlyList<ShopItem> Items { get; }
    /// <summary>Snapshot of the players that have this shop open.</summary>
    IReadOnlyCollection<IPlayerEntity> Visitors { get; }
    void AddItem(uint itemId, byte count, uint price);
    void Open(IPlayerEntity player, uint npcVid);
    Task BuyAsync(IPlayerEntity player, byte position, byte count);
    /// <summary>Sells <paramref name="count"/> of the stack at the position (0 or more than the stack: all of it)</summary>
    Task SellAsync(IPlayerEntity player, byte position, byte count = 0);
    void Close(IPlayerEntity player, bool sendClose = false);
}