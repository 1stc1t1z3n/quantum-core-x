using System.Collections.Concurrent;
using System.Security.Cryptography;
using EnumsNET;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Core.Timekeeping;
using QuantumCore.API.Game.Types;
using QuantumCore.API.Game.Types.Entities;
using QuantumCore.API.Game.Types.Monsters;
using QuantumCore.API.Game.World;
using QuantumCore.Core.Event;
using QuantumCore.Core.Utils;
using QuantumCore.Game.Extensions;
using QuantumCore.Game.Services;
using QuantumCore.Game.World.Entities;

// using QuantumCore.Core.API;


// the DI's Random: SecureRandom (crypto) in production, a seeded one in tests (S1-81)
#pragma warning disable CA5394
namespace QuantumCore.Game.World;

public class Map : IMap, IMovementTerrain
{
    public const uint MAP_UNIT = 25600;
    private const int SPAWN_BASE_OFFSET = 5;
    public const int SPAWN_POSITION_MULTIPLIER = 100;
    private const int SPAWN_ROTATION_SLICE_DEGREES = 45;
    public string Name { get; private set; }
    public Coordinates Position { get; private set; }
    public uint UnitX => Position.X / MAP_UNIT;
    public uint UnitY => Position.Y / MAP_UNIT;
    public uint Width { get; private set; }
    public uint Height { get; private set; }
    public TownCoordinates? TownCoordinates { get; private set; }
    public ServerClock Clock => _server.Clock;

    public IWorld World => _world;
    public IReadOnlyCollection<IEntity> Entities => _entities;

    private readonly List<IEntity> _entities = new(); // in the order they entered: the order of the updates
    // the same entities by VID, for GetEntity; tick thread only, as the list
    private readonly Dictionary<uint, IEntity> _entitiesByVid = new();

    /// <summary>
    /// The entities with a status (poison, fire, stun, slow) to count down: the tick walks only these, not the
    /// thousands that have none. They enter with their first status and leave with the last, at death or on leaving.
    /// </summary>
    private readonly List<Entity> _withStatus = new();
    private readonly QuadTree _quadTree;
    private readonly List<SpawnPoint> _spawnPoints = new();

    private readonly List<IEntity> _nearby = new();
    private readonly List<IEntity> _remove = new();
    private readonly ConcurrentQueue<IEntity> _pendingRemovals = new();
    private readonly ConcurrentQueue<IEntity> _pendingSpawns = new();
    private readonly IMonsterManager _monsterManager;
    private readonly IAnimationManager _animationManager;
    private readonly ICacheManager _cacheManager;
    private readonly IWorld _world;
    private readonly ILogger _logger;
    private readonly EventSystem _events;
    private readonly TimeSpan _ownershipTime;
    private const int DESTROY_TRIES = 10;
    private static readonly TimeSpan MinRespawnRetry = TimeSpan.FromSeconds(1);
    private readonly ISpawnPointProvider _spawnPointProvider;
    private readonly IMapAttributeProvider _attributeProvider;
    private readonly IDropProvider _dropProvider;

    private readonly RepeatedErrors<string> _entityErrors = new(); // tick thread only
    private readonly IServerBase _server;
    private readonly IServiceProvider _serviceProvider;
    private readonly Random _random;
    private IMapAttributeSet? _attributes;

    public Map(IMonsterManager monsterManager, IAnimationManager animationManager, ICacheManager cacheManager,
        IWorld world, ILogger logger, ISpawnPointProvider spawnPointProvider,
        IMapAttributeProvider attributeProvider, IDropProvider dropProvider,
        IServerBase server, string name, Coordinates position, uint width, uint height,
        TownCoordinates? townCoordinates, IServiceProvider serviceProvider)
    {
        _monsterManager = monsterManager;
        _animationManager = animationManager;
        _cacheManager = cacheManager;
        _world = world;
        _logger = logger;
        _spawnPointProvider = spawnPointProvider;
        _attributeProvider = attributeProvider;
        _dropProvider = dropProvider;
        _server = server;
        _serviceProvider = serviceProvider;
        _random = serviceProvider.GetService<Random>() ?? SecureRandom.Instance;
        Simulation = serviceProvider.GetService<SimulationThread>();
        _events = serviceProvider.GetRequiredService<EventSystem>();
        _ownershipTime = TimeSpan.FromSeconds(Math.Max(0,
            (serviceProvider.GetService<IOptions<GameOptions>>()?.Value.Drops ?? new DropOptions()).OwnershipSeconds));
        Name = name;
        Position = position;
        Width = width;
        Height = height;

        TownCoordinates = townCoordinates is not null
            ? new TownCoordinates
            {
                Jinno = Position + townCoordinates.Jinno * SPAWN_POSITION_MULTIPLIER,
                Chunjo = Position + townCoordinates.Chunjo * SPAWN_POSITION_MULTIPLIER,
                Shinsoo = Position + townCoordinates.Shinsoo * SPAWN_POSITION_MULTIPLIER,
                Common = Position + townCoordinates.Common * SPAWN_POSITION_MULTIPLIER
            }
            : null;

        _quadTree = new QuadTree((int)position.X, (int)position.Y, (int)(width * MAP_UNIT),
            (int)(height * MAP_UNIT), 20);
        GameServer.Meter.CreateObservableGauge($"Map:{name}:EntityCount", () => Entities.Count);
    }

    /// <summary>The tick of this map's entities, for the debug checks (<see cref="SimulationThread.AssertTick"/>)</summary>
    internal SimulationThread? Simulation { get; }

    public async Task InitializeAsync()
    {
        _logger.LogDebug("Load map {Name} at {Position} (size {Width}x{Height})", Name, Position, Width, Height);

        await _cacheManager.SetAsync($"maps:{Name}", $"{_server.AdvertisedIpAddress}:{_server.Port}");
        await _cacheManager.PublishAsync("maps", $"{Name} {_server.AdvertisedIpAddress}:{_server.Port}");

        var loadAttributesTask = _attributeProvider.GetAttributesAsync(Name, Position, Width, Height);
        var loadSpawnPointsTask = _spawnPointProvider.GetSpawnPointsForMapAsync(Name);

        await Task.WhenAll(loadAttributesTask, loadSpawnPointsTask);

        _attributes = await loadAttributesTask;
        _spawnPoints.AddRange(await loadSpawnPointsTask);

        _logger.LogDebug("Loaded {SpawnPointsCount} spawn points for map {MapName}", _spawnPoints.Count, Name);

        // Populate map
        foreach (var spawnPoint in _spawnPoints)
        {
            var monsterGroup = new MonsterGroup { SpawnPoint = spawnPoint };
            SpawnGroup(monsterGroup);
        }
    }

    public void Update(TickContext ctx)
    {
        // HookManager.Instance.CallHook<IHookMapUpdate>(this, ctx);

        while (_pendingSpawns.TryDequeue(out var entity))
        {
            try
            {
                Enter(entity);
            }
            catch (Exception e)
            {
                // off the map, never half on it
                LogEntityError(e, entity, "entry");
                _quadTree.Remove(entity);
                if (entity is IPlayerEntity player)
                {
                    // the end of the connection saves the character and takes it out of the world
                    try
                    {
                        player.Disconnect();
                    }
                    catch (Exception failed)
                    {
                        LogEntityError(failed, entity, "disconnect");
                    }
                }
                else
                {
                    // as any other that leaves, in the loop below: its group spawns again, its timers stop
                    if (entity is MonsterEntity { Group: { } group }) group.EntryFailed = true;
                    entity.Map = this;
                    DespawnEntity(entity);
                }
            }
        }

        while (_pendingRemovals.TryDequeue(out var entity))
        {
            // ponytail: a scan (microseconds with 4000 entities), and only when one leaves; it keeps the order
            _entities.Remove(entity);
            if (entity is Entity { StatusListed: true } withStatus)
            {
                _withStatus.Remove(withStatus);
                withStatus.StatusListed = false;
            }

            if (_entitiesByVid.TryGetValue(entity.Vid, out var known) && known == entity)
                _entitiesByVid.Remove(entity.Vid);
            if (entity is GroundItem groundItem)
            {
                _events.CancelEvent(groundItem.DestroyEventId);
                _events.CancelEvent(groundItem.OwnershipEventId);
            }

            // each step on its own: a failed OnDespawn must not skip the Dispose (the player's scope), and the
            // cleanup below still has to run, or the entity stays in the quad tree and nearby lists
            try
            {
                entity.OnDespawn();
            }
            catch (Exception e)
            {
                LogEntityError(e, entity, "despawn");
            }

            try
            {
                if (entity is IDisposable dis)
                {
                    dis.Dispose();
                }
            }
            catch (Exception e)
            {
                LogEntityError(e, entity, "dispose");
            }

            // Remove this entity from all nearby entities
            foreach (var e in entity.NearbyEntities)
            {
                RemoveFromView(e, entity);
            }

            // Remove map from the entity
            entity.Map = null;

            // Remove entity from the quad tree
            _quadTree.Remove(entity);
        }

        // backwards: one that is done leaves by taking the place of the last, without skipping any
        for (var i = _withStatus.Count - 1; i >= 0; i--)
        {
            var entity = _withStatus[i];
            try
            {
                if (entity.StatusActive) entity.UpdateStatus(ctx);
            }
            catch (Exception e)
            {
                LogEntityError(e, entity, "status");
                entity.ClearStatus(); // or it fails again every tick
            }

            if (entity.StatusActive) continue;
            _withStatus[i] = _withStatus[^1];
            _withStatus.RemoveAt(_withStatus.Count - 1);
            entity.StatusListed = false;
        }

        foreach (var entity in _entities)
        {
            var step = "update";
            try
            {
                entity.Update(ctx);
                if (!entity.PositionChanged) continue;

                step = "move";
                entity.PositionChanged = false;
                UpdateView(entity);
            }
            catch (Exception e)
            {
                // one broken entity must not stop the rest of the map (and the maps after it) every tick
                LogEntityError(e, entity, step);
                // or what a failed move left in them goes to the view of the next one that moves
                _nearby.Clear();
                _remove.Clear();
            }
        }
    }

    /// <summary>An entity of this map got its first status: the tick counts it down from now on</summary>
    internal void WatchStatus(Entity entity)
    {
        if (entity.StatusListed) return;
        entity.StatusListed = true;
        _withStatus.Add(entity);
    }

    private void Enter(IEntity entity)
    {
        if (!_quadTree.Insert(entity)) return;

        // Add this entity to all entities nearby
        var nearby = new List<IEntity>();
        EEntityType? filter = null;
        if (entity.Type != EEntityType.PLAYER)
        {
            // if we aren't a player only players are relevant for nearby
            filter = EEntityType.PLAYER;
        }

        _quadTree.QueryAround(nearby, entity.PositionX, entity.PositionY, Entity.VIEW_DISTANCE, filter);
        foreach (var e in nearby)
        {
            if (e == entity) continue;
            AddToViews(entity, e);
        }

        _entities.Add(entity);
        if (entity is Entity { StatusActive: true } burning) WatchStatus(burning); // a status put on before it entered
        _entitiesByVid.TryAdd(entity.Vid, entity); // World.GenerateVid never repeats one; if it did, the first stays
        entity.Map = this;
    }

    private void UpdateView(IEntity entity)
    {
        // Update position in our quad tree (used for faster nearby look up)
        _quadTree.UpdatePosition(entity);

        if (entity.Type != EEntityType.PLAYER) return;

        // Update entities nearby
        _quadTree.QueryAround(_nearby, entity.PositionX, entity.PositionY, Entity.VIEW_DISTANCE);

        // Check nearby entities and mark all entities which are too far away now
        foreach (var e in entity.NearbyEntities)
        {
            // Remove this entity from our temporary list as they are already in it
            if (_nearby.Remove(e))
            {
                // still in view: an aggressive monster, which only sees what enters its view, notices the player
                // coming close (LookAt only sets its target: nothing here changes the list being walked)
                if (e is MonsterEntity monster) monster.LookAt(entity);
            }
            else
            {
                // If it wasn't in our temporary list it is no longer in view
                _remove.Add(e);
            }
        }

        // Remove previously marked entities on both sides
        foreach (var e in _remove)
        {
            RemoveFromView(e, entity);
            RemoveFromView(entity, e);
        }

        // Add new nearby entities on both sides
        foreach (var e in _nearby)
        {
            if (e == entity)
            {
                continue; // do not add ourself!
            }

            AddToViews(e, entity);
        }

        // Clear our temporary lists
        _nearby.Clear();
        _remove.Clear();
    }

    /// <summary>
    /// Both see each other, or neither does: if one cannot be shown to the other, this pair is left out and logged,
    /// and both stay on the map with the rest of their view. The next move of the player in the pair tries it again.
    /// </summary>
    private void AddToViews(IEntity a, IEntity b)
    {
        try
        {
            a.AddNearbyEntity(b);
            b.AddNearbyEntity(a);
        }
        catch (Exception e)
        {
            LogEntityError(e, a, "view", b);
            RemoveFromView(a, b);
            RemoveFromView(b, a);
        }
    }

    /// <summary>The list loses the entity before anything can fail: at worst a client keeps showing it</summary>
    private void RemoveFromView(IEntity viewer, IEntity entity)
    {
        try
        {
            viewer.RemoveNearbyEntity(entity);
        }
        catch (Exception e)
        {
            LogEntityError(e, viewer, "view removal", entity);
        }
    }

    /// <param name="step">The steps are limited apart: one that fails on every tick does not hide another's error</param>
    private void LogEntityError(Exception e, IEntity entity, string step, IEntity? other = null)
    {
        if (!_entityErrors.ShouldLog(step, out var suppressed)) return;
        _logger.LogError(e,
            "Entity {Entity} (vid {Vid}) failed in {Step} on map {Map}, other entity {Other} (vid {OtherVid}) ({Suppressed} more since the last log)",
            entity, entity.Vid, step, Name, other, other?.Vid, suppressed);
    }

    private void SpawnGroup(MonsterGroup groupInstance)
    {
        var spawnPoint = groupInstance.SpawnPoint;

        if (spawnPoint is null) return;

        switch (spawnPoint.Type)
        {
            case ESpawnPointType.GROUP_COLLECTION:
                var groupCollection = _world.GetGroupCollection(spawnPoint.Monster);
                if (groupCollection is not null)
                {
                    var index = _random.Next(0, groupCollection.Groups.Length);
                    var collectionGroup = groupCollection.Groups[index];
                    var group = _world.GetGroup(collectionGroup.Id);
                    if (group is not null)
                    {
                        // a uniform pick: the weight column of group_group.txt is read and ignored
                        SpawnGroup(groupInstance, spawnPoint, group);
                    }
                }

                break;
            case ESpawnPointType.GROUP:
            {
                var group = _world.GetGroup(spawnPoint.Monster);
                if (group is not null)
                {
                    SpawnGroup(groupInstance, spawnPoint, group);
                }

                break;
            }
            case ESpawnPointType.MONSTER:
            {
                if (!TrySpawnMonster(spawnPoint.Monster, spawnPoint, out var monster))
                    break;

                spawnPoint.CurrentGroup = groupInstance;
                groupInstance.Monsters.Add(monster);
                monster.Group = groupInstance;

                break;
            }
            default:
                _logger.LogWarning("Unknown spawn point type: {SpawnPointType}", spawnPoint.Type);
                break;
        }
    }

    private void SpawnGroup(MonsterGroup groupInstance, SpawnPoint spawnPoint, SpawnGroup group)
    {
        spawnPoint.CurrentGroup = groupInstance;

        if (!TrySpawnMonster(group.Leader, spawnPoint, out var leader))
            return;
        groupInstance.Monsters.Add(leader);
        leader.Group = groupInstance;

        foreach (var member in group.Members)
        {
            if (!TrySpawnMonster(member.Id, spawnPoint, out var monster))
                continue;

            groupInstance.Monsters.Add(monster);
            monster.Group = groupInstance;
        }
    }

    private bool TrySpawnMonster(uint id, SpawnPoint spawnPoint, out MonsterEntity monster)
    {
        monster = new MonsterEntity(_monsterManager, _dropProvider, _animationManager, _serviceProvider, this,
            _logger,
            id,
            0,
            0
        );

        var ignoreAttrCheck =
            (EEntityType)monster.Proto.Type is EEntityType.NPC or EEntityType.WARP
            or EEntityType.GOTO or EEntityType.STONE; // TODO: mining ore

        var foundValidPositionAttr = ignoreAttrCheck;

        const int MAX_SPAWN_ATTEMPTS = 16;
        for (var attempt = 0; attempt < MAX_SPAWN_ATTEMPTS; attempt++)
        {
            var baseX = RandomizeWithinRange(spawnPoint.X, spawnPoint.RangeX);
            var baseY = RandomizeWithinRange(spawnPoint.Y, spawnPoint.RangeY);

            if ((monster.Proto.AiFlag & EAiFlags.NO_MOVE) != EAiFlags.NO_MOVE)
            {
                baseX = RandomizeWithinRange(baseX, SPAWN_BASE_OFFSET);
                baseY = RandomizeWithinRange(baseY, SPAWN_BASE_OFFSET);
            }

            monster.PositionX = (int)Position.X + baseX * SPAWN_POSITION_MULTIPLIER;
            monster.PositionY = (int)Position.Y + baseY * SPAWN_POSITION_MULTIPLIER;

            if (ignoreAttrCheck ||
                !monster.PositionIsAttr(EMapAttributes.BLOCK | EMapAttributes.OBJECT | EMapAttributes.NON_PVP))
            {
                foundValidPositionAttr = true;
                break;
            }
        }

        if (!foundValidPositionAttr)
        {
            _logger.LogWarning(
                "Cannot spawn mob on {Map}: failed to find spawn position with valid attr for {MonsterName} (id={MonsterId} {SpawnPointSummary})",
                Name, monster.Proto.TranslatedName, id,
                $"x={spawnPoint.X} y={spawnPoint.Y}, rangeX={spawnPoint.RangeX} rangeY={spawnPoint.RangeY}");
            return false;
        }

        if ((monster.Proto.AiFlag & EAiFlags.NO_MOVE) == EAiFlags.NO_MOVE)
        {
            var compassDirection = (int)spawnPoint.Direction - 1;
            if (compassDirection < 0 || compassDirection > (int)Enum.GetValues<ESpawnPointDirection>().Last())
            {
                compassDirection = (int)ESpawnPointDirection.RANDOM;
            }

            monster.Rotation = SPAWN_ROTATION_SLICE_DEGREES * compassDirection;
        }

        if (monster.Rotation == 0)
        {
            monster.Rotation = _random.Next(0, 360);
        }

        _world.SpawnEntity(monster);
        return true;

        int RandomizeWithinRange(int value, int range)
        {
            return range == 0 ? value : value + _random.Next(-range, range);
        }
    }

    public void EnqueueGroupRespawn(MonsterGroup group)
    {
        ArgumentNullException.ThrowIfNull(group);
        if (group.SpawnPoint is null) return;

        var respawnTime = TimeSpan.FromSeconds(group.SpawnPoint.RespawnTime);
        var retryTime = respawnTime > MinRespawnRetry ? respawnTime : MinRespawnRetry;
        // an entry that always fails, at a point with no respawn time, would come back and fail on every tick
        var firstTime = group.EntryFailed ? retryTime : respawnTime;
        group.EntryFailed = false;
        _events.EnqueueEvent(() =>
        {
            // TODO
            // a try that failed halfway: the ones it did spawn bring the group back when they die
            if (group.Monsters.Count == 0) SpawnGroup(group);
            return TimeSpan.Zero;
        }, firstTime, retryAfter: retryTime);
    }

    public bool IsPositionInside(int x, int y)
    {
        return x >= Position.X && x < Position.X + Width * MAP_UNIT && y >= Position.Y &&
               y < Position.Y + Height * MAP_UNIT;
    }

    internal bool IsAttr(Coordinates coords, EMapAttributes flags)
    {
        return _attributes?.GetAttributesAt(coords).HasAnyFlags(flags) ?? false;
    }

    bool IMovementTerrain.IsWalkable(int x, int y) =>
        IsPositionInside(x, y) &&
        !IsAttr(new Coordinates((uint)x, (uint)y), EMapAttributes.BLOCK | EMapAttributes.OBJECT);

    public void SpawnEntity(IEntity entity)
    {
        _pendingSpawns.Enqueue(entity);
    }

    /// <summary>
    /// Add a ground item which will automatically get destroyed after configured time
    /// </summary>
    /// <param name="item">Item to add on the ground, should not have any owner!</param>
    /// <param name="x">Position X</param>
    /// <param name="y">Position Y</param>
    /// <param name="amount">Only used for gold as we have a higher limit here</param>
    /// <param name="ownerName"></param>
    public void AddGroundItem(ItemInstance item, int x, int y, uint amount = 0, string? ownerName = null,
        TimeSpan? lifetime = null)
    {
        if (_ownershipTime == TimeSpan.Zero) ownerName = null; // Game:Drops:OwnershipSeconds = 0: no ownership

        var groundItem = new GroundItem(_animationManager, _world.GenerateVid(), item, amount, ownerName)
        {
            PositionX = x, PositionY = y
        };

        // Claimed by a pickup in progress: wait for it (the item leaves the map and the timer is cancelled), or
        // for the claim to be released (no space) and destroy it then. A claim never released (the pickup threw)
        // must not keep the item forever.
        var tries = 0;
        groundItem.DestroyEventId = _events.EnqueueEvent(() =>
        {
            if (!groundItem.TryClaim())
            {
                if (++tries < DESTROY_TRIES) return TimeSpan.FromSeconds(1);
                _logger.LogWarning("Ground item {Vid} still claimed after {Tries} s, destroying it", groundItem.Vid,
                    DESTROY_TRIES);
            }

            DespawnEntity(groundItem);
            return TimeSpan.Zero;
        }, lifetime ?? GroundItem.Lifetime);

        if (!string.IsNullOrEmpty(ownerName))
        {
            groundItem.OwnershipEventId = _events.EnqueueEvent(() =>
            {
                groundItem.ClearOwnership();
                return TimeSpan.Zero;
            }, _ownershipTime);
        }

        SpawnEntity(groundItem);
    }

    /// <summary>
    /// Should only be called by World
    /// </summary>
    /// <param name="entity"></param>
    public void DespawnEntity(IEntity entity)
    {
        _logger.LogDebug("Despawn {Entity}", entity);

        // Remove entity from entities list in the next update
        _pendingRemovals.Enqueue(entity);
    }

    /// <summary>Tick thread only, as everything that reads the world (ADR-001)</summary>
    public IEntity? GetEntity(uint vid)
    {
        Simulation?.AssertTick(); // a dictionary read while the tick changes it can miss or throw
        return _entitiesByVid.GetValueOrDefault(vid);
    }
}
