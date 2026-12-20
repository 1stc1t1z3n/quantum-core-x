using Microsoft.Extensions.Logging;
using QuantumCore.API;
using QuantumCore.API.Packets;
using QuantumCore.API.PluginTypes;

namespace QuantumCore.Game.PacketHandlers.Game;

public class ItemDropHandler : IGamePacketHandler<ItemDrop>
{
    private static long _wonLastLog;
    private readonly ILogger<ItemDropHandler> _logger;

    public ItemDropHandler(ILogger<ItemDropHandler> logger)
    {
        _logger = logger;
    }

    public async Task ExecuteAsync(GamePacketContext<ItemDrop> ctx, CancellationToken token = default)
    {
        var player = ctx.Connection.Player;
        if (player is null)
        {
            ctx.Connection.Close();
            return;
        }

        if (ctx.Packet.Won > 0)
        {
            // ponytail: won does not exist yet (F2-12), so a won drop does nothing; drop it like gold once it does
            var now = Environment.TickCount64;
            var last = Interlocked.Read(ref _wonLastLog);
            if (now - last >= 1000 && Interlocked.CompareExchange(ref _wonLastLog, now, last) == last)
            {
                _logger.LogWarning("Ignored a won drop of {Won} from {Player}: won is not implemented",
                    ctx.Packet.Won, player.Name);
            }

            return;
        }

        if (ctx.Packet.Gold > 0)
        {
            // We're dropping gold...
            await player.DropGoldAsync(ctx.Packet.Gold);
        }
        else
        {
            // We're dropping an item...
            var item = player.GetItem(ctx.Packet.Window, ctx.Packet.Position);
            if (item is null)
            {
                return; // Item slot is empty
            }

            await player.DropItemAsync(item, ctx.Packet.Count);
        }
    }
}
