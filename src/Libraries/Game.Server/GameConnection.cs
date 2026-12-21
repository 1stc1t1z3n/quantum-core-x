using System.Net.Sockets;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using QuantumCore.API;
using QuantumCore.API.Core.Timekeeping;
using QuantumCore.API.Game.Types;
using QuantumCore.API.Game.World;
using QuantumCore.API.Packets;
using QuantumCore.Caching;
using QuantumCore.Core.Event;
using QuantumCore.Core.Networking;
using QuantumCore.Networking;
using QuantumCore.Game.World;
using QuantumCore.Game.World.Entities;
using QuantumCore.Game.PacketHandlers.Game;

namespace QuantumCore.Game;

public class GameConnection : Connection, IGameConnection
{
    private readonly IWorld _world;
    private readonly ILogger<GameConnection> _log;
    private readonly ICacheManager _cacheManager;
    private readonly EventSystem _events;
    private readonly Lock _pingLock = new();
    private long _pingEventId = -1;
    private bool _closed;
    private readonly double _droppedPacketScore;
    private readonly SimulationThread? _simulation;
    private bool _unsent; // in SimulationThread.Unsent; tick thread only
    public IServerBase Server { get; }
    public Guid? AccountId { get; set; }
    public string Username { get; set; } = "";
    public IPlayerEntity? Player { get; set; }
    public string Locale { get; set; } = "en";
    public uint SessionKey { get; set; }
    public bool WarpPending { get; set; }


    public GameConnection(IServerBase server, TcpClient client, ILogger<GameConnection> logger,
        IWorld world,
        [FromKeyedServices(HostingOptions.MODE_GAME)]
        IPacketReader packetReader,
        ICacheManager cacheManager, EventSystem events, IOptionsMonitor<HostingOptions> hosting,
        IServiceProvider? services = null)
        : base(logger, packetReader,
            (hosting ?? throw new ArgumentNullException(nameof(hosting))).Get(HostingOptions.MODE_GAME))
    {
        _world = world;
        _log = logger;
        Server = server;
        _cacheManager = cacheManager;
        _events = events;
        _simulation = services?.GetService<SimulationThread>();
        var dropsToKick = hosting.Get(HostingOptions.MODE_GAME).PacketLimits.DroppedToKick;
        _droppedPacketScore = dropsToKick > 0 ? MovementValidator.DisconnectScore / dropsToKick : 0;
        Init(client);
    }

    protected override bool FlushesWithTheTick()
    {
        if (_simulation?.IsCurrent != true) return false; // the login, the ping of a stopped tick: at once
        if (!_unsent)
        {
            _unsent = true;
            _simulation.Unsent.Add(this);
        }

        return true;
    }

    /// <summary>The end of a tick that sent something here (<see cref="SimulationThread.SendUnsent"/>)</summary>
    internal void SendTick()
    {
        _unsent = false;
        FlushTick();
    }

    protected override bool LoggedIn => AccountId is not null;

    protected override bool IsPong(object packet) => packet is Pong;

    protected override void OnHandshakeFinished()
    {
        Server.CallConnectionListener(this);
        var pingInterval = TimeSpan.FromSeconds(NetworkingConstants.PingIntervalInSeconds);
        var ping = new Ping();
        lock (_pingLock)
        {
            // the connection may close on another thread while the handshake finishes: never schedule after that
            if (_closed) return;
            _pingEventId = _events.EnqueueEvent(() =>
            {
                Send(ping);
                return pingInterval;
            }, pingInterval, retryAfter: pingInterval);
        }
    }

    private void StopPing()
    {
        lock (_pingLock)
        {
            _closed = true;
            if (_pingEventId >= 0) _events.CancelEvent(_pingEventId);
            _pingEventId = -1;
        }
    }

    protected override async Task OnCloseAsync(bool expected = true)
    {
        // before any await: Close() does not wait for this method, and the ping must stop with the connection
        StopPing();

        // an EnterGame that runs after the close must not put this player in the world
        if (Player is PlayerEntity leaving) leaving.LeftTheGame = true;

        // Runs once per connection (Connection.Close is idempotent), for every way a connection ends: a lost
        // connection, a handler's Close() (anti-cheat, bad phase), a command and the server shutdown. So it saves
        // the player itself, whatever `expected` says: before, a handler's Close() only took the player out of the
        // world, and the save came from the second Close of the read loop, racing with the tick.
        // Each step on its own: a cache or database that fails at one of them never skips the ones after it.
        if (Player is { } player)
        {
            // The one way out of the game: when a command, a kick or a warp began it, this waits for that same one; a
            // player not in the world has nothing to save
            try
            {
                await _world.DespawnPlayerAsync(player);
            }
            catch (Exception e)
            {
                _log.LogError(e, "Closing the connection of {Name}: the logout save failed", player.Name);
            }

            // The Server store only: player:{id} (CachePlayerRepository, the write-behind queue) is this core's
            // cache, and the Shared store never holds it. What Shared holds for the player is the account session,
            // which EndSessionAsync below ends, or on a warp keeps for 30 s so the destination core can take it over.
            // One key: a DEL, not a SCAN of the whole database on every logout.
            await StepAsync("dropping the cached player",
                async () => await _cacheManager.Server.DelAsync($"player:{player.Player.Id}"));

            // a warp this close ran into ends first: whether the client got the Warp decides how the session ends
#pragma warning disable VSTHRD003 // it needs the tick, never this close
            if (player is PlayerEntity { Warping: { } warping }) await warping;
#pragma warning restore VSTHRD003

            // Only the map frees a player that was in the world. One that never was (the connection closed while
            // loading, or the entry was refused) is freed here: its scope, its place in the queue's sessions and its
            // subscriptions. Nothing to save: the despawn above left it as the database has it. Once: Dispose is idempotent.
            if (player is PlayerEntity { SpawnedOn: null } unplaced) unplaced.Dispose();
        }

        await StepAsync("ending the session", EndSessionAsync);

        Server.RemoveConnection(this);
    }

    private async Task StepAsync(string what, Func<Task> step)
    {
        try
        {
            await step();
        }
        catch (Exception e)
        {
            _log.LogError(e, "Closing connection {Id}: {Step} failed", Id, what);
        }
    }

    /// <summary>
    /// Ends the session in any phase. The token was consumed by TokenLogin (a warp reissued it before sending the
    /// Warp, see <see cref="SessionKeys"/>). Without a warp the account key goes, so auth accepts a new login.
    /// </summary>
    private async Task EndSessionAsync()
    {
        if (AccountId is not { } accountId || SessionKey == 0)
        {
            return;
        }

        // Compare and act in one step: the key may have expired and been issued again for a new login (another
        // session), and deleting that one let a third login in with the second still in the game: a dupe
        var accountTokenKey = $"account:token:{accountId}";
        var selectedPlayerKey = $"account:{accountId}:game:select:selected-player";
        if (WarpPending)
        {
            // The destination core may already own the session with this same key: never recreate token:{key}
            // here (a second connection could take it), only make sure nothing outlives a missed reconnect.
            if (await _cacheManager.Shared.ExpireIfEqualsAsync(accountTokenKey, SessionKey, ExpiresIn.ThirtySeconds) == 1)
            {
                await _cacheManager.Server.ExpireAsync(selectedPlayerKey, ExpiresIn.ThirtySeconds);
            }
        }
        else if (await _cacheManager.Shared.DelIfEqualsAsync(accountTokenKey, SessionKey) == 1)
        {
            await _cacheManager.Server.DelAsync(selectedPlayerKey);
            await _cacheManager.Shared.DelIfEqualsAsync(SessionManager.OwnerKey(accountId),
                SessionManager.Owner(Server, SessionKey));
        }
    }

    protected override async Task OnReceiveAsync(IPacketSerializable packet)
    {
        // after a Warp this connection only answers pings: the session continues on the connection that reconnects
        if (WarpPending && packet is not Pong) return;
        // and once a warp began the packets of this player change nothing any more: it is saved for the destination
        if (Player is PlayerEntity { WarpTo: not null } && packet is not Pong) return;

        // S1-60 (ADR-001): movement and combat go to the player's inbox for the tick (TickPacketHandlers). The other
        // packets run on the tick too (step 3), after the tick ran the ones before them, so the order of the
        // connection holds; their awaits (database, cache) let the tick go meanwhile
        if (Player is PlayerEntity player && player.QueuesForTheTick)
        {
            if (Phase == EPhase.GAME && TickPacketHandlers.RunsOnTheTick(packet))
            {
                if (!player.QueueForTheTick(new PlayerInbox.Item(packet, 0, 0)))
                {
                    _log.LogWarning("Closing the connection of {Name}: {Capacity} packets waiting for the tick",
                        player.Name, PlayerInbox.Capacity);
                    Close();
                }

                return;
            }

            if (!await player.Inbox.WaitUntilEmptyAsync())
            {
                _log.LogWarning("The tick did not run the packets of {Name} within {Timeout}", player.Name,
                    PlayerInbox.EmptyTimeout);
            }

            // checked again on the tick, where a warp begins. The warp waits for this handler before it saves
            await player.RunOnTheTickAsync(() => player.WarpTo is not null && packet is not Pong
                ? Task.CompletedTask
                : player.Handling = Server.CallListenerAsync(this, packet));
            return;
        }

        await Server.CallListenerAsync(this, packet);
    }

    /// <summary>S2-35: in game, a dropped packet counts on the abuse counter of the corrections and refused attacks</summary>
    protected override void OnPacketDropped(byte? header)
    {
        if (_droppedPacketScore > 0 && Player is PlayerEntity player) player.AddDroppedPacketAbuse(_droppedPacketScore);
    }

    protected override ServerClock GetClock()
    {
        return Server.Clock;
    }
}