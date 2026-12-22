using QuantumCore.API.Game.Types;
using System.Runtime.Serialization;
using EnumsNET;
using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.API.PluginTypes;
using QuantumCore.Auth.Packets;
using QuantumCore.Auth.Persistence;
using QuantumCore.Cache;
using QuantumCore.Caching;
using QuantumCore.Core.Networking;
using QuantumCore.Core.Utils;
using Microsoft.Extensions.Options;

namespace QuantumCore.Auth.PacketHandlers;

public enum LoginFailedBecause
{
    /// <summary>
    /// Invalid credentials
    /// </summary>
    [EnumMember(Value = "WRONGPWD")] INVALID_CREDENTIALS,

    /// <summary>
    /// Account is already logged in
    /// </summary>
    [EnumMember(Value = "ALREADY")] ALREADY_LOGGED_IN,

    /// <summary>
    /// Server has reached its maximum capacity
    /// TODO: implement this behavior
    /// </summary>
    [EnumMember(Value = "FULL")] FULL,

    /// <summary>
    /// S2-09: too many wrong logins from this IP or for this account. The original has no such lock; this is its
    /// nearest message, the client's LOGIN_FAILURE_BLOCK_ID ("A tua conta está bloqueada."). Also what an account
    /// with a suspension or a ban in force gets (S2-50), only after the password was right
    /// </summary>
    [EnumMember(Value = "BLOCK")] LOCKED,
}

[PacketPhase(EPhase.AUTH)]
public class LoginRequestHandler : IAuthPacketHandler<LoginRequest>
{
    private readonly IAccountRepository _accountRepository;
    private readonly ILogger<LoginRequestHandler> _logger;
    private readonly ICacheManager _cacheManager;
    private readonly IOptionsMonitor<HostingOptions> _hosting;
    private readonly ISanctionService _sanctions;

    private const int DROP_CONNECTION_AFTER_ATTEMPTS = 1;

    public LoginRequestHandler(IAccountRepository accountRepository, ILogger<LoginRequestHandler> logger,
        ICacheManager cacheManager, IOptionsMonitor<HostingOptions> hosting, ISanctionService sanctions)
    {
        _accountRepository = accountRepository;
        _logger = logger;
        _cacheManager = cacheManager;
        _hosting = hosting;
        _sanctions = sanctions;
    }

    public async Task ExecuteAsync(AuthPacketContext<LoginRequest> ctx, CancellationToken token = default)
    {
        var limits = _hosting.Get(HostingOptions.MODE_AUTH);
        var ipKey = LoginFailures.IpKey(ctx.Connection.RemoteIpAddress);
        var ipFailures = await LoginFailures.FailuresAsync(_cacheManager.Shared, ipKey, limits.MaxLoginFailuresPerIp);
        if (limits.MaxLoginFailuresPerIp > 0 && ipFailures >= limits.MaxLoginFailuresPerIp)
        {
            Refuse(ctx, limits);
            return;
        }

        var account = await _accountRepository.FindByNameAsync(ctx.Packet.Username);
        var accountKey = account is null ? LoginFailures.NameKey(ctx.Packet.Username) : LoginFailures.AccountKey(account.Id);
        // A locked account still lets in an IP without failures (when they are counted per IP): its owner gets in
        // from where nobody guessed, and a guess from a new IP counts there, so that IP is refused from then on. A
        // distributed attack keeps one guess per IP per lock, and cannot keep the owner out.
        if (limits.MaxLoginFailuresPerAccount > 0 &&
            (ipFailures > 0 || limits.MaxLoginFailuresPerIp <= 0) &&
            await LoginFailures.FailuresAsync(_cacheManager.Shared, accountKey, limits.MaxLoginFailuresPerAccount) >=
            limits.MaxLoginFailuresPerAccount)
        {
            Refuse(ctx, limits);
            return;
        }

        // Check if account was found
        if (account is null)
        {
            // Hash the password to prevent timing attacks
            BCrypt.Net.BCrypt.HashPassword(ctx.Packet.Password);

            _logger.LogDebug("Account {Username} not found", ctx.Packet.Username);
            await FailAsync(ctx, limits, ipKey, accountKey);
            return;
        }

        // Verify the password against the stored one
        bool valid;
        try
        {
            valid = BCrypt.Net.BCrypt.Verify(ctx.Packet.Password, account.Password);
        }
        catch (Exception e)
        {
            _logger.LogWarning("Failed to verify password for account {Username}: {Message}", ctx.Packet.Username,
                e.Message);
            valid = false;
        }

        // A wrong password stops here: it also went on to the ALREADY check below, and its second try dropped the
        // session in the game, so anyone who knew a username could kick that player
        if (!valid)
        {
            _logger.LogDebug("Wrong password supplied for account {Username}", ctx.Packet.Username);
            await FailAsync(ctx, limits, ipKey, accountKey);
            return;
        }

        // The right password clears the account's failures; not the IP's, or logging into one's own account
        // between tries would reset them
        if (limits.MaxLoginFailuresPerAccount > 0)
        {
            await _cacheManager.Shared.DelAsync(accountKey);
        }

        // Check account status stored in the database
        var status = account.AccountStatus.AllowLogin ? "" : account.AccountStatus.ClientStatus;

        // A suspension or a ban in force (S2-50): the same message as a locked account, and not the reason: it goes to
        // whoever proved the password, and the client has no place for it
        if (string.IsNullOrWhiteSpace(status) && await _sanctions.GetLoginBlockAsync(account.Id, token) is not null)
        {
            status = LoginFailedBecause.LOCKED.AsString(EnumFormat.EnumMemberValue)!;
        }

        // An account made on the site enters the game only after its email is confirmed, and one whose owner asked to delete it does not
        // enter while it waits (ADR-007): the same message as a locked account
        if (string.IsNullOrWhiteSpace(status) && (!account.EmailConfirmed || account.DeletionDueAt is not null))
        {
            status = LoginFailedBecause.LOCKED.AsString(EnumFormat.EnumMemberValue)!;
        }

        // Check if the account is already logged in
        var isAlreadyLoggedIn = await CheckExistingConnectionOfAsync(account);
        if (isAlreadyLoggedIn)
        {
            status = await DecideAlreadyLoggedInStatusAsync(account);
        }

        // If the status is not empty send a failed login response to the client
        if (!string.IsNullOrWhiteSpace(status))
        {
            ctx.Connection.Send(new LoginFailed { Status = status });

            return;
        }

        // Generate authentication token
        var authToken = CoreRandom.GenerateUInt32();

        // Store the auth token and relate the account to it, each with its TTL in one command: no core wipes these
        // at start any more, so a crash between a SET and its EXPIRE left the account in ALREADY forever and the
        // token reusable
        await _cacheManager.Server.SetAsync($"token:{authToken}",
            new Token
            {
                Username = account.Username, AccountId = account.Id, Ip = ctx.Connection.RemoteIpAddress.ToString(),
                Language = account.Language,
            }, ExpiresIn.ThirtySeconds);
        await _cacheManager.Shared.SetAsync($"account:token:{account.Id}", authToken, ExpiresIn.ThirtySeconds);

        // Send the auth token to the client and let it connect to our game server
        ctx.Connection.Send(new LoginSuccess { Key = authToken, Result = 1 });
        (ctx.Connection as QuantumCore.Core.Networking.Connection)?.NoteLogin(); // the interface is the API of the plugins: not changed for this
    }

    /// <summary>S2-09: a wrong password or an unknown account, counted on the IP, the account and the connection</summary>
    private async Task FailAsync(AuthPacketContext<LoginRequest> ctx, HostingOptions limits, string ipKey,
        string accountKey)
    {
        if (await LoginFailures.CountAsync(_cacheManager.Shared, ipKey, limits.MaxLoginFailuresPerIp,
                limits.LoginLockout))
        {
            _logger.LogWarning("Logins from {Ip} refused for {Lockout}: {Limit} wrong logins",
                ctx.Connection.RemoteIpAddress, limits.LoginLockout, limits.MaxLoginFailuresPerIp);
        }

        if (await LoginFailures.CountAsync(_cacheManager.Shared, accountKey,
                limits.MaxLoginFailuresPerAccount, limits.LoginLockout))
        {
            _logger.LogWarning("Logins for {Username} refused for {Lockout}: {Limit} wrong passwords",
                ctx.Packet.Username, limits.LoginLockout, limits.MaxLoginFailuresPerAccount);
        }

        ctx.Connection.Send(new LoginFailed
        {
            Status = LoginFailedBecause.INVALID_CREDENTIALS.AsString(EnumFormat.EnumMemberValue)!
        });
        CountOnTheConnection(ctx, limits);
    }

    /// <summary>S2-09: a login from a locked IP or for a locked account, refused before the password is checked</summary>
    private static void Refuse(AuthPacketContext<LoginRequest> ctx, HostingOptions limits)
    {
        ctx.Connection.Send(new LoginFailed { Status = LoginFailedBecause.LOCKED.AsString(EnumFormat.EnumMemberValue)! });
        CountOnTheConnection(ctx, limits);
    }

    /// <summary>The client reconnects for each try: a connection that keeps failing is a bot, closed</summary>
    private static void CountOnTheConnection(AuthPacketContext<LoginRequest> ctx, HostingOptions limits)
    {
        if (limits.MaxLoginFailuresPerConnection > 0 &&
            ++ctx.Connection.LoginFailures >= limits.MaxLoginFailuresPerConnection)
        {
            ctx.Connection.Close();
        }
    }

    private async Task<bool> CheckExistingConnectionOfAsync(AccountData account)
    {
        var isLoggedIn = await _cacheManager.Shared.ExistsAsync($"account:token:{account.Id}");

        return isLoggedIn == 1;
    }

    private async Task<string> DecideAlreadyLoggedInStatusAsync(AccountData account)
    {
        var attemptKey = $"account:attempt:success:{account.Id}";
        // increment the attempts in Shared cache
        var attempts = await _cacheManager.Shared.IncrAsync(attemptKey);
        // set expiration on the key
        await _cacheManager.Shared.ExpireAsync(attemptKey, ExpiresIn.OneMinute);

        // check if the attempts are less than the limit
        if (attempts <= DROP_CONNECTION_AFTER_ATTEMPTS)
        {
            return LoginFailedBecause.ALREADY_LOGGED_IN.AsString(EnumFormat.EnumMemberValue)!;
        }

        // Drop the old connection, but keep refusing: its core deletes the account key only after the logout save
        // (GameConnection.OnCloseAsync). Deleting it here let the new login load the database before that save, or
        // while the old session was still in the game on another core: a rollback or a dupe.
        await _cacheManager.PublishAsync("account:drop-connection", account.Id);
        await _cacheManager.Shared.DelAsync(attemptKey);

        return LoginFailedBecause.ALREADY_LOGGED_IN.AsString(EnumFormat.EnumMemberValue)!;
    }
}