﻿using Microsoft.Extensions.Logging;
using QuantumCore.API;

namespace QuantumCore.Game;

public class SessionManager : ILoadable
{
    private const string OWNER_PREFIX = "account:core:";

    private readonly ILogger _logger;
    private readonly ICacheManager _cacheManager;
    private readonly IGameServer _server;
    private readonly IServerBase _core;

    public SessionManager(ILogger<SessionManager> logger, ICacheManager cacheManager, IGameServer server,
        IServerBase core)
    {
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

    private void OnAuthDrop(Guid accountId)
    {
        var connection = _server.Connections.FirstOrDefault(x => x.AccountId == accountId);

        connection?.Close();
    }

    public async Task LoadAsync(CancellationToken token = default)
    {
        _logger.LogInformation("Initialize session manager");
        var sharedSubscriber = _cacheManager.Shared.Subscribe();
        var serverSubscriber = _cacheManager.Server.Subscribe();

        await DropOwnSessionsAsync();

        // Register the session message handlers
        sharedSubscriber.Register<Guid>("account:drop-connection", OnAuthDrop);

        // Listen for session messages
        sharedSubscriber.Listen();
        serverSubscriber.Listen();
    }

    /// <summary>
    /// Frees the accounts whose session this core had when it went down. Before, every core wiped all of
    /// <c>account:*</c> (and <c>token:*</c>) when it started, and the cache is shared: restarting one core let the
    /// players online on another log in a second time, two sessions saving over each other (a dupe). A key without
    /// an owner (written before this) is left to its TTL, and so are login and warp tokens (30 s).
    /// </summary>
    private async Task DropOwnSessionsAsync()
    {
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
            // Only the session this core had: a newer one (after a /logout here) belongs to whoever has it now
            if (await _cacheManager.Shared.DelIfEqualsAsync($"account:token:{accountId}", sessionKey) == 1)
            {
                await _cacheManager.Server.DelAsync($"account:{accountId}:game:select:selected-player");
            }

            await _cacheManager.Shared.DelIfEqualsAsync(ownerKey, owner);
        }
    }
}
