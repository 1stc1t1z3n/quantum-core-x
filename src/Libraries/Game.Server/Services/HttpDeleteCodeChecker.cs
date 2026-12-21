using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.Extensions.Configuration;
using QuantumCore.API;

namespace QuantumCore.Game.Services;

/// <summary>Asks the auth server, with the credential of the service; the code goes in the body, never in the address</summary>
public sealed class HttpDeleteCodeChecker(HttpClient http, IConfiguration configuration) : IDeleteCodeChecker
{
    private readonly string? _credential = ServiceCredential.Read(configuration);

    public async Task<bool> MatchesAsync(Guid accountId, string code, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(code);
        using var request = new HttpRequestMessage(HttpMethod.Post, ServiceCredential.CheckDeleteCodePath)
        {
            Content = JsonContent.Create(new DeleteCodeCheckRequest(accountId, code)),
        };
        if (_credential is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _credential);
        using var response = await http.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        var answer = await response.Content.ReadFromJsonAsync<DeleteCodeCheckResponse>(cancellationToken);
        return answer?.Match ?? false;
    }
}
