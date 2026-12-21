using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using QuantumCore.API;
using QuantumCore.Auth.Persistence;
using QuantumCore.Auth.Persistence.Entities;
using QuantumCore.Cache;
using QuantumCore.Core.Networking;
using QuantumCore.Management;

namespace QuantumCore.Auth;

public sealed record RegisterRequest(string UserName, string Email, string Password, string? PlayerAddress);

public sealed record RegisterResponse(string Result, Guid? AccountId = null);

public sealed record ContactRequest(string Text);

public sealed record AccountContactResponse(Guid Id, string UserName, string Email, bool EmailConfirmed);

public sealed record SetPasswordRequest(string Password);

public sealed record PlayerSanctionView(Guid Id, string Kind, string Reason, DateTime StartsAtUtc, DateTime? EndsAtUtc);

/// <summary>Characters are the game server's: this list is empty here and the web asks the game for them</summary>
public sealed record OwnAccount(Guid Id, string UserName, string Email, bool EmailConfirmed, DateTime CreatedUtc, DateTime? LastLoginUtc,
    DateTime? DeletionDueUtc, IReadOnlyList<object> Characters, IReadOnlyList<PlayerSanctionView> ActiveSanctions);

public sealed record DeletionResponse(DateTime DueUtc);

/// <summary>
/// The account of the player for the site (ADR-007, scope site): register, confirm the email, change the password, ask to delete. The site
/// has already proved who the person is; these calls are in their name. Every answer is the same whether the account exists or not where
/// that matters, and the hash is always calculated.
/// </summary>
public sealed partial class AuthSiteAccountsModule(TimeProvider? time = null) : IManagementModule
{
    public const int BcryptCost = 12, DeletionDays = 30, UnconfirmedHours = 24, RegistrationsPerHourPerAddress = 5, PasswordChangesPerMinute = 30;
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private static readonly Regex UserNameRule = UserNameRegex();

    [GeneratedRegex("^[A-Za-z0-9_]{4,30}$")]
    private static partial Regex UserNameRegex();

    public void Map(ManagementRoutes routes)
    {
        ArgumentNullException.ThrowIfNull(routes);
        routes.Post("/contas", ManagementScope.Site, RegisterAsync, 2048);
        routes.Post("/contas/contacto", ManagementScope.Site, ContactAsync, 1024);
        routes.Get("/contas/minha/{id:guid}", ManagementScope.Site, OwnAsync);
        routes.Post("/contas/minha/{id:guid}/confirmar-email", ManagementScope.Site, ConfirmEmailAsync);
        routes.Put("/contas/minha/{id:guid}/palavra-passe", ManagementScope.Site, SetPasswordAsync, 1024);
        routes.Post("/contas/minha/{id:guid}/apagar", ManagementScope.Site, RequestDeletionAsync);
        routes.Delete("/contas/minha/{id:guid}/apagar", ManagementScope.Site, CancelDeletionAsync);
    }

    private static Guid Id(ManagementCall call) => Guid.Parse((string)call.Http.Request.RouteValues["id"]!);

    /// <summary>The client takes 16 characters at most; the site asks for 10 to 16 of printable ASCII</summary>
    private static bool PasswordOk(string? password) => password is { Length: >= 10 and <= 16 } && password.All(c => c is > ' ' and <= '~');

    private static bool EmailOk(string? email) =>
        email is { Length: >= 5 and <= 100 } && email.Count(c => c == '@') == 1 && !email.StartsWith('@') && !email.EndsWith('@') &&
        email.All(c => c is > ' ' and <= '~') && email[(email.IndexOf('@', StringComparison.Ordinal) + 1)..].Contains('.', StringComparison.Ordinal);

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

    private async Task<IResult> RegisterAsync(ManagementCall call)
    {
        var body = await ManagementJson.ReadAsync<RegisterRequest>(call.Http);
        if (body is null || !AuthManagementModule.TryAddress(body.PlayerAddress ?? "", out var address) || address is null) return Results.BadRequest();
        var shared = call.Services.GetRequiredService<ICacheManager>().Shared;
        var key = "register:" + LoginFailures.IpKey(address); // by address, IPv6 by /64, like the logins
        if (await shared.IncrAsync(key, TimeSpan.FromHours(1)) > RegistrationsPerHourPerAddress) return Reply("tentativas-a-mais");
        // the hash before the rest, always: the time says nothing about the name or the email being taken
        if (await HashAsync(PasswordOk(body.Password) ? body.Password : "refused-password", call.Token) is not { } hash)
            return Results.StatusCode(StatusCodes.Status429TooManyRequests);
        if (!UserNameRule.IsMatch(body.UserName ?? "") || !EmailOk(body.Email) || !PasswordOk(body.Password)) return Reply("recusada");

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

        if (await db.Accounts.AnyAsync(a => a.Username.ToLower() == name, call.Token)) return Reply("nome-ocupado");
        if (await db.Accounts.AnyAsync(a => a.Email.ToLower() == email, call.Token)) return Reply("email-ocupado");
#pragma warning restore CA1862
        var account = new Account
        {
            Id = Guid.NewGuid(), Username = body.UserName!, Password = hash, Email = body.Email!.Trim(), Status = 1, EmailConfirmed = false,
            CreatedAt = now, UpdatedAt = now, DeleteCode = System.Security.Cryptography.RandomNumberGenerator.GetInt32(10_000_000).ToString("D7", System.Globalization.CultureInfo.InvariantCulture),
        };
        db.Accounts.Add(account);
        try
        {
            await db.SaveChangesAsync(call.Token);
        }
        catch (DbUpdateException)
        {
            return Reply("nome-ocupado"); // two at once with the same name: the other won
        }

        return Reply("criada", account.Id);

        static IResult Reply(string result, Guid? id = null) => Results.Json(new RegisterResponse(result, id), ManagementJson.Strict);
    }

    private static async Task<IResult> ContactAsync(ManagementCall call)
    {
        var body = await ManagementJson.ReadAsync<ContactRequest>(call.Http);
        if (body is null || string.IsNullOrWhiteSpace(body.Text) || body.Text.Length > 100) return Results.BadRequest();
        var db = call.Services.GetRequiredService<AuthDbContext>();
        var text = body.Text.Trim().ToLowerInvariant();
#pragma warning disable CA1862
        var a = await db.Accounts.AsNoTracking().Where(x => x.Username.ToLower() == text || x.Email.ToLower() == text)
            .Select(x => new AccountContactResponse(x.Id, x.Username, x.Email, x.EmailConfirmed)).FirstOrDefaultAsync(call.Token);
#pragma warning restore CA1862
        return a is null ? Results.NotFound() : Results.Json(a, ManagementJson.Strict);
    }

    private async Task<IResult> OwnAsync(ManagementCall call)
    {
        var id = Id(call);
        var a = await call.Services.GetRequiredService<AuthDbContext>().Accounts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, call.Token);
        if (a is null) return Results.NotFound();
        var now = _time.GetUtcNow().UtcDateTime;
        var history = await call.Services.GetRequiredService<ISanctionService>().HistoryAsync(id, call.Token);
        // what the owner sees of a sanction: the kind, the reason written for the player, the dates; never who gave it
        var active = history.Where(s => s.RevokedAt is null && s.StartsAt <= now && (s.EndsAt is null || now < s.EndsAt))
            .Select(s => new PlayerSanctionView(s.Id, s.Kind switch { SanctionKind.SUSPEND => "suspend", SanctionKind.BAN => "ban", _ => "mute" },
                s.Reason, DateTime.SpecifyKind(s.StartsAt, DateTimeKind.Utc), s.EndsAt is { } e ? DateTime.SpecifyKind(e, DateTimeKind.Utc) : null));
        return Results.Json(new OwnAccount(a.Id, a.Username, a.Email, a.EmailConfirmed, DateTime.SpecifyKind(a.CreatedAt, DateTimeKind.Utc),
            a.LastLogin is { } l ? DateTime.SpecifyKind(l, DateTimeKind.Utc) : null, a.DeletionDueAt is { } d ? DateTime.SpecifyKind(d, DateTimeKind.Utc) : null,
            [], [.. active]), ManagementJson.Strict);
    }

    private static async Task<IResult> ConfirmEmailAsync(ManagementCall call)
    {
        var id = Id(call);
        var db = call.Services.GetRequiredService<AuthDbContext>();
        if (!await db.Accounts.AnyAsync(a => a.Id == id, call.Token)) return Results.NotFound();
        await db.Accounts.Where(a => a.Id == id && !a.EmailConfirmed).ExecuteUpdateAsync(s => s.SetProperty(a => a.EmailConfirmed, true), call.Token);
        return Results.Ok(); // repeating it is harmless
    }

    private async Task<IResult> SetPasswordAsync(ManagementCall call)
    {
        var id = Id(call);
        var body = await ManagementJson.ReadAsync<SetPasswordRequest>(call.Http);
        if (body is null || !PasswordOk(body.Password)) return Results.BadRequest();
        var shared = call.Services.GetRequiredService<ICacheManager>().Shared;
        var minute = _time.GetUtcNow().ToUnixTimeSeconds() / 60;
        // the site's credential can change any account's password: a fault of the site must not take the whole game without anybody noticing
        if (await shared.IncrAsync($"management:password-changes:{minute}", TimeSpan.FromMinutes(2)) > PasswordChangesPerMinute)
            return Results.StatusCode(StatusCodes.Status429TooManyRequests);
        var db = call.Services.GetRequiredService<AuthDbContext>();
        if (await HashAsync(body.Password, call.Token) is not { } hash) return Results.StatusCode(StatusCodes.Status429TooManyRequests);
        var now = _time.GetUtcNow().UtcDateTime;
        if (await db.Accounts.Where(a => a.Id == id).ExecuteUpdateAsync(s => s.SetProperty(a => a.Password, hash).SetProperty(a => a.UpdatedAt, now), call.Token) == 0)
            return Results.NotFound();
        call.Services.GetRequiredService<ILoggerFactory>().CreateLogger("QuantumCore.Auth.Management").LogInformation("The password of account {Account} was changed by the site", id);
        await shared.DelAsync($"account:token:{id}"); // a login token that was not used yet stops working
        return Results.Ok();
    }

    private async Task<IResult> RequestDeletionAsync(ManagementCall call)
    {
        var id = Id(call);
        var db = call.Services.GetRequiredService<AuthDbContext>();
        var a = await db.Accounts.FirstOrDefaultAsync(x => x.Id == id, call.Token);
        if (a is null) return Results.NotFound();
        if (a.DeletionDueAt is null)
        {
            a.DeletionDueAt = _time.GetUtcNow().UtcDateTime.AddDays(DeletionDays); // asking again does not move it
            await db.SaveChangesAsync(call.Token);
        }

        return Results.Json(new DeletionResponse(DateTime.SpecifyKind(a.DeletionDueAt.Value, DateTimeKind.Utc)), ManagementJson.Strict);
    }

    private async Task<IResult> CancelDeletionAsync(ManagementCall call)
    {
        var id = Id(call);
        var db = call.Services.GetRequiredService<AuthDbContext>();
        var a = await db.Accounts.FirstOrDefaultAsync(x => x.Id == id, call.Token);
        if (a is null) return Results.NotFound();
        if (a.DeletionDueAt is { } due && due <= _time.GetUtcNow().UtcDateTime) return Results.Conflict(); // the time is over
        a.DeletionDueAt = null;
        await db.SaveChangesAsync(call.Token);
        return Results.Ok();
    }
}
