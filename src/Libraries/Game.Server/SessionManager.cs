using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using QuantumCore.API;
using QuantumCore.Game.World.Entities;

namespace QuantumCore.Game;

public sealed class SessionManager : ILoadable, IDisposable
{
    private const string OWNER_PREFIX = "account:core:";

    /// <summary>How long <c>core:alive:{id}</c> lives without being renewed (every third of it)</summary>
    internal static readonly TimeSpan AliveTtl = TimeSpan.FromSeconds(15);

    private readonly ILogger _logger;
    private readonly ICacheManager _cacheManager;
    private readonly IGameServer _server;
    private readonly IServerBase _core;
    private readonly CancellationTokenSource _stop = new();
    private readonly string _instance = Guid.NewGuid().ToString("N");
    private Task _alive = Task.CompletedTask;
    private Task _recheck = Task.CompletedTask;
    private readonly IServiceScopeFactory? _scopes;
    private readonly TimeSpan _recheckEvery;

    /// <summary>How often the open sessions are checked against the sanctions, in case this core lost the message</summary>
    public static readonly TimeSpan RecheckInterval = TimeSpan.FromMinutes(5);

    public SessionManager(ILogger<SessionManager> logger, ICacheManager cacheManager, IGameServer server,
        IServerBase core, IServiceScopeFactory? scopes = null, TimeSpan? recheckEvery = null)
    {
        _scopes = scopes;
        _recheckEvery = recheckEvery ?? RecheckInterval;
        _logger = logger;
        _cacheManager = cacheManager;
        _server = server;
        _core = core;
    }

    /// <summary>Shared key naming the core that owns the account's session, beside <c>account:token</c> and with
    /// the same TTL. Its value is <see cref="Owner"/>.</summary>
    public static string OwnerKey(Guid accountId) => OWNER_PREFIX + accountId;

    /// <summary>The core (its advertised address and port, as in <c>maps:*</c>) and the session key it owns</summary>
    public static string Owner(IServerBase core, uint sessionKey)
    {
        ArgumentNullException.ThrowIfNull(core);
        return $"{CoreId(core)}/{sessionKey}";
    }

    private static string CoreId(IServerBase core) => $"{core.AdvertisedIpAddress}:{core.Port}";

    internal static string AliveKey(IServerBase core) => $"core:alive:{CoreId(core)}";

    private void OnAuthDrop(Guid accountId)
    {
        foreach (var connection in _server.Connections)
        {
            if (connection.AccountId == accountId) connection.Close();
        }
    }

    /// <summary>S2-50: the mute of the account changed; its entity reads it again the next time it speaks</summary>
    private void OnMuteChanged(Guid accountId)
    {
        foreach (var connection in _server.Connections)
        {
            if (connection.AccountId == accountId && connection is IGameConnection { Player: PlayerEntity player })
            {
                player.Mute.Invalidate();
            }
        }
    }

    public async Task LoadAsync(CancellationToken token = default)
    {
        _logger.LogInformation("Initialize session manager");
        var sharedSubscriber = _cacheManager.Shared.Subscribe();
        var serverSubscriber = _cacheManager.Server.Subscribe();

        await DropOwnSessionsAsync();

        // Register the session message handlers
        sharedSubscriber.Register<Guid>("account:drop-connection", OnAuthDrop);
        sharedSubscriber.Register<Guid>("account:mute-changed", OnMuteChanged);

        // Listen for session messages
        sharedSubscriber.Listen();
        serverSubscriber.Listen();
        if (_scopes is not null) _recheck = RecheckLoopAsync(_stop.Token);
    }

    /// <summary>
    /// The messages of sanctions go through the shared cache, and a core that was not listening at that moment (a
    /// restart, a cut connection) never heard it. So, every <see cref="RecheckInterval"/> and outside the tick: one
    /// call to the auth server with the accounts that are in this core, the ones with a suspension or ban in force are
    /// closed, and every mute is read again the next time its player speaks. If the auth server does not answer, the
    /// sessions are left as they are and the next pass tries again.
    /// </summary>
    private async Task RecheckLoopAsync(CancellationToken token)
    {
        using var timer = new PeriodicTimer(_recheckEvery);
        try
        {
            while (await timer.WaitForNextTickAsync(token)) await RecheckAsync(token);
        }
        catch (OperationCanceledException)
        {
            // stopping
        }
    }

    internal async Task RecheckAsync(CancellationToken token = default)
    {
        if (_scopes is null) return;
        var ids = new HashSet<Guid>();
        foreach (var connection in _server.Connections)
        {
            if (connection.AccountId is { } id) ids.Add(id);
            if (connection is IGameConnection { Player: PlayerEntity player }) player.Mute.Invalidate();
        }

        if (ids.Count == 0) return;
        try
        {
            await using var scope = _scopes.CreateAsyncScope();
            var blocked = await scope.ServiceProvider.GetRequiredService<ISanctionService>()
                .BlockedAmongAsync(ids, token);
            foreach (var id in blocked) OnAuthDrop(id);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _logger.LogWarning(e, "The sanctions of the open sessions could not be checked: trying again later");
        }
    }

    /// <summary>
    /// Frees the accounts whose session this core had when it went down. Before, every core wiped all of
    /// <c>account:*</c> (and <c>token:*</c>) when it started, and the cache is shared: restarting one core let the
    /// players online on another log in a second time, two sessions saving over each other (a dupe). A key without
    /// an owner (written before this) is left to its TTL, and so are login and warp tokens (30 s). When the id of
    /// this core may not be its own (an unspecified address, or another live core with the same id), nothing is
    /// freed: the keys wait for their TTL.
    /// </summary>
    private async Task DropOwnSessionsAsync()
    {
        var address = _core.AdvertisedIpAddress;
        if (address is null || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any))
        {
            _logger.LogWarning(
                "This core advertises no address of its own ({Address}): its sessions are not freed at start, " +
                "they expire on their own. Set Hosting:AdvertisedIpAddress", address);
            return;
        }

        // ponytail: two cores with the same id starting in the same instant both see no other; a SET NX lease if
        // that ever happens
        var aliveKey = AliveKey(_core);
        var other = await _cacheManager.Shared.GetAsync<string>(aliveKey);
        await _cacheManager.Shared.SetAsync(aliveKey, _instance, AliveTtl);
        _alive = KeepAliveAsync(aliveKey, _stop.Token);
        if (other is not null)
        {
            // also this core itself, restarted within the TTL: its sessions then wait for their TTL too
            _logger.LogError(
                "Another core is alive with the id {CoreId}: no session is freed at start. Give each core its own " +
                "Hosting:AdvertisedIpAddress and Port", CoreId(_core));
            return;
        }

        var mine = CoreId(_core) + "/";
        foreach (var ownerKey in await _cacheManager.Shared.KeysAsync(OWNER_PREFIX + "*"))
        {
            var owner = await _cacheManager.Shared.GetAsync<string>(ownerKey);
            if (owner is null || !owner.StartsWith(mine, StringComparison.Ordinal) ||
                !uint.TryParse(owner.AsSpan(mine.Length), out var sessionKey))
            {
                continue;
            }

            var accountId = ownerKey[OWNER_PREFIX.Length..];
            // One step, only while the owner is still this core: a warp's destination may take the session (same
            // key) at any moment, and then it is not this core's to free. A newer session (after a /logout here)
            // has another key and is left alone too.
            if (await _cacheManager.Shared.DelIfEqualsAsync(ownerKey, owner, $"account:token:{accountId}",
                    sessionKey) == 2)
            {
                await _cacheManager.Server.DelAsync($"account:{accountId}:game:select:selected-player");
            }
        }
    }

    private async Task KeepAliveAsync(string aliveKey, CancellationToken token)
    {
        using var timer = new PeriodicTimer(AliveTtl / 3);
        try
        {
            while (await timer.WaitForNextTickAsync(token))
            {
                try
                {
                    await _cacheManager.Shared.SetAsync(aliveKey, _instance, AliveTtl);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    _logger.LogWarning(e, "Could not renew {AliveKey}", aliveKey);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // stopping
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _stop.Dispose();
    }
}
