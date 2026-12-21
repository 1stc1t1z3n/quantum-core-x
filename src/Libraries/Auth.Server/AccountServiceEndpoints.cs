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
    /// The calls of the game to the auth server: the check of a delete code. Outside Development they exist only with a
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
                              "and deleting a character is refused");
            return app;
        }

        if (credential is null)
            logger.LogWarning("Auth:Credential is not set: the delete code check answers without a credential (Development)");

        app.MapPost(ServiceCredential.CheckDeleteCodePath, async (HttpContext http, IDeleteCodeChecker checker) =>
        {
            if (credential is null)
            {
                // Development without a credential: this machine only
                var from = http.Connection.RemoteIpAddress;
                if (from is null || !System.Net.IPAddress.IsLoopback(from.IsIPv4MappedToIPv6 ? from.MapToIPv4() : from))
                    return Results.Unauthorized();
            }
            else
            {
                var header = http.Request.Headers.Authorization.ToString();
                const string scheme = "Bearer ";
                var sent = header.StartsWith(scheme, StringComparison.Ordinal) ? header[scheme.Length..] : null;
                if (!ServiceCredential.Equal(sent, credential)) return Results.Unauthorized();
            }

            if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
                limit.MaxRequestBodySize = MaxBody;
            DeleteCodeCheckRequest? body;
            try
            {
                body = await http.Request.ReadFromJsonAsync<DeleteCodeCheckRequest>(http.RequestAborted);
            }
            catch (Exception e) when (e is JsonException or BadHttpRequestException or InvalidOperationException)
            {
                return Results.BadRequest();
            }

            if (body is null || body.AccountId == Guid.Empty || body.Code is null || body.Code.Length > 32)
                return Results.BadRequest();
            return Results.Json(new DeleteCodeCheckResponse(await checker.MatchesAsync(body.AccountId, body.Code, http.RequestAborted)));
        });
        return app;
    }
}
