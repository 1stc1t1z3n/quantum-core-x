using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using QuantumCore.API;
using QuantumCore.Auth.Persistence;
using QuantumCore.Auth.Persistence.Entities;
using QuantumCore.Cache;
using QuantumCore.Core.Networking;
using QuantumCore.Management;

namespace QuantumCore.Auth;

public sealed record ManagedAccount(Guid Id, string UserName, string MaskedEmail, bool LoginAllowed, DateTime CreatedUtc);

public sealed record ManagedSanction(Guid Id, Guid AccountId, string Kind, string Reason, string Author, DateTime StartsAtUtc,
    DateTime? EndsAtUtc, DateTime? RevokedAtUtc, string? RevokedBy, string? RevokeReason);

public sealed record ManagedSanctionOf(string UserName, ManagedSanction Sanction);

public sealed record ManagedAccountHit(Guid AccountId, string UserName, string State);

public sealed record ManagedAccountPage(IReadOnlyList<ManagedAccountHit> Hits, int Total);

public sealed record VerifyPasswordRequest(string UserName, string Password, string? PlayerAddress);

public sealed record VerifyPasswordResponse(string Outcome, Guid? AccountId = null, string? UserName = null, bool? LoginAllowed = null, bool? EmailConfirmed = null);

public sealed record FindEmailRequest(string Email);

public sealed record FindEmailResponse(Guid? AccountId);

/// <summary>The part of the management API (ADR-007) that belongs to the login: accounts, sanctions and the check of a password for the site</summary>
public sealed class AuthManagementModule(TimeProvider? time = null) : IManagementModule
{
    private const int MaxPage = 100;
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public void Map(ManagementRoutes routes)
    {
        ArgumentNullException.ThrowIfNull(routes);
        routes.Post("/accounts/verify", ManagementScope.Site, VerifyAsync, 4096);
        routes.Post("/accounts/find-by-email", ManagementScope.Read, FindByEmailAsync, 1024);
        routes.Get("/accounts/{id:guid}", ManagementScope.Read, AccountAsync);
        routes.Get("/accounts/{id:guid}/sanctions", ManagementScope.Read, SanctionsOfAsync);
        routes.Get("/sanctions", ManagementScope.Read, RecentSanctionsAsync);
        routes.Get("/players", ManagementScope.Read, SearchAsync);
    }

    /// <summary>The same counters as the login in the game (shared cache, per account and per address), so the site is no shortcut to guess passwords</summary>
    private async Task<IResult> VerifyAsync(ManagementCall call)
    {
        var body = await ManagementJson.ReadAsync<VerifyPasswordRequest>(call.Http);
        if (body is null || string.IsNullOrEmpty(body.UserName) || body.UserName.Length > 30 || string.IsNullOrEmpty(body.Password) ||
            body.Password.Length > 72 || !TryAddress(body.PlayerAddress, out var address))
            return Results.BadRequest();
        var account = await call.Services.GetRequiredService<AuthDbContext>().Accounts.AsNoTracking().Include(a => a.AccountStatus)
            .FirstOrDefaultAsync(a => a.Username == body.UserName, call.Token);
        var outcome = await CheckPasswordAsync(call, account?.Id, body.UserName, account?.Password, body.Password, address);
        if (outcome == "busy") return Results.StatusCode(StatusCodes.Status429TooManyRequests);
        if (outcome != "ok") return Reply(outcome);
        // an account that is sanctioned, unconfirmed or waiting to be deleted identifies itself all the same: it can appeal, confirm or give up
        var blocked = await call.Services.GetRequiredService<ISanctionService>().GetLoginBlockAsync(account!.Id, call.Token) is not null;
        var allowed = account.AccountStatus.AllowLogin && !blocked && account.EmailConfirmed && account.DeletionDueAt is null;
        return Reply("ok", account.Id, account.Username, allowed, account.EmailConfirmed);

        static IResult Reply(string outcome, Guid? id = null, string? name = null, bool? allowed = null, bool? confirmed = null) =>
            Results.Json(new VerifyPasswordResponse(outcome, id, name, allowed, confirmed), ManagementJson.Strict);
    }

    /// <summary>
    /// Checks a password against the counters of the login (shared cache, per account and per address): "ok", "wrong", "too-many-attempts" or
    /// "busy" (too many hashes at once). Always hashes, found or not (<paramref name="hash"/> null), and counts a failure for a name that does not exist.
    /// </summary>
    internal static async Task<string> CheckPasswordAsync(ManagementCall call, Guid? accountId, string name, string? hash, string password, IPAddress? address)
    {
        var limits = call.Services.GetRequiredService<IOptionsMonitor<HostingOptions>>().Get(HostingOptions.MODE_AUTH);
        var shared = call.Services.GetRequiredService<ICacheManager>().Shared;
        var ipKey = address is null ? null : LoginFailures.IpKey(address);
        if (ipKey is not null && limits.MaxLoginFailuresPerIp > 0 &&
            await LoginFailures.FailuresAsync(shared, ipKey, limits.MaxLoginFailuresPerIp) >= limits.MaxLoginFailuresPerIp)
            return "too-many-attempts";

        var accountKey = accountId is { } id ? LoginFailures.AccountKey(id) : LoginFailures.NameKey(name);
        if (limits.MaxLoginFailuresPerAccount > 0 &&
            await LoginFailures.FailuresAsync(shared, accountKey, limits.MaxLoginFailuresPerAccount) >= limits.MaxLoginFailuresPerAccount)
            return "too-many-attempts";

        bool valid;
        if (!await Hashing.WaitAsync(HashWait, call.Token)) return "busy";
        try
        {
            valid = BCrypt.Net.BCrypt.Verify(password, hash ?? DummyHash) && accountId is not null; // always hashes, found or not
        }
        catch (Exception e) when (e is ArgumentException or BCrypt.Net.SaltParseException)
        {
            valid = false;
        }
        finally
        {
            Hashing.Release();
        }

        if (!valid)
        {
            if (ipKey is not null) await LoginFailures.CountAsync(shared, ipKey, limits.MaxLoginFailuresPerIp, limits.LoginLockout);
            await LoginFailures.CountAsync(shared, accountKey, limits.MaxLoginFailuresPerAccount, limits.LoginLockout);
            return "wrong";
        }

        if (limits.MaxLoginFailuresPerAccount > 0) await shared.DelAsync(accountKey);
        return "ok";
    }

    private static readonly string DummyHash = BCrypt.Net.BCrypt.HashPassword("not-a-password");

    // a hash takes a whole core for a while: the site never gets more than a quarter of them at once
    internal static readonly SemaphoreSlim Hashing = new(Math.Max(1, Environment.ProcessorCount / 4));
    internal static readonly TimeSpan HashWait = TimeSpan.FromSeconds(2);

    /// <summary>
    /// The address of the player, written in full. One that cannot be a player's (this machine, 0.0.0.0) is refused: a
    /// site that sent its own would count every player's failures under it.
    /// </summary>
    internal static bool TryAddress(string? text, out IPAddress? address)
    {
        address = null;
        if (text is null) return true;
        if (!IPAddress.TryParse(text, out var parsed)) return false;
        if (parsed.IsIPv4MappedToIPv6) parsed = parsed.MapToIPv4();
        else if (parsed.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && parsed.ToString() != text) return false;
        if (IPAddress.IsLoopback(parsed) || parsed.Equals(IPAddress.Any) || parsed.Equals(IPAddress.IPv6Any)) return false;
        address = parsed;
        return true;
    }

    /// <summary>For the routes with limits per address: without one there would be nothing to count</summary>
    internal static bool TryRequiredAddress(string? text, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out IPAddress? address) =>
        TryAddress(text, out address) && address is not null;

    private static async Task<IResult> FindByEmailAsync(ManagementCall call)
    {
        var body = await ManagementJson.ReadAsync<FindEmailRequest>(call.Http);
        if (body is null || string.IsNullOrWhiteSpace(body.Email) || body.Email.Length > 100) return Results.BadRequest();
        var db = call.Services.GetRequiredService<AuthDbContext>();
#pragma warning disable CA1862 // EF translates ToLower, not Equals with a comparison
        var email = body.Email.Trim().ToLowerInvariant();
        var id = await db.Accounts.AsNoTracking().Where(a => a.Email.ToLower() == email).Select(a => (Guid?)a.Id)
            .FirstOrDefaultAsync(call.Token);
#pragma warning restore CA1862
        return Results.Json(new FindEmailResponse(id), ManagementJson.Strict);
    }

    private async Task<IResult> AccountAsync(ManagementCall call)
    {
        var id = Guid.Parse((string)call.Http.Request.RouteValues["id"]!);
        var db = call.Services.GetRequiredService<AuthDbContext>();
        var a = await db.Accounts.AsNoTracking().Include(x => x.AccountStatus).FirstOrDefaultAsync(x => x.Id == id, call.Token);
        if (a is null) return ManagementJson.NotFound("account-not-found");
        return Results.Json(new ManagedAccount(a.Id, a.Username, Mask(a.Email), a.AccountStatus.AllowLogin, Utc(a.CreatedAt)),
            ManagementJson.Strict);
    }

    private static async Task<IResult> SanctionsOfAsync(ManagementCall call)
    {
        var id = Guid.Parse((string)call.Http.Request.RouteValues["id"]!);
        if (!await call.Services.GetRequiredService<AuthDbContext>().Accounts.AsNoTracking().AnyAsync(a => a.Id == id, call.Token))
            return ManagementJson.NotFound("account-not-found");
        var history = await call.Services.GetRequiredService<ISanctionService>().HistoryAsync(id, call.Token);
        return Results.Json(history.OrderByDescending(s => s.StartsAt).Select(To), ManagementJson.Strict);
    }

    private static async Task<IResult> RecentSanctionsAsync(ManagementCall call)
    {
        var max = Math.Clamp(int.TryParse(call.Http.Request.Query["latest"], out var n) ? n : 20, 1, MaxPage);
        var db = call.Services.GetRequiredService<AuthDbContext>();
        var rows = await db.AccountSanctions.AsNoTracking().OrderByDescending(s => s.StartsAt).Take(max)
            .Select(s => new { s, s.Account.Username }).ToListAsync(call.Token);
        return Results.Json(rows.Select(r => new ManagedSanctionOf(r.Username, new ManagedSanction(r.s.Id, r.s.AccountId, KindName(r.s.Kind),
            r.s.Reason, r.s.Author, Utc(r.s.StartsAt), Utc(r.s.EndsAt), Utc(r.s.RevokedAt), r.s.RevokedBy, r.s.RevokeReason))),
            ManagementJson.Strict);
    }

    /// <summary>Accounts only: the characters are listed by the game server. An email is never accepted here</summary>
    private async Task<IResult> SearchAsync(ManagementCall call)
    {
        var q = call.Http.Request.Query;
        var text = q["text"].ToString().Trim();
        if (text.Contains('@') || text.Length > 64) return Results.BadRequest();
        var state = q["state"].ToString();
        if (state is not ("" or "active" or "suspended" or "banned")) return Results.BadRequest();
        var page = Math.Max(1, int.TryParse(q["page"], out var p) ? p : 1);
        var size = Math.Clamp(int.TryParse(q["size"], out var s) ? s : 50, 1, MaxPage);
        var now = _time.GetUtcNow().UtcDateTime;
        var db = call.Services.GetRequiredService<AuthDbContext>();

        IQueryable<Account> accounts = db.Accounts.AsNoTracking();
        if (text.Length > 0)
        {
            var like = text.ToLowerInvariant();
            accounts = Guid.TryParse(text, out var guid)
                ? accounts.Where(a => a.Id == guid)
#pragma warning disable CA1862
                : accounts.Where(a => a.Username.ToLower().Contains(like));
#pragma warning restore CA1862
        }

        accounts = state switch
        {
            "banned" => accounts.Where(a => db.AccountSanctions.Any(x => x.AccountId == a.Id && x.Kind == SanctionKind.BAN && x.RevokedAt == null && x.StartsAt <= now && (x.EndsAt == null || x.EndsAt > now))),
            "suspended" => accounts.Where(a => db.AccountSanctions.Any(x => x.AccountId == a.Id && x.Kind == SanctionKind.SUSPEND && x.RevokedAt == null && x.StartsAt <= now && (x.EndsAt == null || x.EndsAt > now))),
            "active" => accounts.Where(a => !db.AccountSanctions.Any(x => x.AccountId == a.Id && (x.Kind == SanctionKind.BAN || x.Kind == SanctionKind.SUSPEND) && x.RevokedAt == null && x.StartsAt <= now && (x.EndsAt == null || x.EndsAt > now))),
            _ => accounts
        };

        var ordered = accounts.OrderBy(a => a.Username);
        var total = await accounts.CountAsync(call.Token);
        var rows = await ordered.Skip((page - 1) * size).Take(size).Select(a => new { a.Id, a.Username }).ToListAsync(call.Token);
        var ids = rows.Select(r => r.Id).ToList();
        var inForce = await db.AccountSanctions.AsNoTracking().Where(x => ids.Contains(x.AccountId) && x.RevokedAt == null && x.StartsAt <= now &&
            (x.EndsAt == null || x.EndsAt > now) && (x.Kind == SanctionKind.BAN || x.Kind == SanctionKind.SUSPEND))
            .Select(x => new { x.AccountId, x.Kind }).ToListAsync(call.Token);
        string StateOf(Guid id) => inForce.Any(x => x.AccountId == id && x.Kind == SanctionKind.BAN) ? "banned"
            : inForce.Any(x => x.AccountId == id) ? "suspended" : "active";
        return Results.Json(new ManagedAccountPage([.. rows.Select(r => new ManagedAccountHit(r.Id, r.Username, StateOf(r.Id)))], total),
            ManagementJson.Strict);
    }

    private static ManagedSanction To(SanctionData s) => new(s.Id, s.AccountId, KindName(s.Kind), s.Reason, s.Author, Utc(s.StartsAt),
        Utc(s.EndsAt), Utc(s.RevokedAt), s.RevokedBy, s.RevokeReason);

    private static string KindName(SanctionKind kind) => kind switch { SanctionKind.SUSPEND => "suspend", SanctionKind.BAN => "ban", SanctionKind.MUTE => "mute", _ => "none" };

    private static DateTime? Utc(DateTime? value) => value is { } v ? DateTime.SpecifyKind(v, DateTimeKind.Utc) : null;
    private static DateTime Utc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);

    /// <summary>"ab***@example.com": enough to tell two accounts apart, not enough to write to the owner</summary>
    internal static string Mask(string email)
    {
        var at = email.IndexOf('@', StringComparison.Ordinal);
        return at <= 0 ? "***" : email[..Math.Min(2, at)] + "***" + email[at..];
    }
}
