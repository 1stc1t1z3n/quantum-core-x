using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using QuantumCore.API;

namespace QuantumCore.Auth;

public static class AccountServiceEndpoints
{
    private const int MaxBody = 1024;

    /// <summary>
    /// The calls of the game to the auth server: the check of a delete code, the language of an account. Outside Development they exist only with a
    /// credential (<see cref="ServiceCredential"/>); without one they are not mapped and the start says so. In
    /// Development without a credential they answer without one, to this machine only (loopback).
    /// </summary>
    public static IEndpointRouteBuilder MapAccountService(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);
        var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("QuantumCore.Auth.AccountService");
        var credential = ServiceCredential.Read(app.Configuration);
        if (credential is null && !app.Environment.IsDevelopment())
        {
            logger.LogWarning("Auth:Credential (or Auth:CredentialFile) is not set: the game cannot check delete codes " +
                              "and deleting a character is refused (nor are the sanctions served: the game cannot read or give them)");
            return app;
        }

        if (credential is null)
            logger.LogWarning("Auth:Credential is not set: the delete code check answers without a credential (Development)");

        app.MapPost(ServiceCredential.CheckDeleteCodePath, async (HttpContext http, IDeleteCodeChecker checker) =>
        {
            if (!Authorized(http, credential)) return Results.Unauthorized();
            var body = await ReadAsync<DeleteCodeCheckRequest>(http, MaxBody);
            if (body is null || body.AccountId == Guid.Empty || body.Code is null || body.Code.Length > 32)
                return Results.BadRequest();
            return Results.Json(new DeleteCodeCheckResponse(await checker.MatchesAsync(body.AccountId, body.Code, http.RequestAborted)));
        });
        app.MapPost(ServiceCredential.AccountLanguagePath, async (HttpContext http, IAccountLanguageWriter writer) =>
        {
            if (!Authorized(http, credential)) return Results.Unauthorized();
            var body = await ReadAsync<AccountLanguageRequest>(http, MaxBody);
            if (body is null || body.AccountId == Guid.Empty || Languages.Parse(body.Language) is not { } language)
                return Results.BadRequest();
            await writer.SaveAsync(body.AccountId, language, http.RequestAborted);
            return Results.NoContent();
        });
        MapSanctions(app, credential);
        return app;
    }

    /// <summary>The sanctions of accounts (S2-50), for the game server: the same credential, the same rules</summary>
    private static void MapSanctions(WebApplication app, string? credential)
    {
        const int small = 4096;
        void Map<TRequest, TResponse>(string path, int max, Func<TRequest, ISanctionService, CancellationToken, Task<TResponse>> call,
            Func<TRequest, bool> valid) where TRequest : class
        {
            app.MapPost(path, async (HttpContext http, ISanctionService sanctions) =>
            {
                if (!Authorized(http, credential)) return Results.Unauthorized();
                var body = await ReadAsync<TRequest>(http, max);
                if (body is null || !valid(body)) return Results.BadRequest();
                try
                {
                    return Results.Json(await call(body, sanctions, http.RequestAborted));
                }
                catch (ArgumentException)
                {
                    return Results.BadRequest(); // an end in the past, an empty reason
                }
                catch (KeyNotFoundException)
                {
                    return Results.NotFound(); // an account that does not exist
                }
            });
        }

        static bool Text(string? value, int max) => !string.IsNullOrWhiteSpace(value) && value.Length <= max;
        Map<ApplySanctionRequest, SanctionData>(SanctionCalls.Apply, small,
            (r, s, t) => s.ApplyAsync(r.AccountId, r.Kind, r.Reason, r.Author, r.EndsAt, r.CommandId, t),
            r => r.AccountId != Guid.Empty && Text(r.Reason, 255) && Text(r.Author, 64) && Enum.IsDefined(r.Kind));
        Map<LiftSanctionRequest, SanctionValue<bool>>(SanctionCalls.Lift, small,
            async (r, s, t) => new(await s.LiftAsync(r.SanctionId, r.Author, r.Reason, r.CommandId, t)),
            r => Text(r.Author, 64) && (r.Reason is null || r.Reason.Length <= 255));
        Map<LiftAllSanctionsRequest, SanctionValue<int>>(SanctionCalls.LiftAll, small,
            async (r, s, t) => new(await s.LiftAllAsync(r.AccountId, r.Author, r.Reason, r.Kind, t)),
            r => r.AccountId != Guid.Empty && Text(r.Author, 64) && (r.Reason is null || r.Reason.Length <= 255));
        Map<SanctionAccountRequest, SanctionValue<SanctionData>>(SanctionCalls.LoginBlock, small,
            async (r, s, t) => new(await s.GetLoginBlockAsync(r.AccountId, t)), r => r.AccountId != Guid.Empty);
        Map<SanctionAccountRequest, SanctionValue<SanctionData>>(SanctionCalls.Mute, small,
            async (r, s, t) => new(await s.GetMuteAsync(r.AccountId, t)), r => r.AccountId != Guid.Empty);
        Map<BlockedAmongRequest, IReadOnlyList<Guid>>(SanctionCalls.BlockedAmong, SanctionCalls.MaxAccounts * 40,
            (r, s, t) => s.BlockedAmongAsync(r.AccountIds, t),
            r => r.AccountIds is { Count: <= SanctionCalls.MaxAccounts });
        Map<SanctionAccountRequest, IReadOnlyList<SanctionData>>(SanctionCalls.History, small,
            (r, s, t) => s.HistoryAsync(r.AccountId, t), r => r.AccountId != Guid.Empty);
        Map<FindByCommandRequest, SanctionValue<SanctionData>>(SanctionCalls.FindByCommand, small,
            async (r, s, t) => new(await s.FindByCommandAsync(r.CommandId, t)), r => r.CommandId != Guid.Empty);
        Map<FindAccountRequest, SanctionValue<Guid?>>(SanctionCalls.FindAccount, small,
            async (r, s, t) => new(await s.FindAccountAsync(r.Username, t)), r => Text(r.Username, 64));
    }

    private static bool Authorized(HttpContext http, string? credential)
    {
        if (credential is null)
        {
            // Development without a credential: this machine only
            var from = http.Connection.RemoteIpAddress;
            return from is not null && System.Net.IPAddress.IsLoopback(from.IsIPv4MappedToIPv6 ? from.MapToIPv4() : from);
        }

        var header = http.Request.Headers.Authorization.ToString();
        const string scheme = "Bearer ";
        var sent = header.StartsWith(scheme, StringComparison.Ordinal) ? header[scheme.Length..] : null;
        return ServiceCredential.Equal(sent, credential);
    }

    private static async Task<T?> ReadAsync<T>(HttpContext http, int maxBody) where T : class
    {
        if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
            limit.MaxRequestBodySize = maxBody;
        try
        {
            return await http.Request.ReadFromJsonAsync<T>(http.RequestAborted);
        }
        catch (Exception e) when (e is JsonException or BadHttpRequestException or InvalidOperationException)
        {
            return null;
        }
    }
}
