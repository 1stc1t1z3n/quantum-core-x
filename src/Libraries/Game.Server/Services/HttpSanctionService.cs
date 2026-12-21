using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.Extensions.Configuration;
using QuantumCore.API;

namespace QuantumCore.Game.Services;

/// <summary>
/// The sanctions of a game server on its own: every call goes to the auth server, with the credential of the service.
/// A call that cannot be answered throws (the auth server is down, refuses or fails): the caller decides.
/// </summary>
public sealed class HttpSanctionService(HttpClient http, IConfiguration configuration) : ISanctionService
{
    private readonly string? _credential = ServiceCredential.Read(configuration);

    private async Task<T> PostAsync<TRequest, T>(string path, TRequest body, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        if (_credential is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _credential);
        using var response = await http.SendAsync(request, token);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<T>(token) ??
               throw new HttpRequestException("The auth server answered with nothing");
    }

    public Task<SanctionData> ApplyAsync(Guid accountId, SanctionKind kind, string reason, string author,
        DateTime? endsAt = null, Guid? commandId = null, CancellationToken token = default) =>
        PostAsync<ApplySanctionRequest, SanctionData>(SanctionCalls.Apply,
            new ApplySanctionRequest(accountId, kind, reason, author, endsAt, commandId), token);

    public async Task<SanctionData?> FindByCommandAsync(Guid commandId, CancellationToken token = default) =>
        (await PostAsync<FindByCommandRequest, SanctionValue<SanctionData>>(SanctionCalls.FindByCommand,
            new FindByCommandRequest(commandId), token)).Value;

    public async Task<bool> LiftAsync(Guid sanctionId, string author, string? reason = null,
        Guid? commandId = null, CancellationToken token = default) =>
        (await PostAsync<LiftSanctionRequest, SanctionValue<bool>>(SanctionCalls.Lift,
            new LiftSanctionRequest(sanctionId, author, reason, commandId), token)).Value;

    public async Task<int> LiftAllAsync(Guid accountId, string author, string? reason = null,
        SanctionKind? kind = null, CancellationToken token = default) =>
        (await PostAsync<LiftAllSanctionsRequest, SanctionValue<int>>(SanctionCalls.LiftAll,
            new LiftAllSanctionsRequest(accountId, author, reason, kind), token)).Value;

    public async Task<SanctionData?> GetLoginBlockAsync(Guid accountId, CancellationToken token = default) =>
        (await PostAsync<SanctionAccountRequest, SanctionValue<SanctionData>>(SanctionCalls.LoginBlock,
            new SanctionAccountRequest(accountId), token)).Value;

    public async Task<SanctionData?> GetMuteAsync(Guid accountId, CancellationToken token = default) =>
        (await PostAsync<SanctionAccountRequest, SanctionValue<SanctionData>>(SanctionCalls.Mute,
            new SanctionAccountRequest(accountId), token)).Value;

    public async Task<IReadOnlyList<Guid>> BlockedAmongAsync(IReadOnlyCollection<Guid> accountIds,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(accountIds);
        var blocked = new List<Guid>();
        foreach (var chunk in accountIds.Chunk(SanctionCalls.MaxAccounts))
        {
            blocked.AddRange(await PostAsync<BlockedAmongRequest, List<Guid>>(SanctionCalls.BlockedAmong,
                new BlockedAmongRequest(chunk), token));
        }

        return blocked;
    }

    public async Task<IReadOnlyList<SanctionData>> HistoryAsync(Guid accountId, CancellationToken token = default) =>
        await PostAsync<SanctionAccountRequest, List<SanctionData>>(SanctionCalls.History,
            new SanctionAccountRequest(accountId), token);

    public async Task<Guid?> FindAccountAsync(string username, CancellationToken token = default) =>
        (await PostAsync<FindAccountRequest, SanctionValue<Guid?>>(SanctionCalls.FindAccount,
            new FindAccountRequest(username), token)).Value;
}
