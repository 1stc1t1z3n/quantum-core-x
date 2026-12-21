using Microsoft.Extensions.Logging;
using QuantumCore.API;
using QuantumCore.API.Game.Types;
using QuantumCore.API.Game.World;
using QuantumCore.API.Packets;
using QuantumCore.API.PluginTypes;
using QuantumCore.Extensions;
using QuantumCore.Game.World.Entities;

namespace QuantumCore.Game.PacketHandlers.Loading;

[PacketPhase(EPhase.LOADING)]
public class EnterGameHandler : IGamePacketHandler<EnterGame>
{
    private readonly ILogger<EnterGameHandler> _logger;
    private readonly IWorld _world;

    public EnterGameHandler(ILogger<EnterGameHandler> logger, IWorld world)
    {
        _logger = logger;
        _world = world;
    }

    public Task ExecuteAsync(GamePacketContext<EnterGame> ctx, CancellationToken token = default)
    {
        var player = ctx.Connection.Player;
        if (player is null)
        {
            _logger.LogWarning("Trying to enter game without a player!");
            ctx.Connection.Close();
            return Task.CompletedTask;
        }

        // Enable game phase
        ctx.Connection.SetPhase(EPhase.GAME);

        var uptimeMs = ctx.Connection.Server.Clock.Elapsed.TotalMilliseconds;

        ctx.Connection.Send(new GameTime { Time = (uint)uptimeMs });
        ctx.Connection.Send(new Channel { ChannelNo = 1 }); // todo

        player.ShowEntity(ctx.Connection);
        _world.SpawnEntity(player);
        if (player is PlayerEntity { LeftTheGame: true }) return Task.CompletedTask; // logged out meanwhile, or the entry was refused

        // only an accepted entry starts the session's play time, before anything can leave the tick
        if (player is PlayerEntity entity) entity.PlayTimeCountedTo = ctx.Connection.Server.Clock.Elapsed;

        player.SendInventory();
        player.Skills.Send();
        (player as PlayerEntity)?.RestoreAffects();
        return Task.CompletedTask;
    }
}