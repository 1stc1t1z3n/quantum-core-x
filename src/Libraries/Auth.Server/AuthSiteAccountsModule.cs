using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using QuantumCore.API;
using QuantumCore.Auth.Email;
using QuantumCore.Auth.Persistence;
using QuantumCore.Auth.Persistence.Entities;
using QuantumCore.Cache;
using QuantumCore.Core.Networking;
using QuantumCore.Management;

namespace QuantumCore.Auth;

public sealed record RegisterRequest(string UserName, string Email, string Password, string? PlayerAddress, string? Language = null);

public sealed record ChangePasswordRequest(string OldPassword, string NewPassword, string? PlayerAddress, string? Language = null);

public sealed record ForgotPasswordRequest(string Identifier, string? PlayerAddress, string? Language = null);

public sealed record ResetPasswordRequest(string Identifier, string Code, string NewPassword, string? PlayerAddress, string? Language = null);

public sealed record CodeRequest(string Code);

public sealed record SendCodeRequest(string? Language = null);

public sealed record PasswordProofRequest(string Password, string? PlayerAddress);

/// <summary>Every answer of these routes: a stable word the site follows (see the ADR). <c>DueUtc</c> only for a scheduled deletion</summary>
public sealed record SiteResult(string Result, Guid? AccountId = null, DateTime? DueUtc = null);

public sealed record PlayerSanctionView(Guid Id, string Kind, string Reason, DateTime StartsAtUtc, DateTime? EndsAtUtc);

/// <summary>What the owner sees of the account. The characters are the game server's (<c>/accounts/mine/{id}/characters</c>)</summary>
public sealed record OwnAccount(Guid Id, string UserName, string MaskedEmail, bool EmailConfirmed, DateTime CreatedUtc,
    DateTime? DeletionDueUtc, IReadOnlyList<PlayerSanctionView> ActiveSanctions);

/// <summary>
/// The account of the player for the site (ADR-007, scope Site). The credential of the site is not enough to take an account: the login
/// server asks for the proof itself. A password is changed with the old one (or with a code sent to the owner's email by this server), an
/// email is confirmed with a code, a deletion is asked or given up with the password. Every answer is the same whether the account exists
/// where that matters, and a hash is always calculated.
/// </summary>
public sealed partial class AuthSiteAccountsModule(IConfiguration configuration, TimeProvider? time = null) : IManagementModule
{
    public const int BcryptCost = 12, DeletionDays = 30, UnconfirmedHours = 24, RegistrationsPerHourPerAddress = 5;
    public const int PerAccountPerHour = 10, PerCredentialPerHour = 300, MaxCodeAttempts = 5;
    private static readonly TimeSpan ConfirmLife = TimeSpan.FromHours(24), ResetLife = TimeSpan.FromMinutes(30);
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private static readonly Regex UserNameRule = UserNameRegex();

    [GeneratedRegex("^[A-Za-z0-9_]{4,30}$")]
    private static partial Regex UserNameRegex();

    private bool EmailAvailable => configuration["Email:Folder"] is { Length: > 0 } || configuration["Email:Smtp:Host"] is { Length: > 0 };

    public void Map(ManagementRoutes routes)
    {
        ArgumentNullException.ThrowIfNull(routes);
        routes.Post("/accounts", ManagementScope.Site, RegisterAsync, 2048);
        routes.Get("/accounts/mine/{id:guid}", ManagementScope.Site, OwnAsync);
        routes.Post("/accounts/mine/{id:guid}/email/send-code", ManagementScope.Site, SendConfirmationAsync, 512);
        routes.Post("/accounts/mine/{id:guid}/email/confirm", ManagementScope.Site, ConfirmEmailAsync, 512);
        routes.Put("/accounts/mine/{id:guid}/password", ManagementScope.Site, ChangePasswordAsync, 1024);
        routes.Post("/accounts/forgot-password", ManagementScope.Site, ForgotPasswordAsync, 1024);
        routes.Post("/accounts/reset-password", ManagementScope.Site, ResetPasswordAsync, 1024);
        routes.Post("/accounts/mine/{id:guid}/deletion", ManagementScope.Site, RequestDeletionAsync, 512);
        routes.Post("/accounts/mine/{id:guid}/deletion/cancel", ManagementScope.Site, CancelDeletionAsync, 512);
    }

    private static Guid Id(ManagementCall call) => Guid.Parse((string)call.Http.Request.RouteValues["id"]!);

    private static IResult Reply(string result, Guid? id = null, DateTime? due = null) => Results.Json(new SiteResult(result, id, due), ManagementJson.Strict);

    private static string Lang(string? language) => language is "pt" ? "pt" : "en";

    /// <summary>The client takes 16 characters at most; the site asks for 10 to 16 of printable ASCII</summary>
    private static bool PasswordOk(string? password) => password is { Length: >= 10 and <= 16 } && password.All(c => c is > ' ' and <= '~');

    private static bool EmailOk(string? email) =>
        email is { Length: >= 5 and <= 100 } && email.Count(c => c == '@') == 1 && !email.StartsWith('@') && !email.EndsWith('@') &&
        email.All(c => c is > ' ' and <= '~') && email[(email.IndexOf('@', StringComparison.Ordinal) + 1)..].Contains('.', StringComparison.Ordinal);

    /// <summary>
    /// A cap that does not depend on what the site says (the address is declared by the site): per account and for the whole credential,
    /// per hour. False when it is over.
    /// </summary>
    private static async Task<bool> WithinCapsAsync(ManagementCall call, string purpose, string subject, int perCredential = PerCredentialPerHour)
    {
        var shared = call.Services.GetRequiredService<ICacheManager>().Shared;
        var one = await shared.IncrAsync($"site-cap:{purpose}:{subject}", TimeSpan.FromHours(1));
        var all = await shared.IncrAsync($"site-cap:{purpose}:all", TimeSpan.FromHours(1));
        return one <= PerAccountPerHour && all <= perCredential;
    }

    /// <summary>The hash of a password, or null when too many are being made already (the same few cores as the checks)</summary>
    private static async Task<string?> HashAsync(string password, CancellationToken token)
    {
        if (!await AuthManagementModule.Hashing.WaitAsync(AuthManagementModule.HashWait, token)) return null;
        try
        {
            return BCrypt.Net.BCrypt.HashPassword(password, BcryptCost);
        }
        finally
        {
            AuthManagementModule.Hashing.Release();
        }
    }

    // ---- the codes: hashed, short, once, a few tries ----

    private static string HashCode(Guid account, short purpose, string code) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{account:N}:{purpose}:{code}")));

    /// <summary>A new code replaces the unused ones of the same purpose; the caller saves (the row goes in the same unit as the email)</summary>
    private string Issue(AuthDbContext db, Guid account, short purpose, TimeSpan life)
    {
        var now = _time.GetUtcNow().UtcDateTime;
        var code = RandomNumberGenerator.GetInt32(100_000_000).ToString("D8", System.Globalization.CultureInfo.InvariantCulture);
        db.AccountCodes.RemoveRange(db.AccountCodes.Where(x => x.AccountId == account && x.Purpose == purpose && x.UsedAt == null));
        db.AccountCodes.Add(new AccountCode
        {
            Id = Guid.NewGuid(), AccountId = account, Purpose = purpose, CodeHash = HashCode(account, purpose, code), CreatedAt = now, ExpiresAt = now + life,
        });
        return code;
    }

    private async Task<bool> RedeemAsync(AuthDbContext db, Guid account, short purpose, string code, CancellationToken token)
    {
        var now = _time.GetUtcNow().UtcDateTime;
        var row = await db.AccountCodes.AsNoTracking().Where(x => x.AccountId == account && x.Purpose == purpose && x.UsedAt == null && x.ExpiresAt > now)
            .OrderByDescending(x => x.CreatedAt).FirstOrDefaultAsync(token);
        if (row is null) return false;
        // the try is counted first and atomically: parallel guesses share the few that are allowed
        if (await db.AccountCodes.Where(x => x.Id == row.Id && x.UsedAt == null && x.Attempts < MaxCodeAttempts)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Attempts, x => (short)(x.Attempts + 1)), token) == 0) return false;
        if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(row.CodeHash), Encoding.ASCII.GetBytes(HashCode(account, purpose, code)))) return false;
        return await db.AccountCodes.Where(x => x.Id == row.Id && x.UsedAt == null).ExecuteUpdateAsync(s => s.SetProperty(x => x.UsedAt, now), token) == 1;
    }

    private void Event(AuthDbContext db, Guid account, string kind) =>
        db.AccountEvents.Add(new AccountEvent { Id = Guid.NewGuid(), AccountId = account, Kind = kind, At = _time.GetUtcNow().UtcDateTime });

    private static void Mail(AuthDbContext db, EmailMessage message, DateTime now) =>
        db.EmailOutbox.Add(new EmailOutboxEntry
        {
            Id = Guid.NewGuid(), Recipient = message.To, Subject = message.Subject, Body = message.Body, CreatedAt = now, NextAttemptAt = now,
        });

    // ---- register and confirm ----

    private async Task<IResult> RegisterAsync(ManagementCall call)
    {
        var body = await ManagementJson.ReadAsync<RegisterRequest>(call.Http);
        if (body is null || !AuthManagementModule.TryAddress(body.PlayerAddress ?? "", out var address) || address is null) return Results.BadRequest();
        if (!EmailAvailable) return Reply("email-unavailable");
        var shared = call.Services.GetRequiredService<ICacheManager>().Shared;
        // by address (IPv6 by /64, like the logins), and for the whole credential whatever address the site says
        if (await shared.IncrAsync("register:" + LoginFailures.IpKey(address), TimeSpan.FromHours(1)) > RegistrationsPerHourPerAddress ||
            await shared.IncrAsync("site-cap:register:all", TimeSpan.FromHours(1)) > 200) return Reply("too-many-attempts");
        // the hash before the rest, always: the time says nothing about the name or the email being taken
        if (await HashAsync(PasswordOk(body.Password) ? body.Password : "refused-password", call.Token) is not { } hash)
            return Results.StatusCode(StatusCodes.Status429TooManyRequests);
        if (!UserNameRule.IsMatch(body.UserName ?? "") || !EmailOk(body.Email) || !PasswordOk(body.Password)) return Reply("refused");

        var db = call.Services.GetRequiredService<AuthDbContext>();
        var now = _time.GetUtcNow().UtcDateTime;
        var name = (body.UserName ?? "").ToLowerInvariant();
        var email = (body.Email ?? "").Trim().ToLowerInvariant();
        // an account that was not confirmed in time frees its name and its email
        var stale = now.AddHours(-UnconfirmedHours);
#pragma warning disable CA1862 // EF translates ToLower, not Equals with a comparison
        try
        {
            await db.Accounts.Where(a => !a.EmailConfirmed && a.CreatedAt < stale && (a.Username.ToLower() == name || a.Email.ToLower() == email))
                .ExecuteDeleteAsync(call.Token);
        }
        catch (DbUpdateException)
        {
            // it has something that holds it (a sanction): it stays and the name stays taken
        }

        if (await db.Accounts.AnyAsync(a => a.Username.ToLower() == name, call.Token)) return Reply("name-taken");
        if (await db.Accounts.AnyAsync(a => a.Email.ToLower() == email, call.Token)) return Reply("email-taken");
#pragma warning restore CA1862
        var account = new Account
        {
            Id = Guid.NewGuid(), Username = body.UserName!, Password = hash, Email = body.Email!.Trim(), Status = 1, EmailConfirmed = false,
            Language = body.Language is "pt" or "en" ? body.Language : null, CreatedAt = now, UpdatedAt = now, DeleteCode = RandomNumberGenerator.GetInt32(10_000_000).ToString("D7", System.Globalization.CultureInfo.InvariantCulture),
        };
        db.Accounts.Add(account);
        Mail(db, EmailTexts.ConfirmEmail(account.Email, Lang(body.Language ?? account.Language), Issue(db, account.Id, AccountCode.ConfirmEmail, ConfirmLife)), now);
        try
        {
            await db.SaveChangesAsync(call.Token);
        }
        catch (DbUpdateException)
        {
            return Reply("name-taken"); // two at once with the same name: the other won
        }

        return Reply("created", account.Id);
    }

    private async Task<IResult> SendConfirmationAsync(ManagementCall call)
    {
        var id = Id(call);
        var body = await ManagementJson.ReadAsync<SendCodeRequest>(call.Http);
        if (body is null) return Results.BadRequest();
        if (!EmailAvailable) return Reply("email-unavailable");
        var db = call.Services.GetRequiredService<AuthDbContext>();
        var a = await db.Accounts.FirstOrDefaultAsync(x => x.Id == id, call.Token);
        if (a is null) return ManagementJson.NotFound("account-not-found");
        if (!await WithinCapsAsync(call, "send-code", id.ToString("N"))) return Reply("too-many-attempts");
        if (a.EmailConfirmed) return Reply("already-confirmed");
        Mail(db, EmailTexts.ConfirmEmail(a.Email, Lang(body.Language ?? a.Language), Issue(db, id, AccountCode.ConfirmEmail, ConfirmLife)), _time.GetUtcNow().UtcDateTime);
        await db.SaveChangesAsync(call.Token);
        return Reply("sent");
    }

    private async Task<IResult> ConfirmEmailAsync(ManagementCall call)
    {
        var id = Id(call);
        var body = await ManagementJson.ReadAsync<CodeRequest>(call.Http);
        if (body is null || body.Code is not { Length: > 0 and <= 16 }) return Results.BadRequest();
        var db = call.Services.GetRequiredService<AuthDbContext>();
        if (!await db.Accounts.AnyAsync(a => a.Id == id, call.Token)) return ManagementJson.NotFound("account-not-found");
        if (!await WithinCapsAsync(call, "confirm", id.ToString("N"))) return Reply("too-many-attempts");
        if (!await RedeemAsync(db, id, AccountCode.ConfirmEmail, body.Code, call.Token)) return Reply("invalid-code");
        await db.Accounts.Where(a => a.Id == id).ExecuteUpdateAsync(s => s.SetProperty(a => a.EmailConfirmed, true), call.Token);
        Event(db, id, "email-confirmed");
        await db.SaveChangesAsync(call.Token);
        return Reply("confirmed");
    }

    // ---- the view ----

    private async Task<IResult> OwnAsync(ManagementCall call)
    {
        var id = Id(call);
        var a = await call.Services.GetRequiredService<AuthDbContext>().Accounts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, call.Token);
        if (a is null) return ManagementJson.NotFound("account-not-found");
        var now = _time.GetUtcNow().UtcDateTime;
        var history = await call.Services.GetRequiredService<ISanctionService>().HistoryAsync(id, call.Token);
        // what the owner sees of a sanction: the kind, the reason written for the player, the dates; never who gave it
        var active = history.Where(s => s.RevokedAt is null && s.StartsAt <= now && (s.EndsAt is null || now < s.EndsAt))
            .Select(s => new PlayerSanctionView(s.Id, s.Kind switch { SanctionKind.SUSPEND => "suspend", SanctionKind.BAN => "ban", _ => "mute" },
                s.Reason, DateTime.SpecifyKind(s.StartsAt, DateTimeKind.Utc), s.EndsAt is { } e ? DateTime.SpecifyKind(e, DateTimeKind.Utc) : null));
        return Results.Json(new OwnAccount(a.Id, a.Username, AuthManagementModule.Mask(a.Email), a.EmailConfirmed, DateTime.SpecifyKind(a.CreatedAt, DateTimeKind.Utc),
            a.DeletionDueAt is { } d ? DateTime.SpecifyKind(d, DateTimeKind.Utc) : null, [.. active]), ManagementJson.Strict);
    }

    // ---- the password ----

    /// <summary>
    /// Whether the account is staff, or null when it cannot be told: asked directly in a single process, else from the list the game server
    /// publishes in the shared cache. Whoever gets null refuses (fail closed) and says <c>unavailable</c>, so an operator sees the cause.
    /// </summary>
    private static async Task<bool?> StaffAsync(ManagementCall call, Guid account)
    {
        var staff = call.Services.GetService<IStaffAccounts>() ?? call.Services.GetRequiredService<CacheStaffAccounts>();
        var answer = await staff.IsStaffAsync(account, call.Token);
        if (answer is null)
            call.Services.GetRequiredService<ILoggerFactory>().CreateLogger("QuantumCore.Auth.Management")
                .LogWarning("The list of staff accounts is missing or expired: password changes and resets through the site are refused until the game server publishes it");
        return answer;
    }

    /// <summary>The same steps after the proof, whatever the proof was: new hash, event, the unused login token and any open session go, the owner is told</summary>
    private async Task<IResult> SetPasswordAsync(ManagementCall call, AuthDbContext db, Account account, string newPassword, string? language, string kind)
    {
        if (await HashAsync(newPassword, call.Token) is not { } hash) return Results.StatusCode(StatusCodes.Status429TooManyRequests);
        var now = _time.GetUtcNow().UtcDateTime;
        await db.Accounts.Where(a => a.Id == account.Id).ExecuteUpdateAsync(s => s.SetProperty(a => a.Password, hash).SetProperty(a => a.UpdatedAt, now), call.Token);
        Event(db, account.Id, kind);
        if (EmailAvailable) Mail(db, EmailTexts.PasswordChanged(account.Email, Lang(language ?? account.Language)), now);
        await db.SaveChangesAsync(call.Token);
        var shared = call.Services.GetRequiredService<ICacheManager>().Shared;
        await shared.DelAsync($"account:token:{account.Id}"); // a login token that was not used yet stops working
        await shared.PublishAsync("account:drop-connection", account.Id); // and so does a session that is open
        return Reply("changed");
    }

    private async Task<IResult> ChangePasswordAsync(ManagementCall call)
    {
        var id = Id(call);
        var body = await ManagementJson.ReadAsync<ChangePasswordRequest>(call.Http);
        if (body is null || !AuthManagementModule.TryAddress(body.PlayerAddress, out var address) || string.IsNullOrEmpty(body.OldPassword) ||
            body.OldPassword.Length > 72 || !PasswordOk(body.NewPassword))
            return Results.BadRequest();
        var db = call.Services.GetRequiredService<AuthDbContext>();
        var a = await db.Accounts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, call.Token);
        if (a is null) return ManagementJson.NotFound("account-not-found");
        if (!await WithinCapsAsync(call, "password", id.ToString("N"))) return Reply("too-many-attempts");
        if (await StaffAsync(call, id) is not { } staff) return Reply("unavailable");
        if (staff) return Reply("not-allowed");
        var proof = await AuthManagementModule.CheckPasswordAsync(call, a.Id, a.Username, a.Password, body.OldPassword, address);
        if (proof == "busy") return Results.StatusCode(StatusCodes.Status429TooManyRequests);
        return proof != "ok" ? Reply(proof == "wrong" ? "wrong-password" : proof) : await SetPasswordAsync(call, db, a, body.NewPassword, body.Language, "password-changed");
    }

    private static async Task<Account?> FindAsync(AuthDbContext db, string identifier, CancellationToken token)
    {
        var text = identifier.Trim().ToLowerInvariant();
#pragma warning disable CA1862
        return text.Contains('@') ? await db.Accounts.AsNoTracking().FirstOrDefaultAsync(a => a.Email.ToLower() == text, token)
            : await db.Accounts.AsNoTracking().FirstOrDefaultAsync(a => a.Username.ToLower() == text, token);
#pragma warning restore CA1862
    }

    /// <summary>The answer is the same found or not (and the same for staff): the site learns nothing, and the code only goes to the owner's email</summary>
    private async Task<IResult> ForgotPasswordAsync(ManagementCall call)
    {
        var body = await ManagementJson.ReadAsync<ForgotPasswordRequest>(call.Http);
        if (body is null || !AuthManagementModule.TryAddress(body.PlayerAddress, out _) || string.IsNullOrWhiteSpace(body.Identifier) || body.Identifier.Length > 100)
            return Results.BadRequest();
        if (!EmailAvailable) return Reply("email-unavailable");
        if (await StaffAsync(call, Guid.Empty) is null) return Reply("unavailable"); // the same for every identifier: nothing to learn from it
        if (!await WithinCapsAsync(call, "forgot", body.Identifier.Trim().ToLowerInvariant())) return Reply("too-many-attempts");
        var db = call.Services.GetRequiredService<AuthDbContext>();
        if (await FindAsync(db, body.Identifier, call.Token) is { } a && await StaffAsync(call, a.Id) is false)
        {
            Mail(db, EmailTexts.ResetPassword(a.Email, Lang(body.Language ?? a.Language), Issue(db, a.Id, AccountCode.ResetPassword, ResetLife)), _time.GetUtcNow().UtcDateTime);
            Event(db, a.Id, "reset-requested");
            await db.SaveChangesAsync(call.Token);
        }

        return Reply("accepted");
    }

    private async Task<IResult> ResetPasswordAsync(ManagementCall call)
    {
        var body = await ManagementJson.ReadAsync<ResetPasswordRequest>(call.Http);
        if (body is null || !AuthManagementModule.TryAddress(body.PlayerAddress, out _) || string.IsNullOrWhiteSpace(body.Identifier) ||
            body.Identifier.Length > 100 || body.Code is not { Length: > 0 and <= 16 } || !PasswordOk(body.NewPassword))
            return Results.BadRequest();
        if (await StaffAsync(call, Guid.Empty) is null) return Reply("unavailable");
        if (!await WithinCapsAsync(call, "reset", body.Identifier.Trim().ToLowerInvariant())) return Reply("too-many-attempts");
        var db = call.Services.GetRequiredService<AuthDbContext>();
        var a = await FindAsync(db, body.Identifier, call.Token);
        // not found, staff, wrong, expired, used: the same word
        if (a is null || await StaffAsync(call, a.Id) is not false || !await RedeemAsync(db, a.Id, AccountCode.ResetPassword, body.Code, call.Token)) return Reply("invalid-code");
        return await SetPasswordAsync(call, db, a, body.NewPassword, body.Language, "password-reset");
    }

    // ---- deletion: asked and given up with the password ----

    private static async Task<(IResult? Refusal, Account? Account)> ProveAsync(ManagementCall call, string purpose)
    {
        var id = Id(call);
        var body = await ManagementJson.ReadAsync<PasswordProofRequest>(call.Http);
        if (body is null || !AuthManagementModule.TryAddress(body.PlayerAddress, out var address) || string.IsNullOrEmpty(body.Password) || body.Password.Length > 72)
            return (Results.BadRequest(), null);
        var db = call.Services.GetRequiredService<AuthDbContext>();
        var a = await db.Accounts.FirstOrDefaultAsync(x => x.Id == id, call.Token);
        if (a is null) return (ManagementJson.NotFound("account-not-found"), null);
        if (!await WithinCapsAsync(call, purpose, id.ToString("N"))) return (Reply("too-many-attempts"), null);
        var proof = await AuthManagementModule.CheckPasswordAsync(call, a.Id, a.Username, a.Password, body.Password, address);
        if (proof == "busy") return (Results.StatusCode(StatusCodes.Status429TooManyRequests), null);
        return proof == "ok" ? (null, a) : (Reply(proof == "wrong" ? "wrong-password" : proof), null);
    }

    private async Task<IResult> RequestDeletionAsync(ManagementCall call)
    {
        var (refusal, a) = await ProveAsync(call, "deletion");
        if (a is null) return refusal!;
        var db = call.Services.GetRequiredService<AuthDbContext>();
        if (a.DeletionDueAt is null)
        {
            a.DeletionDueAt = _time.GetUtcNow().UtcDateTime.AddDays(DeletionDays); // asking again does not move it
            Event(db, a.Id, "deletion-requested");
            await db.SaveChangesAsync(call.Token);
        }

        return Reply("scheduled", null, DateTime.SpecifyKind(a.DeletionDueAt.Value, DateTimeKind.Utc));
    }

    /// <summary>Giving up works for as long as the deletion itself does not exist, also after the 30 days</summary>
    private async Task<IResult> CancelDeletionAsync(ManagementCall call)
    {
        var (refusal, a) = await ProveAsync(call, "deletion-cancel");
        if (a is null) return refusal!;
        if (a.DeletionDueAt is not null)
        {
            var db = call.Services.GetRequiredService<AuthDbContext>();
            a.DeletionDueAt = null;
            Event(db, a.Id, "deletion-cancelled");
            await db.SaveChangesAsync(call.Token);
        }

        return Reply("cancelled");
    }
}
