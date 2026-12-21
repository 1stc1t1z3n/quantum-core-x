using Microsoft.Extensions.DependencyInjection;
using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Game.World;
using QuantumCore.Game.World.Entities;

namespace QuantumCore.Game;

/// <summary>
/// Singleton which can create a player for a given connection
/// </summary>
public class PlayerFactory : IPlayerFactory
{
    private readonly IServiceProvider _provider;

    public PlayerFactory(IServiceProvider provider)
    {
        _provider = provider;
    }

    public async Task<IPlayerEntity> CreatePlayerAsync(IGameConnection connection, PlayerData player,
        long sessionNumber = 0)
    {
        var entity = ActivatorUtilities.CreateInstance<PlayerEntity>(_provider, [connection, player, sessionNumber]);
        try
        {
            await entity.LoadAsync();
        }
        catch
        {
            entity.Dispose(); // it has its session and its subscriptions already
            throw;
        }

        return entity;
    }
}