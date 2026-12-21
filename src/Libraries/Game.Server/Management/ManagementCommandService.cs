using System.Collections.Concurrent;
using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using QuantumCore.API;
using QuantumCore.Game.Persistence;
using QuantumCore.Game.Persistence.Entities;
using QuantumCore.Management;
using ManagementCommandReceipt = QuantumCore.Management.CommandReceipt;

namespace QuantumCore.Game.Management;

public sealed record SubmitResult(int Status, ManagementCommandReceipt? Receipt);

/// <summary>
/// The signed commands of the management API (ADR-007). The HTTP handler checks and records the command, a bounded queue hands it
/// to one worker, the worker does it (what touches the world goes to the tick, <see cref="ManagementTickQueue"/>) and the
/// receipt only turns "applied" after the effect is in the database. Nothing here runs on the tick except the small
/// piece that is handed to it.
/// </summary>
public sealed partial class ManagementCommandService : BackgroundService
{
    public const int WaitSeconds = 5;
    private const int StateAccepted = 1, StateApplied = 2, StateRefused = 3;
    private static readonly TimeSpan Retention = TimeSpan.FromDays(90);

    private readonly IServiceScopeFactory _scopes;
    private readonly ICacheManager _cache;
    private readonly ManagementTickQueue _tick;
    private readonly ILogger<ManagementCommandService> _logger;
    private readonly TimeProvider _time;
    private readonly Channel<Work> _queue;
    private readonly ConcurrentDictionary<Guid, TaskCompletionSource<ManagementCommandReceipt>> _inFlight = new();
    private readonly ConcurrentDictionary<Guid, DateTime> _noticesSeen = new();
    private readonly IReadOnlyList<byte[]> _keys;
    private readonly string _realm;
    private readonly int _channel, _maxPerHour;

    private sealed record Work(ManagementRequest Request, byte[] Body, byte[] Signature, int Attempt = 0);

    public ManagementCommandService(IServiceScopeFactory scopes, ICacheManager cache, ManagementTickQueue tick, IConfiguration configuration,
        ILogger<ManagementCommandService> logger, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(scopes);
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(tick);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(logger);
        _scopes = scopes;
        _cache = cache;
        _tick = tick;
        _logger = logger;
        _time = time ?? TimeProvider.System;
        var section = configuration.GetSection("Management:Commands");
        _keys = [.. section.GetSection("PublicKeys").GetChildren().Select(c => Convert.FromBase64String(c.Value ?? "")).Take(2)];
        foreach (var key in _keys)
        {
            // refuses to start with a key that is not P-256: better than a server that trusts nothing without saying
            using var ecdsa = System.Security.Cryptography.ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(key, out _);
            if (ecdsa.KeySize != 256) throw new InvalidOperationException("Management:Commands:PublicKeys: only P-256 keys");
        }

        _realm = configuration["Management:Realm"] is { Length: > 0 } r ? r : "reino";
        _channel = int.TryParse(configuration["Management:Commands:ChannelId"], out var c) && c > 0 ? c : 1;
        _maxPerHour = int.TryParse(configuration["Management:Commands:MaxPerHour"], out var h) && h > 0 ? h : 30;
        var size = int.TryParse(configuration["Management:Commands:QueueSize"], out var q) && q > 0 ? q : 256;
        _queue = Channel.CreateBounded<Work>(new BoundedChannelOptions(size)
        {
            FullMode = BoundedChannelFullMode.Wait, SingleReader = true, SingleWriter = false,
        });
    }

    /// <summary>Off (the route is not mapped) without a public key</summary>
    public bool Enabled => _keys.Count > 0;

    /// <summary>Checks the signature and reads the request; null when it is not one of ours (the handler answers 403 or 400)</summary>
    public (bool Signed, ManagementRequest? Request) Open(ReadOnlySpan<byte> body, ReadOnlySpan<byte> signature)
    {
        if (!CommandSignature.Verify(body, signature, _keys)) return (false, null);
        return (true, CommandSignature.Read(body));
    }

    // ---- the HTTP side ----

    public async Task<SubmitResult> SubmitAsync(ManagementRequest request, byte[] body, byte[] signature, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(request);
        var now = _time.GetUtcNow().UtcDateTime;
        var hash = request.ContentHash();
        await using var scope = _scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<GameDbContext>();

        if (await db.ManagementCommands.AsNoTracking().FirstOrDefaultAsync(x => x.Id == request.Id, token) is { } known)
            return await RepeatAsync(known, hash, token);

        var refusal = Check(request, now) ?? await CheckLimitAsync(db, request, now, token);
        var entry = new ManagementCommandEntry
        {
            Id = request.Id, ContentHash = hash, Type = request.Command.TypeName, AuthorId = Trim(request.AuthorId, 64), AuthorName = Trim(request.AuthorName, 64),
            Permission = Trim(request.Permission, 64), Reason = Trim(request.Reason, 500), Channel = request.Channel, ExpiresAt = request.ExpiresAtUtc.ToUniversalTime(),
            AuditSeq = request.AuditSeq, AuditHash = Trim(request.AuditHash, 128), State = (short)(refusal is null ? StateAccepted : StateRefused),
            Detail = refusal, CreatedAt = now, UpdatedAt = now,
        };
        db.ManagementCommands.Add(entry);
        try
        {
            await db.SaveChangesAsync(token);
        }
        catch (DbUpdateException)
        {
            // the same id came in at the same moment: the primary key let one in
            db.Entry(entry).State = EntityState.Detached;
            var winner = await db.ManagementCommands.AsNoTracking().FirstAsync(x => x.Id == request.Id, token);
            return await RepeatAsync(winner, hash, token);
        }

        if (refusal is not null) return new SubmitResult(200, ToReceipt(entry));
        var waiting = _inFlight.GetOrAdd(request.Id, _ => new(TaskCreationOptions.RunContinuationsAsynchronously));
        if (!_queue.Writer.TryWrite(new Work(request, body, signature)))
        {
            _inFlight.TryRemove(request.Id, out _);
            await FinishAsync(request.Id, StateRefused, "O servidor está ocupado: a fila de comandos está cheia.");
            return new SubmitResult(503, await ReadAsync(request.Id, token));
        }

        return new SubmitResult(200, await WaitAsync(waiting.Task, request.Id, token));
    }

    public async Task<ManagementCommandReceipt?> ReceiptAsync(Guid id, CancellationToken token)
    {
        await using var scope = _scopes.CreateAsyncScope();
        var row = await scope.ServiceProvider.GetRequiredService<GameDbContext>().ManagementCommands.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, token);
        return row is null ? null : ToReceipt(row);
    }

    private async Task<SubmitResult> RepeatAsync(ManagementCommandEntry known, string hash, CancellationToken token)
    {
        // another content under the same id: refused, and what is stored stays as it was
        if (known.ContentHash != hash)
            return new SubmitResult(200, new ManagementCommandReceipt(known.Id, CommandState.Refused, "O identificador já foi usado noutro pedido.", _time.GetUtcNow().UtcDateTime));
        if (known.State != StateAccepted) return new SubmitResult(200, ToReceipt(known));
        if (!_inFlight.TryGetValue(known.Id, out var tcs)) return new SubmitResult(200, ToReceipt(known));
#pragma warning disable VSTHRD003 // our own in-flight table
        return new SubmitResult(200, await WaitAsync(tcs.Task, known.Id, token));
#pragma warning restore VSTHRD003
    }

    private async Task<ManagementCommandReceipt> WaitAsync(Task<ManagementCommandReceipt> done, Guid id, CancellationToken token)
    {
#pragma warning disable VSTHRD003 // the task is ours: it comes from the in-flight table that this class completes
        var first = await Task.WhenAny(done, Task.Delay(TimeSpan.FromSeconds(WaitSeconds), _time, token));
        return first == done ? await done : await ReadAsync(id, token);
#pragma warning restore VSTHRD003
    }

    private async Task<ManagementCommandReceipt> ReadAsync(Guid id, CancellationToken token) =>
        (await ReceiptAsync(id, token))!;

    private string? Check(ManagementRequest request, DateTime now)
    {
        if (!string.Equals(request.Realm, _realm, StringComparison.Ordinal)) return "O pedido é para outro reino.";
        var expires = request.ExpiresAtUtc.ToUniversalTime();
        if (expires <= now) return "O pedido expirou.";
        if (expires > now.AddMinutes(5)) return "A validade é longa demais.";
        if (string.IsNullOrWhiteSpace(request.Reason) || request.Reason.Length > ManagementRequest.MaxReasonLength) return "O motivo não serve.";
        if (string.IsNullOrWhiteSpace(request.AuthorId) || request.AuthorId.Length > 64 || string.IsNullOrWhiteSpace(request.AuthorName) ||
            request.AuthorName.Length > 64 || request.AuditHash is null || request.AuditHash.Length > 128 || request.Permission.Length > 64)
            return "O autor ou a auditoria não servem.";
        if (request.Channel is < 1) return "O canal não existe.";
        return request.Command switch
        {
            KickCharacterCommand k => Permission(request, k, "personagem.expulsar"),
            SendNoticeCommand n => string.IsNullOrWhiteSpace(n.Text) || n.Text.Length > SendNoticeCommand.MaxTextLength || n.Text.Any(char.IsControl)
                ? "O texto do aviso não serve." : Permission(request, n, "aviso.enviar"),
            SanctionAccountCommand s => CheckSanction(request, s, now),
            LiftSanctionCommand l => Permission(request, l, "recurso.rever", "conta.banir"),
            _ => "Comando desconhecido.",
        };
    }

    private static string? Permission(ManagementRequest request, ManagedCommand _, params string[] allowed) =>
        allowed.Contains(request.Permission, StringComparer.Ordinal) ? null : "A permissão não serve para este comando.";

    private static string? CheckSanction(ManagementRequest request, SanctionAccountCommand s, DateTime now)
    {
        if (s.AccountId == Guid.Empty || !Enum.IsDefined(s.Kind) || s.Kind == ManagedSanctionKind.None) return "A sanção não serve.";
        if (string.IsNullOrWhiteSpace(s.Reason) || s.Reason.Length > 255) return "O motivo da sanção não serve.";
        if (s.EndsAtUtc is { } end && end.ToUniversalTime() <= now) return "A sanção tem de acabar no futuro.";
        return s.Kind switch
        {
            ManagedSanctionKind.Mute => Permission(request, s, "conta.silenciar"),
            ManagedSanctionKind.Suspend => Permission(request, s, "conta.suspender", "conta.banir"),
            _ => Permission(request, s, "conta.banir"),
        };
    }

    /// <summary>Per author and per type, whatever the backoffice already limits: a compromised backoffice must not be unlimited</summary>
    private async Task<string?> CheckLimitAsync(GameDbContext db, ManagementRequest request, DateTime now, CancellationToken token)
    {
        var since = now.AddHours(-1);
        var type = request.Command.TypeName;
        var author = Trim(request.AuthorId, 64);
        var done = await db.ManagementCommands.CountAsync(x => x.AuthorId == author && x.Type == type && x.CreatedAt > since &&
                                                              (x.State == StateAccepted || x.State == StateApplied), token);
        return done >= _maxPerHour ? "Esta pessoa chegou ao limite por hora para este tipo de comando." : null;
    }

    // ---- the worker ----

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!Enabled) return;
        await using (var scope = _scopes.CreateAsyncScope())
        {
            var cutoff = _time.GetUtcNow().UtcDateTime - Retention;
            await scope.ServiceProvider.GetRequiredService<GameDbContext>().ManagementCommands.Where(x => x.CreatedAt < cutoff)
                .ExecuteDeleteAsync(stoppingToken);
        }

        var sub = _cache.Shared.Subscribe();
        sub.Register<string>(NoticeChannel, OnSignedNotice);
        sub.Listen();
        _ = RecoverLoopAsync(stoppingToken);
        await foreach (var work in _queue.Reader.ReadAllAsync(stoppingToken))
        {
            await RunAsync(work, stoppingToken);
        }
    }

    private async Task RunAsync(Work work, CancellationToken token)
    {
        var request = work.Request;
        string? detail;
        var applied = false;
        try
        {
            // the expiry is checked on the first try only: a retry of a call that may have gone through must not refuse what already happened
            if (work.Attempt == 0 && request.ExpiresAtUtc.ToUniversalTime() <= _time.GetUtcNow().UtcDateTime) detail = "O pedido expirou na fila.";
            else (applied, detail) = await ExecuteAsync(work, token);
        }
        catch (HttpRequestException)
        {
            // The auth server did not answer. The call is idempotent by the command's id, so it is tried again a few times; after that it stays
            // "accepted" and the recovery asks the auth server what became of it.
            if (work.Attempt < 6) _ = RetryLaterAsync(work with { Attempt = work.Attempt + 1 }, token);
            else _inFlight.TryRemove(request.Id, out _);
            return;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return;
        }
        catch (Exception e)
        {
            LogFailed(_logger, e.GetType().Name, request.Id);
            detail = "O comando falhou.";
        }

        await CompleteAsync(request.Id, applied, detail, token);
    }

    private async Task RetryLaterAsync(Work work, CancellationToken token)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(5), _time, token);
            await _queue.Writer.WriteAsync(work, token);
        }
        catch (OperationCanceledException)
        {
            // stopping
        }
    }

    private async Task CompleteAsync(Guid id, bool applied, string? detail, CancellationToken token)
    {
        await FinishAsync(id, applied ? StateApplied : StateRefused, detail);
        if (_inFlight.TryRemove(id, out var tcs)) tcs.TrySetResult((await ReceiptAsync(id, token))!);
    }

    private async Task<(bool Applied, string? Detail)> ExecuteAsync(Work work, CancellationToken token)
    {
        var request = work.Request;
        await using var scope = _scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;
        switch (request.Command)
        {
            case SendNoticeCommand notice:
                await ShowNoticeAsync(notice, request, token);
                await _cache.Shared.PublishAsync(NoticeChannel, Convert.ToBase64String(work.Body) + "." + Convert.ToBase64String(work.Signature));
                return (true, null);
            case KickCharacterCommand kick:
                return await KickAsync(services, kick, token);
            case SanctionAccountCommand sanction:
            {
                if (await IsStaffAsync(services, sanction.AccountId, token)) return (false, "É a conta de jogo de alguém da equipa: não se sanciona por aqui.");
                var kind = sanction.Kind switch { ManagedSanctionKind.Suspend => SanctionKind.SUSPEND, ManagedSanctionKind.Ban => SanctionKind.BAN, _ => SanctionKind.MUTE };
                await services.GetRequiredService<ISanctionService>().ApplyAsync(sanction.AccountId, kind, sanction.Reason, request.AuthorName,
                    sanction.EndsAtUtc?.ToUniversalTime(), request.Id, token);
                return (true, null);
            }
            case LiftSanctionCommand lift:
            {
                var sanctions = services.GetRequiredService<ISanctionService>();
                var history = await sanctions.HistoryAsync(lift.AccountId, token);
                if (!history.Any(s => s.Id == lift.SanctionId)) return (false, "A sanção não é desta conta.");
                var reason = request.Reason.Length > 255 ? request.Reason[..255] : request.Reason;
                return await sanctions.LiftAsync(lift.SanctionId, request.AuthorName, reason, request.Id, token)
                    ? (true, null) : (false, "A sanção já tinha sido levantada.");
            }
            default:
                return (false, "Comando desconhecido.");
        }
    }

    // ---- notice: the tick shows it, the other cores get the exact signed bytes and check them again ----

    private const string NoticeChannel = "management:command";

    private async Task ShowNoticeAsync(SendNoticeCommand notice, ManagementRequest request, CancellationToken token)
    {
        if (request.Channel is { } channel && channel != _channel) return; // for another channel: not shown here
        var chat = _scopes.CreateScope().ServiceProvider.GetRequiredService<IChatManager>();
        _ = token;
        await _tick.RunAsync(() => _ = chat.NoticeAsync(notice.Text)); // it only sends packets: it is done when it returns
    }

    /// <summary>
    /// A notice that another core gave: only the signed body and signature cross the cache, so this core checks the signature, the
    /// expiry and the recipient itself. It leaves no receipt (the core that was asked has it). A repeat of the same id is not shown twice.
    /// </summary>
    private void OnSignedNotice(string message)
    {
        var dot = message.IndexOf('.', StringComparison.Ordinal);
        if (dot <= 0) return;
        try
        {
            var body = Convert.FromBase64String(message[..dot]);
            var (signed, request) = Open(body, Convert.FromBase64String(message[(dot + 1)..]));
            var now = _time.GetUtcNow().UtcDateTime;
            if (!signed || request is not { Command: SendNoticeCommand notice } || !string.Equals(request.Realm, _realm, StringComparison.Ordinal) ||
                request.ExpiresAtUtc.ToUniversalTime() <= now || (request.Channel is { } c && c != _channel) ||
                !_noticesSeen.TryAdd(request.Id, now))
                return;
            foreach (var old in _noticesSeen.Where(x => x.Value < now.AddMinutes(-10)).Select(x => x.Key)) _noticesSeen.TryRemove(old, out _);
            var chat = _scopes.CreateScope().ServiceProvider.GetRequiredService<IChatManager>();
            _ = _tick.RunAsync(() => _ = chat.NoticeAsync(notice.Text));
        }
        catch (FormatException)
        {
            // not ours
        }
    }

    // ---- kick: any core ----

    private async Task<(bool, string?)> KickAsync(IServiceProvider services, KickCharacterCommand kick, CancellationToken token)
    {
        var db = services.GetRequiredService<GameDbContext>();
        var account = await db.Players.AsNoTracking().Where(p => p.Id == kick.CharacterId).Select(p => (Guid?)p.AccountId).FirstOrDefaultAsync(token);
        if (account is not { } id) return (false, "O personagem não existe.");
        if (await IsStaffAsync(services, id, token)) return (false, "É a conta de jogo de alguém da equipa: não se expulsa por aqui.");
        var tokenKey = $"account:token:{id}";
        if (await _cache.Shared.ExistsAsync(tokenKey) == 0) return (false, "O personagem não está no jogo.");

        // every core hears it; the one that has the session closes it, which saves the character and then frees the key
        await _cache.Shared.PublishAsync("account:drop-connection", id);
        for (var waited = 0; waited < 150; waited++)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(100), _time, token);
            if (await _cache.Shared.ExistsAsync(tokenKey) == 0) return (true, null);
        }

        return (false, "O personagem não saiu do jogo.");
    }

    private static async Task<bool> IsStaffAsync(IServiceProvider services, Guid accountId, CancellationToken token) =>
        await services.GetRequiredService<GameDbContext>().PermissionUsers.AsNoTracking().AnyAsync(x => x.Player.AccountId == accountId, token);

    // ---- what a restart (or a failed call to the auth server) left half way ----

    private async Task RecoverLoopAsync(CancellationToken token)
    {
        var startup = true;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(10), _time);
        do
        {
            try
            {
                await RecoverAsync(startup, token);
                startup = false;
            }
            catch (Exception e) when (e is HttpRequestException or DbUpdateException or TaskCanceledException && !token.IsCancellationRequested)
            {
                // the auth server or the database is not there yet: the next pass tries again
            }
        }
        while (await timer.WaitForNextTickAsync(token));
    }

    /// <summary>
    /// A command that is "accepted" and nobody is doing. Notices and kicks leave nothing to look for: they are refused (a notice may have been shown
    /// already). A sanction or a lift is looked up in the auth database by the command's id: found, it is applied; not found, it never happened
    /// (the id is a unique column there) and it is refused, at startup or once it expired.
    /// </summary>
    internal async Task RecoverAsync(bool startup, CancellationToken token)
    {
        await using var scope = _scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<GameDbContext>();
        var open = await db.ManagementCommands.AsNoTracking().Where(x => x.State == StateAccepted).ToListAsync(token);
        var sanctions = scope.ServiceProvider.GetRequiredService<ISanctionService>();
        var now = _time.GetUtcNow().UtcDateTime;
        foreach (var row in open.Where(r => !_inFlight.ContainsKey(r.Id)))
        {
            if (row.Type is not ("sanction-account" or "lift-sanction"))
            {
                await FinishAsync(row.Id, StateRefused, "Interrompido por um reinício antes de acabar.");
            }
            else if (await sanctions.FindByCommandAsync(row.Id, token) is not null)
            {
                await FinishAsync(row.Id, StateApplied, null);
            }
            else if (startup || row.ExpiresAt <= now)
            {
                await FinishAsync(row.Id, StateRefused, "Não chegou a ser aplicado.");
            }
        }
    }

    // ---- storage ----

    /// <summary>Only an "accepted" command changes, once: a final state never goes back</summary>
    private async Task FinishAsync(Guid id, int state, string? detail)
    {
        await using var scope = _scopes.CreateAsyncScope();
        var now = _time.GetUtcNow().UtcDateTime;
        var text = detail is { Length: > ManagementCommandReceipt.MaxDetailLength } ? detail[..ManagementCommandReceipt.MaxDetailLength] : detail;
        await scope.ServiceProvider.GetRequiredService<GameDbContext>().ManagementCommands.Where(x => x.Id == id && x.State == StateAccepted)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.State, (short)state).SetProperty(x => x.Detail, text).SetProperty(x => x.UpdatedAt, now));
        if (_inFlight.TryRemove(id, out var tcs)) tcs.TrySetResult(new ManagementCommandReceipt(id, (CommandState)state, text, now));
    }

    private static ManagementCommandReceipt ToReceipt(ManagementCommandEntry e) =>
        new(e.Id, (CommandState)e.State, e.Detail, DateTime.SpecifyKind(e.UpdatedAt, DateTimeKind.Utc));

    private static string Trim(string? text, int max) => text is null ? "" : text.Length <= max ? text : text[..max];

    [LoggerMessage(Level = LogLevel.Warning, Message = "Management command {Id} failed ({Type})")]
    private static partial void LogFailed(ILogger logger, string type, Guid id);
}
