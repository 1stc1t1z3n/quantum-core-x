using System.Collections.Immutable;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Core.Timekeeping;

namespace QuantumCore.API.Game.World;

public interface IWorld : ILoadable
{
    Task InitAsync();
    void Update(TickContext ctx);
    IMap? GetMapAt(uint x, uint y);
    IMap? GetMapByName(string name);
    ImmutableArray<IMap> FindMapsByName(string needle);
    CoreHost GetMapHost(int x, int y);
    SpawnGroup? GetGroup(uint id);
    SpawnGroup GetRandomGroup();
    SpawnGroupCollection? GetGroupCollection(uint id);
    void SpawnEntity(IEntity e);

    /// <summary>
    /// This will immediately despawn an entity. However, it does not trigger persistence for players. Please use
    /// <see cref="DespawnPlayerAsync"/> for this.
    /// </summary>
    /// <param name="entity"></param>
    void DespawnEntity(IEntity entity);

    /// <summary>
    /// Saves a player in the world and takes it out of the map. The first call starts it and the others get the same
    /// task. Never block on it: it needs the tick. A player not in the world is not saved.
    /// </summary>
    Task DespawnPlayerAsync(IPlayerEntity player);

    uint GenerateVid();
    IPlayerEntity? GetPlayer(string playerName);
    IList<IPlayerEntity> GetPlayers();
    /// <summary>Finds an online player by VID (the entity id the client sends).</summary>
    IPlayerEntity? GetPlayerById(uint playerId);

    /// <summary>Finds an online player by PID (<c>Player.Id</c>, the database id).</summary>
    IPlayerEntity? GetPlayerByPid(uint pid);
}