using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.Extensions.Configuration;
using QuantumCore.API;

namespace QuantumCore.Game.Services;

/// <summary>Asks the auth server to keep the language, with the credential of the service</summary>
public sealed class HttpAccountLanguageWriter(HttpClient http, IConfiguration configuration) : IAccountLanguageWriter
{
    private readonly string? _credential = ServiceCredential.Read(configuration);

    public async Task SaveAsync(Guid accountId, Language language, CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, ServiceCredential.AccountLanguagePath)
        {
            Content = JsonContent.Create(new AccountLanguageRequest(accountId, Languages.Code(language))),
        };
        if (_credential is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _credential);
        using var response = await http.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
    }
}
