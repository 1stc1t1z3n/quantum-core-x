using System.Net;
using Microsoft.Extensions.Logging;
using QuantumCore.API;
using QuantumCore.API.Game.Guild;
using QuantumCore.API.Game.Types;
using QuantumCore.API.Game.World;
using QuantumCore.API.Packets;
using QuantumCore.API.PluginTypes;
using QuantumCore.Cache;
using QuantumCore.Caching;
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

    public TokenLoginHandler(ILogger<TokenLoginHandler> logger, ICacheManager cacheManager, IWorld world,
        IPlayerManager playerManager, IGuildManager guildManager)
    {
        _logger = logger;
        _cacheManager = cacheManager;
        _world = world;
        _playerManager = playerManager;
        _guildManager = guildManager;
    }

    public async Task ExecuteAsync(GamePacketContext<TokenLogin> ctx, CancellationToken cancellationToken = default)
    {
        var key = $"token:{ctx.Packet.Key}";

        if (await _cacheManager.Server.ExistsAsync(key) <= 0)
        {
            _logger.LogWarning("Received invalid or already used auth token for {Username}", ctx.Packet.Username);
            ctx.Connection.Close();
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
            ctx.Connection.Close();
            return;
        }

        // Prevent cross client token forgery. Without an account key (expired, or freed by the origin of a warp that
        // restarted) the session is nobody's: entering without one let auth accept a second login (a dupe).
        var validSession = await _cacheManager.Shared.GetAsync<uint>(accountTokenKey);
        if (validSession != ctx.Packet.Key)
        {
            _logger.LogWarning("Received auth token that is not the current session of {Username}", token.Username);
            ctx.Connection.Close();
            return;
        }

        // Only the client that logged in at auth (or warped) may use the key. Checked before the key is consumed,
        // so someone else who captured it cannot burn it either. A token without an IP fails closed.
        if (!IPAddress.TryParse(token.Ip, out var tokenIp) || !tokenIp.Equals(ctx.Connection.RemoteIpAddress))
        {
            _logger.LogWarning("Received auth token for {Username} from another IP address", token.Username);
            ctx.Connection.Close();
            return;
        }

        // The token is single use: whoever deletes it owns the session, so a replay or a second connection
        // with the same key finds nothing. GameConnection.OnCloseAsync issues it again only for a warp.
        if (await _cacheManager.Server.DelAsync(key) == 0)
        {
            _logger.LogWarning("Received already used auth token for {Username}", token.Username);
            ctx.Connection.Close();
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

        _logger.LogDebug("Logged in user {UserName} ({AccountId})", token.Username, token.AccountId);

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

    private static IPAddress ResolveAdvertisedAddress(IPAddress mapHostAddress, IPAddress connectionLocalAddress)
    {
        if (mapHostAddress.Equals(IPAddress.Any) || mapHostAddress.Equals(IPAddress.IPv6Any))
        {
            return connectionLocalAddress;
        }

        return mapHostAddress;
    }
}