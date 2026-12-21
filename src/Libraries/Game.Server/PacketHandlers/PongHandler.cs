using QuantumCore.API.Game.Types;
using Microsoft.Extensions.Logging;
using QuantumCore.API;
using QuantumCore.API.Packets;
using QuantumCore.API.PluginTypes;
using QuantumCore.Game.World.Entities;
using QuantumCore.Networking;

namespace QuantumCore.Game.PacketHandlers;

[PacketPhase(EPhase.HANDSHAKE, EPhase.LOGIN, EPhase.SELECT, EPhase.LOADING, EPhase.GAME)]
public class PongHandler : IGamePacketHandler<Pong>
{
    private readonly ILogger<PongHandler> _logger;
    private readonly ICacheManager _cacheManager;

    public PongHandler(ILogger<PongHandler> logger, ICacheManager cacheManager)
    {
        _logger = logger;
        _cacheManager = cacheManager;
    }

    public async Task ExecuteAsync(GamePacketContext<Pong> ctx, CancellationToken token = default)
    {
        // a player being saved on its way out holds the keys for longer than a pong does
        if (ctx.Connection.Player is PlayerEntity player &&
            (player.Leaving is { IsCompleted: false } || player.Warping is { IsCompleted: false }))
        {
            await _cacheManager.HoldSessionDuringSaveAsync(ctx.Connection); // renewed, while the key is this session's
            ctx.Connection.Send(new Ping());
            return;
        }

        var expiration = TimeSpan.FromSeconds(NetworkingConstants.PingIntervalInSeconds + 1);

        _logger.LogDebug("Received pong from {Username}", ctx.Connection.AccountId);
        await _cacheManager.Shared.ExpireAsync($"account:token:{ctx.Connection.AccountId}", expiration);
        if (ctx.Connection.AccountId is { } accountId)
        {
            await _cacheManager.Shared.ExpireAsync(SessionManager.OwnerKey(accountId), expiration);
        }
        await _cacheManager.Server.ExpireAsync($"account:{ctx.Connection.AccountId}:game:select:selected-player",
            expiration);

        // Send a Ping packet to acknowledge the Pong. This won't be responded to with a Pong by the client
        ctx.Connection.Send(new Ping());
    }
}