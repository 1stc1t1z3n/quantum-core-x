using QuantumCore.API;
using QuantumCore.API.Extensions;
using QuantumCore.API.PluginTypes;
using QuantumCore.Game.Extensions;
using QuantumCore.API.Packets;
using QuantumCore.Game.Persistence;
using QuantumCore.Game.World.Entities;

namespace QuantumCore.Game.PacketHandlers.Game;

public class ItemDestroyHandler : IGamePacketHandler<ItemDestroy>
{
    private readonly ICacheManager _cacheManager;
    private readonly IItemRepository _itemRepository;

    public ItemDestroyHandler(ICacheManager cacheManager, IItemRepository itemRepository)
    {
        _cacheManager = cacheManager;
        _itemRepository = itemRepository;
    }

    public async Task ExecuteAsync(GamePacketContext<ItemDestroy> ctx, CancellationToken token = default)
    {
        var player = ctx.Connection.Player;
        if (player is null)
        {
            ctx.Connection.Close();
            return;
        }

        var item = player.GetItem(ctx.Packet.Window, ctx.Packet.Position);
        if (item is null)
        {
            return;
        }

        if (player is PlayerEntity worn && !worn.CanUnequip(item))
        {
            return; // the weapon stays on under a weapon costume (F2-05)
        }

        player.RemoveItem(item);
        player.SendRemoveItem(ctx.Packet.Window, ctx.Packet.Position);
        await item.DestroyAsync(_cacheManager, _itemRepository);
    }
}
