using System.Net;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using QuantumCore.API;
using QuantumCore.API.Game.Guild;
using QuantumCore.API.Game.Types;
using QuantumCore.API.Game.World;
using QuantumCore.API.Packets;
using QuantumCore.API.PluginTypes;
using QuantumCore.Cache;
using QuantumCore.Caching;
using QuantumCore.Core.Networking;
using QuantumCore.Extensions;
using QuantumCore.Game.Extensions;

namespace QuantumCore.Game.PacketHandlers;

[PacketPhase(EPhase.LOGIN)]
public class TokenLoginHandler : IGamePacketHandler<TokenLogin>
{
    private readonly ILogger<TokenLoginHandler> _logger;
    private readonly ICacheManager _cacheManager;
    private readonly IWorld _world;
    private readonly IPlayerManager _playerManager;
    private readonly IGuildManager _guildManager;
    private readonly IOptionsMonitor<HostingOptions> _hosting;
    private readonly ISanctionService? _sanctions;
    private readonly Language _defaultLanguage;

    public TokenLoginHandler(ILogger<TokenLoginHandler> logger, ICacheManager cacheManager, IWorld world,
        IPlayerManager playerManager, IGuildManager guildManager, IOptionsMonitor<HostingOptions> hosting,
        ISanctionService? sanctions = null, IOptions<GameOptions>? game = null)
    {
        _defaultLanguage = Languages.Parse(game?.Value.DefaultLanguage) ?? Language.Pt;
        _logger = logger;
        _cacheManager = cacheManager;
        _world = world;
        _playerManager = playerManager;
        _guildManager = guildManager;
        _hosting = hosting;
        _sanctions = sanctions;
    }

    /// <summary>
    /// S2-09 (ADR-002): a refused TokenLogin counts on the IP's login failures, with the wrong passwords at the
    /// auth, which then refuses that IP's logins. Not refused here: the key is bound to the IP that logged in, so
    /// guessing one from elsewhere gets nothing, and a player who shares the IP keeps changing cores (warps).
    /// </summary>
    private async Task RefuseAsync(GamePacketContext<TokenLogin> ctx)
    {
        ctx.Connection.Close();
        var limits = _hosting.Get(HostingOptions.MODE_GAME);
        await LoginFailures.CountAsync(_cacheManager.Shared, LoginFailures.IpKey(ctx.Connection.RemoteIpAddress),
            limits.MaxLoginFailuresPerIp, limits.LoginLockout);
    }

    public async Task ExecuteAsync(GamePacketContext<TokenLogin> ctx, CancellationToken cancellationToken = default)
    {
        var key = $"token:{ctx.Packet.Key}";

        if (await _cacheManager.Server.ExistsAsync(key) <= 0)
        {
            _logger.LogWarning("Received invalid or already used auth token for {Username}", ctx.Packet.Username);
            await RefuseAsync(ctx);
            return;
        }

        // Verify that the given token is for the given user
        var token = await _cacheManager.Server.GetAsync<Token>(key);
        var accountTokenKey = $"account:token:{token.AccountId}";
        if (!string.Equals(token.Username, ctx.Packet.Username, StringComparison.OrdinalIgnoreCase))
        {
            _logger.LogWarning(
                "Received invalid auth token, username does not match {TokenUsername} != {PacketUserName}",
                token.Username, ctx.Packet.Username);
            await RefuseAsync(ctx);
            return;
        }

        // Prevent cross client token forgery. Without an account key (expired, or freed by the origin of a warp that
        // restarted) the session is nobody's: entering without one let auth accept a second login (a dupe).
        var validSession = await _cacheManager.Shared.GetAsync<uint>(accountTokenKey);
        if (validSession != ctx.Packet.Key)
        {
            _logger.LogWarning("Received auth token that is not the current session of {Username}", token.Username);
            await RefuseAsync(ctx);
            return;
        }

        // Only the client that logged in at auth (or warped) may use the key. Checked before the key is consumed,
        // so someone else who captured it cannot burn it either. A token without an IP fails closed.
        if (!IPAddress.TryParse(token.Ip, out var tokenIp) || !tokenIp.Equals(ctx.Connection.RemoteIpAddress))
        {
            _logger.LogWarning("Received auth token for {Username} from another IP address", token.Username);
            await RefuseAsync(ctx);
            return;
        }

        // S2-50: a suspension or a ban given after the auth server issued the token (or while the player warped between
        // cores) is checked here, at the door of the game, with the auth server's data. If the auth server does not
        // answer, the entry is refused (the connection closes, the token is kept for a new try): a sanction must not be
        // skipped because a call failed. The reason is never sent to the client.
        if (_sanctions is not null)
        {
            SanctionData? block;
            try
            {
                block = await _sanctions.GetLoginBlockAsync(token.AccountId, cancellationToken);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                _logger.LogWarning(e, "The sanctions of {Username} could not be read: entry refused", token.Username);
                ctx.Connection.Close();
                return;
            }

            if (block is not null)
            {
                _logger.LogWarning("Refused the entry of {Username}: a sanction is in force", token.Username);
                await _cacheManager.Server.DelAsync(key);
                await _cacheManager.Shared.DelIfEqualsAsync(accountTokenKey, ctx.Packet.Key); // the account key does not outlive the refusal
                ctx.Connection.Close();
                return;
            }
        }

        // The token is single use: whoever deletes it owns the session, so a replay or a second connection
        // with the same key finds nothing. GameConnection.OnCloseAsync issues it again only for a warp.
        if (await _cacheManager.Server.DelAsync(key) == 0)
        {
            _logger.LogWarning("Received already used auth token for {Username}", token.Username);
            await RefuseAsync(ctx);
            return;
        }

        _logger.LogDebug("Received valid auth token");

        // Which core owns the session: only that one frees it when it restarts (SessionManager). Written before the
        // account key is kept, so a warp's origin that restarts now either sees this core as the owner (and leaves
        // the session alone) or freed the account key first (and the check below closes this connection).
        var ownerKey = SessionManager.OwnerKey(token.AccountId);
        var owner = SessionManager.Owner(ctx.Connection.Server, ctx.Packet.Key);
        await _cacheManager.Shared.SetAsync(ownerKey, owner, ExpiresIn.OneDay);
        if (await _cacheManager.Shared.ExpireIfEqualsAsync(accountTokenKey, ctx.Packet.Key, ExpiresIn.OneDay) == 0)
        {
            await _cacheManager.Shared.DelIfEqualsAsync(ownerKey, owner);
            _logger.LogWarning("The session of {Username} ended before it entered this core", token.Username);
            ctx.Connection.Close();
            return;
        }

        // Store the username and id for later reference
        ctx.Connection.Username = token.Username;
        ctx.Connection.AccountId = token.AccountId;
        ctx.Connection.SessionKey = ctx.Packet.Key;
        ctx.Connection.Locale = Languages.Code(Languages.Parse(token.Language) ?? _defaultLanguage);
        (ctx.Connection as QuantumCore.Core.Networking.Connection)?.NoteLogin(); // the interface is the API of the plugins: not changed for this

        _logger.LogDebug("Logged in user {UserName} ({AccountId})", token.Username, token.AccountId);

        // One live connection per account: the account's other connections are closed, and waited for,
        // before the characters are loaded, so what they save is in the database by then. The login is refused
        // when one takes too long to close.
        if (!await CloseOtherConnectionsOfAccountAsync(ctx.Connection, token.AccountId) ||
            await _cacheManager.Shared.GetAsync<uint>(accountTokenKey) != ctx.Packet.Key)
        {
            _logger.LogWarning("The previous connection of {Username} did not end, refusing this login", token.Username);
            ctx.Connection.Close(); // ends the session: the account key goes with it
            return;
        }

        // Load players of account
        var characters = new Characters();
        var charactersFromCacheOrDb = await _playerManager.GetPlayersAsync(token.AccountId);
        foreach (var player in charactersFromCacheOrDb)
        {
            var host = _world.GetMapHost(player.PositionX, player.PositionY);

            var guild = await _guildManager.GetGuildForPlayerAsync(player.Id, cancellationToken);
            var slot = (int)player.Slot;
            characters.CharacterList[slot] = player.ToCharacter();
            var advertisedIp = ResolveAdvertisedAddress(host.Ip, ctx.Connection.BoundIpAddress);
            characters.CharacterList[slot].Ip = BitConverter.ToInt32(advertisedIp.GetAddressBytes());
            characters.CharacterList[slot].Port = host.Port;
            characters.GuildIds[slot] = guild?.Id ?? 0;
            characters.GuildNames[slot] = guild?.Name ?? "";
        }

        // When there are no characters belonging to the account, the empire status is stored in the cache.
        var empire = EEmpire.SHINSOO;
        if (charactersFromCacheOrDb.Length > 0)
        {
            empire = charactersFromCacheOrDb[0].Empire;
            await _cacheManager.Server.SetAsync($"account:{ctx.Connection.AccountId}:game:select:selected-player",
                charactersFromCacheOrDb[0].Id);
        }

        // TODO:: set player id to character?
        ctx.Connection.Send(new Empire { EmpireId = empire });
        ctx.Connection.SetPhase(EPhase.SELECT);
        ctx.Connection.Send(characters);
    }

    private static async Task<bool> CloseOtherConnectionsOfAccountAsync(IGameConnection self, Guid accountId)
    {
        var closing = (self.Server as IGameServer)?.Connections
            .Where(c => !ReferenceEquals(c, self) && c.AccountId == accountId)
            .OfType<Connection>().Select(c =>
            {
                c.Close();
                return c.Closing;
            }).ToArray() ?? [];
        try
        {
            await Task.WhenAll(closing).WaitAsync(OtherConnectionCloseTimeout);
            return true;
        }
        catch (TimeoutException)
        {
            return false;
        }
    }

    private static readonly TimeSpan OtherConnectionCloseTimeout = TimeSpan.FromSeconds(10);

    private static IPAddress ResolveAdvertisedAddress(IPAddress mapHostAddress, IPAddress connectionLocalAddress)
    {
        if (mapHostAddress.Equals(IPAddress.Any) || mapHostAddress.Equals(IPAddress.IPv6Any))
        {
            return connectionLocalAddress;
        }

        return mapHostAddress;
    }
}