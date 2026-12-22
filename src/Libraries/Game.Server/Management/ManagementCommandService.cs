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
    private static readonly TimeSpan ExpiryMargin = TimeSpan.FromMinutes(1);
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
    private readonly string _realm, _owner;
    private readonly int _channel, _maxPerHour, _maxPerHourPerType;
    private readonly TimeSpan _othersAfter;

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

        _realm = configuration["Management:Realm"] is { Length: > 0 } r ? r : "realm";
        _channel = int.TryParse(configuration["Management:Commands:ChannelId"], out var c) && c > 0 ? c : 1;
        _owner = $"{_realm}:{_channel}"; // stable across restarts: after one, the instance finds its own commands
        _othersAfter = TimeSpan.FromMinutes(int.TryParse(configuration["Management:Commands:RecoverOthersAfterMinutes"], out var after) && after > 0 ? after : 10);
        _maxPerHourPerType = int.TryParse(configuration["Management:Commands:MaxPerHourPerType"], out var perType) && perType > 0 ? perType : 200;
        _maxPerHour = int.TryParse(configuration["Management:Commands:MaxPerHour"], out var h) && h > 0 ? h : 30;
        var size = int.TryParse(configuration["Management:Commands:QueueSize"], out var q) && q > 0 ? q : 256;
        _queue = Channel.CreateBounded<Work>(new BoundedChannelOptions(size)
        {
            FullMode = BoundedChannelFullMode.Wait, SingleReader = true, SingleWriter = false,
        });
    }

    /// <summary>Who owns the commands this instance takes (realm and channel)</summary>
    internal string Owner => _owner;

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

        var refusal = Check(request, now);
        var entry = new ManagementCommandEntry
        {
            Id = request.Id, Owner = _owner, ContentHash = hash, Type = request.Command.TypeName, AuthorId = Trim(request.AuthorId, 64), AuthorName = Trim(request.AuthorName, 64),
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

        if (refusal is null && await OverLimitAsync(db, entry, now, token) is { } over)
        {
            await FinishAsync(request.Id, StateRefused, over);
            return new SubmitResult(200, await ReadAsync(request.Id, token));
        }

        if (refusal is not null) return new SubmitResult(200, ToReceipt(entry));
        var waiting = _inFlight.GetOrAdd(request.Id, _ => new(TaskCreationOptions.RunContinuationsAsynchronously));
        if (!_queue.Writer.TryWrite(new Work(request, body, signature)))
        {
            _inFlight.TryRemove(request.Id, out _);
            await FinishAsync(request.Id, StateRefused, "The server is busy: the command queue is full.");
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
            return new SubmitResult(200, new ManagementCommandReceipt(known.Id, CommandState.Refused, "The id was already used for another request.", _time.GetUtcNow().UtcDateTime));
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
        if (!string.Equals(request.Realm, _realm, StringComparison.Ordinal)) return "The request is for another realm.";
        var expires = request.ExpiresAtUtc.ToUniversalTime();
        if (expires <= now) return "The request expired.";
        if (expires > now.AddMinutes(5)) return "The validity is too long.";
        if (string.IsNullOrWhiteSpace(request.Reason) || request.Reason.Length > ManagementRequest.MaxReasonLength) return "The reason is not acceptable.";
        if (string.IsNullOrWhiteSpace(request.AuthorId) || request.AuthorId.Length > 64 || string.IsNullOrWhiteSpace(request.AuthorName) ||
            request.AuthorName.Length > 64 || request.AuditHash is null || request.AuditHash.Length > 128 || request.Permission.Length > 64)
            return "The author or the audit data are not acceptable.";
        if (request.Channel is < 1) return "The channel does not exist.";
        return request.Command switch
        {
            KickCharacterCommand k => Permission(request, k, "character.kick"),
            SendNoticeCommand n => string.IsNullOrWhiteSpace(n.Text) || n.Text.Length > SendNoticeCommand.MaxTextLength || n.Text.Any(char.IsControl)
                ? "The notice text is not acceptable." : Permission(request, n, "notice.send"),
            SanctionAccountCommand s => CheckSanction(request, s, now),
            LiftSanctionCommand l => Permission(request, l, "appeal.review", "account.ban"),
            _ => "Comando desconhecido.",
        };
    }

    private static string? Permission(ManagementRequest request, ManagedCommand _, params string[] allowed) =>
        allowed.Contains(request.Permission, StringComparer.Ordinal) ? null : "The permission does not fit this command.";

    private static string? CheckSanction(ManagementRequest request, SanctionAccountCommand s, DateTime now)
    {
        if (s.AccountId == Guid.Empty || !Enum.IsDefined(s.Kind) || s.Kind == ManagedSanctionKind.None) return "The sanction is not acceptable.";
        if (string.IsNullOrWhiteSpace(s.Reason) || s.Reason.Length > 255) return "The sanction reason is not acceptable.";
        if (s.EndsAtUtc is { } end && end.ToUniversalTime() <= now) return "The sanction must end in the future.";
        return s.Kind switch
        {
            // the server decides from the duration, and a weaker permission never passes: a mute with no end or over 7 days is a ban's weight
            ManagedSanctionKind.Mute when s.EndsAtUtc is not { } until || until.ToUniversalTime() > now.AddDays(7) => Permission(request, s, "account.ban"),
            ManagedSanctionKind.Mute => Permission(request, s, "account.mute", "account.suspend", "account.ban"),
            ManagedSanctionKind.Suspend => Permission(request, s, "account.suspend", "account.ban"),
            _ => Permission(request, s, "account.ban"),
        };
    }

    /// <summary>
    /// The limits per hour, counted in the database after the command's own row is in, so two at once see each other and cannot both slip
    /// under. Per author and per type, and a ceiling per type that does not depend on the author: the author is text in the signed body, and a
    /// compromised backoffice must not get past a limit by changing it.
    /// </summary>
    private async Task<string?> OverLimitAsync(GameDbContext db, ManagementCommandEntry mine, DateTime now, CancellationToken token)
    {
        var since = now.AddHours(-1);
        var live = db.ManagementCommands.Where(x => x.Type == mine.Type && x.CreatedAt > since && (x.State == StateAccepted || x.State == StateApplied));
        if (await live.CountAsync(token) > _maxPerHourPerType) return "This type of command reached the hourly limit.";
        return await live.CountAsync(x => x.AuthorId == mine.AuthorId, token) > _maxPerHour
            ? "This author reached the hourly limit for this type of command." : null;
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
        sub.Register<string>(NoticeChannel, message => OnSignedNotice(message));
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
            if (work.Attempt == 0 && request.ExpiresAtUtc.ToUniversalTime() <= _time.GetUtcNow().UtcDateTime) detail = "The request expired in the queue.";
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
            // Not known whether the effect was written: it is not refused. It stays "accepted" and the recovery resolves it (a sanction by
            // asking the auth server for the id, the rest once the command expired).
            LogFailed(_logger, e.GetType().Name, request.Id);
            _inFlight.TryRemove(request.Id, out _);
            return;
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
                _noticesSeen.TryAdd(request.Id, _time.GetUtcNow().UtcDateTime); // the cache gives this core its own message back
                var here = await ShowNoticeAsync(notice, request, token);
                await _cache.Shared.PublishAsync(NoticeChannel, Convert.ToBase64String(work.Body) + "." + Convert.ToBase64String(work.Signature));
                // nobody confirms the other channels: the receipt says what is known
                return (true, here ? "Shown on this channel; published to the others, unconfirmed." : $"Published to channel {request.Channel}; nobody confirmed.");
            case KickCharacterCommand kick:
                return await KickAsync(services, kick, token);
            case SanctionAccountCommand sanction:
            {
                if (await IsStaffAsync(services, sanction.AccountId, token)) return (false, "This is a staff member's game account: it is not sanctioned from here.");
                var kind = sanction.Kind switch { ManagedSanctionKind.Suspend => SanctionKind.SUSPEND, ManagedSanctionKind.Ban => SanctionKind.BAN, _ => SanctionKind.MUTE };
                try
                {
                    await services.GetRequiredService<ISanctionService>().ApplyAsync(sanction.AccountId, kind, sanction.Reason, request.AuthorName,
                        sanction.EndsAtUtc?.ToUniversalTime(), request.Id, token);
                }
                catch (Exception e) when (e is KeyNotFoundException || e is HttpRequestException { StatusCode: System.Net.HttpStatusCode.NotFound })
                {
                    return (false, "account-not-found: the account does not exist."); // the auth server answered: nothing was written
                }

                return (true, null);
            }
            case LiftSanctionCommand lift:
            {
                var sanctions = services.GetRequiredService<ISanctionService>();
                var history = await sanctions.HistoryAsync(lift.AccountId, token);
                if (!history.Any(s => s.Id == lift.SanctionId)) return (false, "The sanction does not belong to this account.");
                var reason = request.Reason.Length > 255 ? request.Reason[..255] : request.Reason;
                return await sanctions.LiftAsync(lift.SanctionId, request.AuthorName, reason, request.Id, token)
                    ? (true, null) : (false, "The sanction had already been lifted.");
            }
            default:
                return (false, "Unknown command.");
        }
    }

    // ---- notice: the tick shows it, the other cores get the exact signed bytes and check them again ----

    private const string NoticeChannel = "management:command";

    private async Task<bool> ShowNoticeAsync(SendNoticeCommand notice, ManagementRequest request, CancellationToken token)
    {
        if (request.Channel is { } channel && channel != _channel) return false; // for another channel: not shown here
        var chat = _scopes.CreateScope().ServiceProvider.GetRequiredService<IChatManager>();
        _ = token;
        await _tick.RunAsync(() => _ = chat.NoticeAsync(notice.Text)); // it only sends packets: it is done when it returns
        return true;
    }

    /// <summary>
    /// A notice that another core gave: only the signed body and signature cross the cache, so this core checks the signature, the
    /// expiry and the recipient itself. It leaves no receipt (the core that was asked has it). A repeat of the same id is not shown twice.
    /// </summary>
    internal bool OnSignedNotice(string message)
    {
        var dot = message.IndexOf('.', StringComparison.Ordinal);
        if (dot <= 0) return false;
        try
        {
            var body = Convert.FromBase64String(message[..dot]);
            var (signed, request) = Open(body, Convert.FromBase64String(message[(dot + 1)..]));
            var now = _time.GetUtcNow().UtcDateTime;
            // the same full check as the HTTP side (permission, text, validity, realm): the cache is not trusted more than a request
            if (!signed || request is not { Command: SendNoticeCommand notice } || Check(request, now) is not null ||
                (request.Channel is { } c && c != _channel) || !_noticesSeen.TryAdd(request.Id, now))
                return false;
            foreach (var old in _noticesSeen.Where(x => x.Value < now.AddMinutes(-10)).Select(x => x.Key)) _noticesSeen.TryRemove(old, out _);
            var chat = _scopes.CreateScope().ServiceProvider.GetRequiredService<IChatManager>();
            _ = _tick.RunAsync(() => _ = chat.NoticeAsync(notice.Text));
            return true;
        }
        catch (FormatException)
        {
            return false; // not ours
        }
    }

    // ---- kick: any core ----

    private async Task<(bool, string?)> KickAsync(IServiceProvider services, KickCharacterCommand kick, CancellationToken token)
    {
        var db = services.GetRequiredService<GameDbContext>();
        var account = await db.Players.AsNoTracking().Where(p => p.Id == kick.CharacterId).Select(p => (Guid?)p.AccountId).FirstOrDefaultAsync(token);
        if (account is not { } id) return (false, "The character does not exist.");
        if (await IsStaffAsync(services, id, token)) return (false, "This is a staff member's game account: it is not kicked from here.");
        var tokenKey = $"account:token:{id}";
        if (await _cache.Shared.ExistsAsync(tokenKey) == 0) return (false, "The character is not in the game.");

        // every core hears it; the one that has the session closes it, which saves the character and then frees the key
        await _cache.Shared.PublishAsync("account:drop-connection", id);
        for (var waited = 0; waited < 150; waited++)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(100), _time, token);
            if (await _cache.Shared.ExistsAsync(tokenKey) == 0) return (true, null);
        }

        return (false, "The character did not leave the game.");
    }

    private static async Task<bool> IsStaffAsync(IServiceProvider services, Guid accountId, CancellationToken token) =>
        await services.GetRequiredService<GameDbContext>().PermissionUsers.AsNoTracking().AnyAsync(x => x.Player.AccountId == accountId, token);

    // ---- what a restart (or a failed call to the auth server) left half way ----

    private async Task RecoverLoopAsync(CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(10), _time);
        do
        {
            try
            {
                await RecoverAsync(token);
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
    /// (the id is a unique column there) and it is refused, but only once the command expired with a margin: a call that is still on its way may write.
    /// </summary>
    internal async Task RecoverAsync(CancellationToken token)
    {
        await using var scope = _scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<GameDbContext>();
        var open = await db.ManagementCommands.AsNoTracking().Where(x => x.State == StateAccepted).ToListAsync(token);
        var sanctions = scope.ServiceProvider.GetRequiredService<ISanctionService>();
        var now = _time.GetUtcNow().UtcDateTime;
        foreach (var row in open.Where(r => !_inFlight.ContainsKey(r.Id)))
        {
            // Each instance resolves its own commands; another one's only when it has been silent for a long time (it may be alive and doing it)
            if (row.Owner != _owner && row.CreatedAt > now - _othersAfter) continue;
            if (row.Type is not ("sanction-account" or "lift-sanction"))
            {
                // a notice or a kick leaves nothing to look for: after it expired (with the margin) it is closed as not known to have happened
                if (row.ExpiresAt + ExpiryMargin <= now) await FinishAsync(row.Id, StateRefused, "Interrupted before it finished; the outcome is not known.");
            }
            else if (await sanctions.FindByCommandAsync(row.Id, token) is not null)
            {
                await FinishAsync(row.Id, StateApplied, null);
            }
            // a call to the auth server may still be on its way and write: only after the command expired, with a margin, is "not there" an answer
            else if (row.ExpiresAt + ExpiryMargin <= now)
            {
                await FinishAsync(row.Id, StateRefused, "It was never applied.");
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
