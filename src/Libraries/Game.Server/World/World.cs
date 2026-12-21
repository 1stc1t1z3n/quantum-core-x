using System.Collections.Immutable;
using System.Diagnostics;
using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Core.Timekeeping;
using QuantumCore.API.Game.Party;
using QuantumCore.API.Game.World;
using QuantumCore.Core.Utils;
using QuantumCore.Game.Services;
using Microsoft.Extensions.Logging.Abstractions;
using QuantumCore.Game.PacketHandlers.Game;
using QuantumCore.Game.PlayerUtils;
using QuantumCore.Game.World.Entities;

#pragma warning disable CA5394 // the DI's Random: SecureRandom (crypto) in production, a fixed one in tests (S1-81)

namespace QuantumCore.Game.World;

public class World : IWorld
{
    private readonly ILogger<World> _logger;
    private uint _vid;
    private readonly Grid<IMap> _world = new(0, 0);
    private readonly Dictionary<string, IMap> _maps = new();
    // ponytail: EnterGame/logout still run on the connection threads (S1-53), so _players is guarded by a short
    // lock and the VID is an Interlocked counter; S1-60 moves the handlers into the tick and the lock can go
    private readonly Dictionary<string, IPlayerEntity> _players = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _playersLock = new();
    private readonly SimulationThread? _simulation;

    // S1-60: how much waited for a tick, when something did (a tick with nothing queued records nothing: two Records
    // on the empty tick cost 8 %, rule 5; TickDuration counts all the ticks). No tags: Record allocates nothing
    private static readonly System.Diagnostics.Metrics.Histogram<int> PlayersQueued =
        GameServer.Meter.CreateHistogram<int>("TickPlayersQueued", description: "Players with packets for the tick");

    private static readonly System.Diagnostics.Metrics.Histogram<int> PacketsQueued =
        GameServer.Meter.CreateHistogram<int>("TickPacketsQueued",
            description: "Packets and placements the tick ran from the players' inboxes (S1-60)");

    private static readonly System.Diagnostics.Metrics.Histogram<int> WorkPosted =
        GameServer.Meter.CreateHistogram<int>("TickWorkPosted",
            description: "Work posted to the tick: commands, warps, the parts of handlers and logouts (S1-60)");
    private TickPacketHandlers? _handlers;
    private readonly Dictionary<uint, SpawnGroup> _groups = new();
    private readonly Dictionary<uint, SpawnGroupCollection> _groupCollections = new();

    private readonly Dictionary<uint, Shop> _staticShops = new();

    private IRedisSubscriber? _mapSubscriber;
    private readonly IItemManager _itemManager;
    private readonly ICacheManager _cacheManager;
    private readonly INpcShopProvider _shopProvider;
    private readonly ISpawnGroupProvider _spawnGroupProvider;
    private readonly IServiceProvider _serviceProvider;
    private readonly Random _random;
    private readonly IPartyManager _parties;

    public World(ILogger<World> logger, IItemManager itemManager,
        ICacheManager cacheManager, ISpawnGroupProvider spawnGroupProvider,
        IServiceProvider serviceProvider, INpcShopProvider shopProvider, IPartyManager parties)
    {
        _parties = parties;
        _logger = logger;
        _itemManager = itemManager;
        _cacheManager = cacheManager;
        _spawnGroupProvider = spawnGroupProvider;
        _serviceProvider = serviceProvider;
        _random = serviceProvider.GetService<Random>() ?? SecureRandom.Instance;
        _simulation = serviceProvider.GetService<SimulationThread>();
        _shopProvider = shopProvider;
        _vid = 0;
    }

    public async Task LoadAsync(CancellationToken token = default)
    {
        var groups = await _spawnGroupProvider.GetSpawnGroupsAsync();
        foreach (var g in groups)
        {
            _groups[g.Id] = g;
        }

        var spawnGroups = await _spawnGroupProvider.GetSpawnGroupCollectionsAsync();
        foreach (var g in spawnGroups)
        {
            _groupCollections[g.Id] = g;
        }

        var atlasProvider = _serviceProvider.GetRequiredService<IAtlasProvider>();
        var maps = await atlasProvider.GetAsync(this);
        foreach (var map in maps)
        {
            _maps[map.Name] = map;
        }


        // Initialize world grid and place maps on it
        var maxX = _maps.Max(x => x.Value.Position.X + x.Value.Width * Map.MAP_UNIT);
        var maxY = _maps.Max(x => x.Value.Position.Y + x.Value.Height * Map.MAP_UNIT);
        _world.Resize(maxX / Map.MAP_UNIT, maxY / Map.MAP_UNIT);
        foreach (var map in _maps.Values)
        {
            for (var x = map.UnitX; x < map.UnitX + map.Width; x++)
            {
                for (var y = map.UnitY; y < map.UnitY + map.Height; y++)
                {
                    _world.Set(x, y, map);
                }
            }
        }

        await LoadRemoteMapsAsync();
    }

    /// <summary>
    /// Initialize maps, spawn monsters etc
    /// Must be loaded via <see cref="LoadAsync"/> first
    /// </summary>
    public async Task InitAsync()
    {
        foreach (var map in _maps.Values)
        {
            if (map is Map m)
            {
                await m.InitializeAsync();
            }
        }

        LoadShops();
    }

    private void LoadShops()
    {
        foreach (var shopDef in _shopProvider.Shops)
        {
            var shop = new Shop(_itemManager, _logger);

            _staticShops[shopDef.Monster] = shop;

            foreach (var item in shopDef.Items)
            {
                if (!_itemManager.TryGetItem(item.Item, out var itemData))
                {
                    _logger.LogWarning("Failed to load item info for item with ID {Id}", item.Item);
                    continue;
                }

                shop.AddItem(item.Item, item.Amount); // the price of the stack, from the item data
            }

            GameEventManager.RegisterNpcClickEvent(shop.Name, shopDef.Monster, (player, npcVid) =>
            {
                shop.Open(player, npcVid);
                return Task.CompletedTask;
            });
        }
    }

    private async Task LoadRemoteMapsAsync()
    {
        var keys = await _cacheManager.KeysAsync("maps:*");

        foreach (var key in keys)
        {
            var mapName = key[5..];
            var map = _maps[mapName];
            if (map is not RemoteMap remoteMap)
            {
                continue;
            }

            var address = await _cacheManager.GetAsync<string>(key);
            var parts = address.Split(":");
            Debug.Assert(parts.Length == 2);

            remoteMap.Host = IPAddress.Parse(parts[0]);
            remoteMap.Port = ushort.Parse(parts[1]);

            _logger.LogDebug("Map {Name} is available at {Host}:{Port}", remoteMap.Name, remoteMap.Host,
                remoteMap.Port);
        }

        _mapSubscriber = _cacheManager.Subscribe();
        _mapSubscriber.Register<string>("maps", mapDetails =>
        {
            var data = mapDetails.Split(" ");
            Debug.Assert(data.Length == 2);

            var mapName = data[0];
            var parts = data[1].Split(":");
            Debug.Assert(parts.Length == 2);

            var map = _maps[mapName];
            if (map is not RemoteMap remoteMap)
            {
                return;
            }

            remoteMap.Host = IPAddress.Parse(parts[0]);
            remoteMap.Port = ushort.Parse(parts[1]);

            _logger.LogDebug("Map {Name} is now available at {Host}:{Port}", remoteMap.Name, remoteMap.Host,
                remoteMap.Port);
        });

        _mapSubscriber.Listen();
    }

    public void Update(TickContext ctx)
    {
        // HookManager.Instance.CallHook<IHookWorldUpdate>(ctx);

        DrainPlayerInboxes();

        foreach (var map in _maps.Values)
        {
            map.Update(ctx);
        }
    }

    /// <summary>
    /// S1-60 (ADR-001 step 1): first in the tick, the moves and placements the connections queued. Only the players
    /// with something queued are visited; one queued again meanwhile waits for the next tick, so a flood cannot hold
    /// the tick.
    /// </summary>
    private void DrainPlayerInboxes()
    {
        if (_simulation is null) return;

        // IsEmpty first: Count walks the queue's segments, too dear for every tick of an empty world (rule 5)
        var pending = _simulation.Pending;
        if (!pending.IsEmpty)
        {
            PlayersQueued.Record(pending.Count);
            var packets = 0;
#pragma warning disable CA2000 // the queue does not own the player: its connection disposes it
            for (var n = pending.Count; n > 0 && pending.TryDequeue(out var player); n--)
#pragma warning restore CA2000
            {
                _handlers ??= _serviceProvider.GetRequiredService<TickPacketHandlers>();
                packets += player.DrainInbox(_handlers);
            }

            PacketsQueued.Record(packets);
        }

        var posted = _simulation.Posted;
        if (posted.IsEmpty) return;

        WorkPosted.Record(posted.Count);

        for (var n = posted.Count; n > 0 && posted.TryDequeue(out var action); n--)
        {
            try
            {
                action();
            }
            catch (Exception e)
            {
                _logger.LogError(e, "Work posted to the tick failed");
            }
        }
    }

    public IMap? GetMapAt(uint x, uint y)
    {
        var gridX = x / Map.MAP_UNIT;
        var gridY = y / Map.MAP_UNIT;

        return _world.Get(gridX, gridY);
    }

    public IMap? GetMapByName(string name)
    {
        return _maps.TryGetValue(name, out var map) ? map : null;
    }

    public ImmutableArray<IMap> FindMapsByName(string needle)
    {
        var list = new List<IMap>();
        foreach (var (name, map) in _maps)
        {
            if (name == needle)
            {
                list.Clear();
                list.Add(map);
                return [.. list];
            }

            if (name.Contains(needle, StringComparison.InvariantCultureIgnoreCase))
            {
                list.Add(map);
            }
        }

        return [.. list];
    }

    public CoreHost GetMapHost(int x, int y)
    {
        var map = GetMapAt((uint)x, (uint)y);
        if (map is null)
        {
            _logger.LogWarning("No available host for map at {X}|{Y}", x, y);
            return new CoreHost { Ip = IPAddress.None, Port = 0 };
        }

        if (map is RemoteMap remoteMap)
        {
            if (remoteMap.Host is null)
            {
                // the core of that map has not registered yet (or never will): refused as a place with no map
                _logger.LogWarning("No core has registered the map {MapName} yet", remoteMap.Name);
                return new CoreHost { Ip = IPAddress.None, Port = 0 };
            }

            return new CoreHost { Ip = remoteMap.Host, Port = remoteMap.Port };
        }

        var server = _serviceProvider.GetRequiredService<IServerBase>();
        return new CoreHost
        {
            Ip = server.AdvertisedIpAddress, // lazy because of dependency loop
            Port = server.Port
        };
    }

    public SpawnGroup? GetGroup(uint id)
    {
        if (!_groups.TryGetValue(id, out var value))
        {
            return null;
        }

        return value;
    }

    public SpawnGroup GetRandomGroup()
    {
        var span = new Span<uint>([0], 0, 1);
        _random.GetItems([.. _groups.Keys], span);

        return _groups[span[0]];
    }

    public SpawnGroupCollection? GetGroupCollection(uint id)
    {
        if (!_groupCollections.TryGetValue(id, out var value))
        {
            return null;
        }

        return value;
    }

    public void SpawnEntity(IEntity e)
    {
        ArgumentNullException.ThrowIfNull(e);
        _simulation?.AssertTick();
        var map = GetMapAt((uint)e.PositionX, (uint)e.PositionY);
        if (map is null)
        {
            _logger.LogWarning("Could not spawn entity at ({X};{Y}) No Map found for this coordinate", e.PositionX,
                e.PositionY);
            return;
        }

        if (map is RemoteMap)
        {
            _logger.LogWarning("Cannot spawn entity on RemoteMap. This is not implemented yet");
            return;
        }

        var player = e as IPlayerEntity;
        if (player is PlayerEntity { LeftTheGame: true })
        {
            // the connection closed before the EnterGame ran: the logout ran first
            _logger.LogInformation("Player {PlayerName} logged out while entering the game: not spawned", player.Name);
            return;
        }

        if (player is not null)
        {
            if (!TryAddPlayer(player))
            {
                // S1-64: never two entities of one character. The one in the world has the live state: this one loaded
                // the database before that session saved, so it goes, unsaved (DespawnPlayerAsync). A
                // second login kicks the old session in auth, which saves it before the new one can load
                _logger.LogWarning("Player {PlayerName} is already in the game: second entry refused", player.Name);
                if (player is PlayerEntity refused) refused.LeftTheGame = true; // EnterGame stops here
                player.Disconnect();
                return;
            }

            if (player is PlayerEntity { LeftTheGame: true })
            {
                // the connection closed after the check above, before the player was added
                TryRemovePlayer(player);
                return;
            }

            _logger.LogInformation("Player {PlayerName} ({PlayerId}) joined the map {MapName}", player.Name,
                player.Vid, map.Name);
        }

        if (player is PlayerEntity spawned) spawned.SpawnedOn = map;
        map.SpawnEntity(e);
        if (player is not null) NotifyParty(player, login: true);
    }

    public void DespawnEntity(IEntity entity)
    {
        ArgumentNullException.ThrowIfNull(entity);
        _simulation?.AssertTick();
        var removed = entity is IPlayerEntity player && TryRemovePlayer(player);

        entity.Map?.DespawnEntity(entity);
        if (removed) NotifyParty((IPlayerEntity)entity, login: false);
    }

    /// <summary>
    /// On the tick (S1-60, S1-53): every way out of the game ends here (logout, lost connection, warp, kick), from
    /// any thread. The saves are awaited off the tick; the world is changed on it. A player leaves once: every caller
    /// gets the same task, which ends when the player is saved and out of the map. Awaited, never blocked on: it needs
    /// the tick to run.
    /// </summary>
    public Task DespawnPlayerAsync(IPlayerEntity player)
    {
        ArgumentNullException.ThrowIfNull(player);
        if (player is not PlayerEntity entity) return RunDespawnAsync(player);

        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
#pragma warning disable VSTHRD003 // started by the first caller, below
        if (Interlocked.CompareExchange(ref entity.Leaving, done.Task, null) is { } leaving) return leaving;
#pragma warning restore VSTHRD003

        _ = RunDespawnAsync(player).ContinueWith(static (t, d) => ((TaskCompletionSource)d!).TrySetFromTask(t), done,
            CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return done.Task;
    }

    private Task RunDespawnAsync(IPlayerEntity player) => _simulation is null
        ? DespawnPlayerOnTheTickAsync(player)
        : _simulation.RunAsync(() => DespawnPlayerOnTheTickAsync(player));

    private async Task DespawnPlayerOnTheTickAsync(IPlayerEntity player)
    {
        _simulation?.AssertTick();
        if (player is PlayerEntity entity)
        {
            entity.LeftTheGame = true; // before any await: SpawnEntity checks it
            entity.CancelTrade(TradeEnd.Left); // not at the end: the save below can take a while, and the trade must not finish meanwhile
        }
        // not in the world: still loading, or a refused second entry. It has nothing newer than the database to save
        if (!TryRemovePlayer(player)) return;

        try
        {
            // the one place for every way out: nobody answers pings for the session while a slow save runs
            try
            {
                await _cacheManager.HoldSessionDuringSaveAsync(player.Connection);
            }
            catch (Exception e)
            {
                // a cache that fails does not stop the save; one that hangs delays it until its timeout
                _logger.LogError(e, "Holding the session of {Name} failed", player.Name);
            }

            // every way out of the game passes here once (quit, logout, phase select, warp, kick, lost connection):
            // the session's play time is counted here, before the save, and not by each caller
            try
            {
                await player.CalculatePlayedTimeAsync();
            }
            catch (Exception e)
            {
                // the save below matters more than the play time
                _logger.LogError(e, "Counting the play time of {Name} failed", player.Name);
            }

            await player.OnDespawnAsync();
        }
        catch
        {
            // whoever asked for this stops at the exception: the session ends here, it has no player in the world
            player.Disconnect();
            throw;
        }
        finally
        {
            _simulation?.AssertTick();
            // Map is only set by the map's next update after the spawn: until then, the map it was spawned on,
            // whatever its position is by now
            (player.Map ?? (player is PlayerEntity { SpawnedOn: { } map }
                ? map
                : GetMapAt((uint)player.PositionX, (uint)player.PositionY)))?.DespawnEntity(player);
            NotifyParty(player, login: false);
        }
    }

    public uint GenerateVid()
    {
        return Interlocked.Increment(ref _vid);
    }

    /// <summary>False when another entity of the same character is in the world</summary>
    private bool TryAddPlayer(IPlayerEntity e)
    {
        lock (_playersLock) return _players.TryAdd(e.Name, e) || _players[e.Name] == e;
    }

    /// <summary>
    /// Removes this exact instance: a refused second session (S1-64) must not remove the one in the game.
    /// False when it was already removed (despawn paths call this more than once).
    /// </summary>
    private bool TryRemovePlayer(IPlayerEntity e)
    {
        lock (_playersLock)
        {
            if (!_players.TryGetValue(e.Name, out var current) || current != e) return false;
            _players.Remove(e.Name);
            return true;
        }
    }

    /// <summary>
    /// Runs after the player is spawned or saved and despawned: a party failure must never stop either.
    /// </summary>
    private void NotifyParty(IPlayerEntity player, bool login)
    {
        try
        {
            if (login) PartyRules.OnLogin(player, _parties, this);
            else PartyRules.OnLogout(player, _parties, this);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Party update failed for player {PlayerId} on {Event}", player.Player.Id,
                login ? "login" : "logout");
        }
    }

    public IPlayerEntity? GetPlayer(string playerName)
    {
        if (string.IsNullOrWhiteSpace(playerName))
        {
            return null;
        }

        lock (_playersLock) return _players.TryGetValue(playerName, out var player) ? player : null;
    }

    public IList<IPlayerEntity> GetPlayers()
    {
        lock (_playersLock) return _players.Values.ToList();
    }

    public IPlayerEntity? GetPlayerById(uint playerId)
    {
        lock (_playersLock) return _players.Values.FirstOrDefault(x => x.Vid == playerId);
    }

    public IPlayerEntity? GetPlayerByPid(uint pid)
    {
        lock (_playersLock) return _players.Values.FirstOrDefault(x => x.Player.Id == pid);
    }
}