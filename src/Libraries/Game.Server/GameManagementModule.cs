using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using QuantumCore.Game.Extensions;
using QuantumCore.Game.Management;
using QuantumCore.API;
using QuantumCore.API.Game.Types.Players;
using QuantumCore.Game.Persistence;
using QuantumCore.Game.Persistence.Entities;
using QuantumCore.Management;

namespace QuantumCore.Game;

public sealed record ManagedChannel(string Name, bool Online, int Players);

public sealed record ManagedStatus(string Realm, bool Online, int PlayersOnline, IReadOnlyList<ManagedChannel> Channels);

public sealed record ManagedChannelHealth(string Name, string State, int? Players, double? TickP99Ms, int? Entities, DateTime? StartedAtUtc);

/// <summary>Null is "not applicable or not known", never zero</summary>
public sealed record ManagedHealth(DateTime ReadAtUtc, int PlayersOnline, double? TickP99Ms, double TickLimitMs, long WriteQueueLength,
    long RefusedWrites, IReadOnlyList<ManagedChannelHealth> Channels);

public sealed record ManagedItem(Guid Id, uint Vnum, string Name, int Count, string Window, uint Position,
    IReadOnlyList<string> Bonuses, IReadOnlyList<string> Sockets);

public sealed record ManagedCharacter(uint Id, Guid AccountId, string Name, int Level, string Class, long Yang, string? Guild, bool Online,
    string? Channel, DateTime ReadAtUtc, string Source, IReadOnlyList<ManagedItem> Items);

/// <summary>What the staff sees of a character of an account</summary>
public sealed record ManagedAccountCharacter(uint Id, string Name, int Level, string Class, string Kingdom, long Yang, string? Guild, bool Online);

/// <summary>What the owner sees: only what the site needs, no items, no yang</summary>
public sealed record OwnCharacter(uint Id, string Name, int Level, string Class, string Kingdom);

public sealed record ManagedGmCommand(long Id, DateTime AtUtc, string Author, string Command, string? Target, string Result);

/// <summary>The part of the management API (ADR-007) that belongs to the game: status, health, character sheets, the GM command log</summary>
public sealed class GameManagementModule(IConfiguration configuration, TickStats tickStats, ManagementCommandService commands,
    IOptions<GameOptions>? game = null, TimeProvider? time = null) : IManagementModule
{
    /// <summary>The time one tick may take: a second divided by the tick rate</summary>
    private readonly double _tickLimitMs = 1000.0 / (game?.Value ?? new GameOptions()).TickRate;
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly string _channel = configuration["Management:ChannelName"] is { Length: > 0 and <= 32 } name ? name : "game";
    private readonly string _realm = configuration["Management:Realm"] is { Length: > 0 and <= 32 } realm ? realm : "realm";

    public void Map(ManagementRoutes routes)
    {
        ArgumentNullException.ThrowIfNull(routes);
        routes.Get("/status", ManagementScope.Site, call => Task.FromResult(Status(call)));
        routes.Get("/health", ManagementScope.Read, call => Task.FromResult(Health(call)));
        routes.Get("/characters/{id:long}", ManagementScope.Read, CharacterAsync);
        routes.Get("/accounts/{id:guid}/characters", ManagementScope.Read, call => CharactersOfAsync(call, owner: false));
        routes.Get("/accounts/mine/{id:guid}/characters", ManagementScope.Site, call => CharactersOfAsync(call, owner: true));
        routes.Get("/gm-commands", ManagementScope.Read, GmCommandsAsync);
        if (!commands.Enabled) return; // without a public key there is no command route
        routes.Post("/commands", ManagementScope.Command, SendCommandAsync, ManagementOptions.MaxBodyBytes);
        routes.Get("/commands/{id:guid}", ManagementScope.Read, async call =>
            await commands.ReceiptAsync(Guid.Parse((string)call.Http.Request.RouteValues["id"]!), call.Token) is { } receipt
                ? Results.Json(receipt, ManagementJson.Strict) : ManagementJson.NotFound("command-not-found"));
    }

    private int Online() => tickStats.Online.Count;

    private IResult Status(ManagementCall call)
    {
        var online = Online();
        return Results.Json(new ManagedStatus(_realm, true, online, [new ManagedChannel(_channel, true, online)]), ManagementJson.Strict);
    }

    private IResult Health(ManagementCall call)
    {
        var queue = call.Services.GetService<WriteBehindQueue>();
        var online = Online();
        var p99 = tickStats.P99();
        return Results.Json(new ManagedHealth(_time.GetUtcNow().UtcDateTime, online, p99, _tickLimitMs, queue?.Pending ?? 0, queue?.Refused ?? 0,
            [new ManagedChannelHealth(_channel, p99 is null ? "offline" : "online", online, p99, null, null)]), ManagementJson.Strict);
    }

    /// <summary>Without a valid signature: 403 and no receipt. With one, the server decides again and answers with the receipt</summary>
    private async Task<IResult> SendCommandAsync(ManagementCall call)
    {
        var http = call.Http;
        if (!http.Request.Headers.TryGetValue("X-Qcx-Signature", out var header) || header.ToString() is not { Length: <= 128 } text) return Results.StatusCode(403);
        byte[] signature;
        try
        {
            signature = Convert.FromBase64String(text);
        }
        catch (FormatException)
        {
            return Results.StatusCode(403);
        }

        byte[] body;
        try
        {
            using var buffer = new MemoryStream();
            await http.Request.Body.CopyToAsync(buffer, call.Token);
            body = buffer.ToArray();
        }
        catch (BadHttpRequestException)
        {
            return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        }

        var (signed, request) = commands.Open(body, signature);
        if (!signed) return Results.StatusCode(403);
        if (request is null) return Results.BadRequest();
        var result = await commands.SubmitAsync(request, body, signature, call.Token);
        var status = result.Status == 200 && result.Receipt is { IsFinal: false } ? 202 : result.Status;
        return Results.Json(result.Receipt, ManagementJson.Strict, statusCode: status);
    }

    private async Task<IResult> CharacterAsync(ManagementCall call)
    {
        if (!uint.TryParse((string)call.Http.Request.RouteValues["id"]!, out var id)) return ManagementJson.NotFound("character-not-found");
        var db = call.Services.GetRequiredService<GameDbContext>();
        var p = await db.Players.AsNoTracking().Where(x => x.Id == id)
            .Select(x => new { x.Id, x.AccountId, x.Name, x.Level, x.PlayerClass, x.Gold, Guild = x.Guild == null ? null : x.Guild.Name })
            .FirstOrDefaultAsync(call.Token);
        if (p is null) return ManagementJson.NotFound("character-not-found");
        var items = await db.Items.AsNoTracking().Where(i => i.PlayerId == id).OrderBy(i => i.Window).ThenBy(i => i.Position).ToListAsync(call.Token);
        var itemManager = call.Services.GetService<IItemManager>();
        var snapshot = tickStats.Online; // from the tick, up to a second old
        var online = snapshot.Contains(id);
        var cls = Enum.IsDefined((EPlayerClass)p.PlayerClass) ? ((EPlayerClass)p.PlayerClass).ToString().ToLowerInvariant() : "?";
        return Results.Json(new ManagedCharacter(p.Id, p.AccountId, p.Name, p.Level, cls, p.Gold, p.Guild, online,
            online ? _channel : null, _time.GetUtcNow().UtcDateTime, "database",
            [.. items.Select(i => new ManagedItem(i.Id, i.ItemId, itemManager?.GetItem(i.ItemId)?.Name ?? "", i.Count,
                i.Window switch { 1 => "inventory", 2 => "equipment", var w => $"window-{w}" }, i.Position, Bonuses(i), Sockets(i)))]),
            ManagementJson.Strict);
    }

    /// <summary>The login server owns the accounts: an account without characters here is an empty list, never a 404</summary>
    private async Task<IResult> CharactersOfAsync(ManagementCall call, bool owner)
    {
        var account = Guid.Parse((string)call.Http.Request.RouteValues["id"]!);
        var rows = await call.Services.GetRequiredService<GameDbContext>().Players.AsNoTracking().Where(x => x.AccountId == account).OrderBy(x => x.Id)
            .Select(x => new { x.Id, x.Name, x.Level, x.PlayerClass, x.Empire, x.Gold, Guild = x.Guild == null ? null : x.Guild.Name }).ToListAsync(call.Token);
        var snapshot = tickStats.Online;
        static string Class(byte c) => Enum.IsDefined((EPlayerClass)c) ? ((EPlayerClass)c).ToString().ToLowerInvariant() : "?";
        return owner
            ? Results.Json(rows.Select(r => new OwnCharacter(r.Id, r.Name, r.Level, Class(r.PlayerClass), r.Empire.ToString().ToLowerInvariant())), ManagementJson.Strict)
            : Results.Json(rows.Select(r => new ManagedAccountCharacter(r.Id, r.Name, r.Level, Class(r.PlayerClass), r.Empire.ToString().ToLowerInvariant(), r.Gold,
                r.Guild, snapshot.Contains(r.Id))), ManagementJson.Strict);
    }

    private static List<string> Bonuses(Item i)
    {
        (byte Type, short Value)[] all = [(i.AttrType0, i.AttrValue0), (i.AttrType1, i.AttrValue1), (i.AttrType2, i.AttrValue2),
            (i.AttrType3, i.AttrValue3), (i.AttrType4, i.AttrValue4), (i.AttrType5, i.AttrValue5), (i.AttrType6, i.AttrValue6)];
        return [.. all.Where(a => a.Type != 0).Select(a => $"{a.Type}: {a.Value}")];
    }

    private static List<string> Sockets(Item i) => [.. new[] { i.Socket0, i.Socket1, i.Socket2 }.Where(s => s != 0).Select(s => s.ToString(System.Globalization.CultureInfo.InvariantCulture))];

    private async Task<IResult> GmCommandsAsync(ManagementCall call)
    {
        var q = call.Http.Request.Query;
        DateTime? before = null;
        if (q.ContainsKey("before"))
        {
            if (!DateTime.TryParse(q["before"], System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var parsed))
                return Results.BadRequest();
            before = parsed;
        }

        var max = Math.Clamp(int.TryParse(q["max"], out var n) ? n : 100, 1, 200);
        var db = call.Services.GetRequiredService<GameDbContext>();
        // the page after (OccurredAt, Id): entries of the same instant are not lost between two pages
        long? beforeId = long.TryParse(q["before-id"], out var bid) ? bid : null;
        var rows = await db.GmCommandLog.AsNoTracking()
            .Where(e => before == null || e.OccurredAt < before || (beforeId != null && e.OccurredAt == before && e.Id < beforeId))
            .OrderByDescending(e => e.OccurredAt).ThenByDescending(e => e.Id).Take(max)
            .Select(e => new { e.Id, e.OccurredAt, e.PlayerName, e.Command, e.Target, Outcome = EF.Property<GmCommandResult>(e, "Result") })
            .ToListAsync(call.Token);
        return Results.Json(rows.Select(e => new ManagedGmCommand(e.Id, DateTime.SpecifyKind(e.OccurredAt, DateTimeKind.Utc), e.PlayerName,
            e.Command, e.Target, e.Outcome.ToString().ToLowerInvariant())), ManagementJson.Strict);
    }
}
