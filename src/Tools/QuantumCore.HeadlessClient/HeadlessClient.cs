using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using QuantumCore.API.Game.Types;
using QuantumCore.API.Game.Types.Players;
using QuantumCore.API.Packets;
using QuantumCore.Auth.Packets;
using QuantumCore.Core.Packets;
using QuantumCore.Networking;
using QuantumCore.Networking.Cipher;

namespace QuantumCore.HeadlessClient;

/// <summary>
/// A bot that speaks the protocol of our server like the real client: auth login, token login on the game
/// server, character create/select and entering the game. See docs/plan/TESTES-HEADLESS.md.
/// </summary>
public sealed class HeadlessClient : IAsyncDisposable
{
    /// <summary>Game port of <c>Executables/Single</c>, used when no game endpoint is given</summary>
    public const int DefaultGamePort = 13001;

    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);

    /// <summary>Key of the reader for what the auth server sends</summary>
    internal const string MODE_AUTH = "auth";

    /// <summary>Key of the reader for what the game server sends</summary>
    internal const string MODE_GAME = "game";

    // Same packets and reader as the server (QuantumCore.Protocol), with the direction flipped
    private static readonly ServiceProvider PacketServices = new ServiceCollection()
        .AddLogging()
        .AddSingleton<IConfiguration>(new ConfigurationBuilder().Build())
        .AddKeyedSingleton<IPacketManager>(MODE_AUTH, (provider, _) => new PacketManager(
            provider.GetRequiredService<ILogger<PacketManager>>(), ProtocolPackets.Auth(EDirection.OUTGOING)))
        .AddKeyedSingleton<IPacketManager>(MODE_GAME, (provider, _) => new PacketManager(
            provider.GetRequiredService<ILogger<PacketManager>>(), ProtocolPackets.Game(EDirection.OUTGOING)))
        .AddKeyedSingleton<IPacketReader, PacketReader>(MODE_AUTH)
        .AddKeyedSingleton<IPacketReader, PacketReader>(MODE_GAME)
        .BuildServiceProvider();

    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly List<PacketLogEntry> _log = [];
    private readonly TimeSpan _timeout;
    private PacketConnection? _game;
    private CipherClientOptions? _cipherOptions;
    private int _syncs;
    private TimeSpan? _lastAttack;
    private bool _attackUnconfirmed; // a hit sent without a reply (SendAsync): SyncAsync confirms it

    /// <summary>
    /// Least time between two <see cref="Attack"/> packets, as a player at a combo's pace: the server refuses hits
    /// faster than its limit (S2-04, 294 ms bare-handed at the default attack speed). Zero sends them at once.
    /// Counted from when the bot knows the server ran the last hit (its <see cref="DamageInfo"/>, or a
    /// <see cref="SyncAsync"/>), not from when it sent it: the server times each hit when the tick runs it, and a
    /// hit that waited longer for the tick than the next one left less than this between them (the first hit of a
    /// process, while it compiles the combat code: 285 ms of 400, 1 run in 30).
    /// </summary>
    public TimeSpan AttackInterval { get; set; } = TimeSpan.FromMilliseconds(400);

    public string Username { get; }

    /// <summary>Character list as the game server sent it after the token login</summary>
    public Characters Characters { get; private set; } = new();

    /// <summary>Empire the game server sent after the token login</summary>
    public EEmpire AccountEmpire { get; private set; }

    /// <summary>Every packet sent and received on the auth and game connections, in order</summary>
    public IReadOnlyList<PacketLogEntry> PacketLog
    {
        get
        {
            lock (_log)
            {
                return _log.ToArray();
            }
        }
    }

    /// <summary>False: the game connection stops answering the server's Ping (a client that keeps sending but never
    /// answers, S1-138)</summary>
    public bool AnswerPings
    {
        get => Game.AnswerPings;
        set => Game.AnswerPings = value;
    }

    private PacketConnection Game => _game ?? throw new InvalidOperationException("Not connected to the game");

    private HeadlessClient(string username, TimeSpan timeout)
    {
        Username = username;
        _timeout = timeout;
    }

    /// <summary>
    /// Logs in on the auth server, connects to the game server with the token and waits for the character list.
    /// </summary>
    /// <param name="auth">Auth server endpoint</param>
    /// <param name="game">Game server endpoint; defaults to the auth address with <see cref="DefaultGamePort"/></param>
    /// <param name="username">Test account</param>
    /// <param name="password">Test account password (never logged)</param>
    /// <param name="timeout">Timeout for each step; defaults to <see cref="DefaultTimeout"/></param>
    /// <param name="clientVersion">Sent before the login, as a client of ours does (S2-26); null logs in as an
    /// original client, which sends none</param>
    /// <param name="cancellationToken"></param>
    public static Task<HeadlessClient> ConnectAsync(IPEndPoint auth, IPEndPoint? game, string username,
        string password, TimeSpan? timeout = null, System.Version? clientVersion = null,
        CancellationToken cancellationToken = default)
        => ConnectAsync(auth, game, username, password, null, timeout, clientVersion, cancellationToken);

    /// <summary>
    /// As <see cref="ConnectAsync(IPEndPoint, IPEndPoint?, string, string, TimeSpan?, System.Version?, CancellationToken)"/>,
    /// asking both servers for the cipher of ADR-005 (<paramref name="cipher"/>; null: in the clear). A server that closes
    /// during the negotiation is tried again a few times, waiting longer each time and by a random amount; a server whose
    /// signature or key is not the expected one is not.
    /// </summary>
    public static async Task<HeadlessClient> ConnectAsync(IPEndPoint auth, IPEndPoint? game, string username,
        string password, CipherClientOptions? cipher, TimeSpan? timeout = null, System.Version? clientVersion = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(auth);
        ArgumentNullException.ThrowIfNull(username);
        ArgumentNullException.ThrowIfNull(password);
        var client = new HeadlessClient(username, timeout ?? DefaultTimeout) { _cipherOptions = cipher };
        try
        {
            await client.LoginAsync(auth, game ?? new IPEndPoint(auth.Address, DefaultGamePort), password,
                clientVersion, cancellationToken);
            return client;
        }
        catch
        {
            await client.DisposeAsync();
            throw;
        }
    }

    private async Task LoginAsync(IPEndPoint authEndpoint, IPEndPoint gameEndpoint, string password,
        System.Version? clientVersion, CancellationToken cancellationToken)
    {
        // The client sends a 128-bit XTEA key with the login. Our server reads and ignores it: no traffic is
        // encrypted (see the PR of S0-04), so the key only fills the field like the real client does.
        var xteaKey = new uint[4];
        RandomNumberGenerator.Fill(MemoryMarshal.AsBytes(xteaKey.AsSpan()));

        uint token;
        await using (var auth = await ConnectAsync("auth", authEndpoint, MODE_AUTH, cancellationToken))
        {
            await auth.WaitForAsync<GcPhase>(p => p.Phase == EPhase.AUTH, _timeout, cancellationToken);
            if (clientVersion is not null)
            {
                await auth.SendAsync(new ClientVersion
                {
                    Major = (ushort)clientVersion.Major, Minor = (ushort)clientVersion.Minor,
                    Patch = (ushort)Math.Max(0, clientVersion.Build)
                }, cancellationToken);
            }

            await auth.SendAsync(new LoginRequest { Username = Username, Password = password, EncryptKey = xteaKey },
                cancellationToken);
            var reply = await auth.WaitForAsync<object>(p => p is LoginSuccess or LoginFailed,
                _timeout, cancellationToken);
            if (reply is LoginFailed failed)
            {
                // S2-26: the server sends the least version it takes before the LoginFailed, on the same connection
                var min = PacketLog.Where(e => e is { Sent: false, Connection: "auth" })
                    .Select(e => e.Packet).OfType<MinClientVersion>().LastOrDefault();
                var needs = min is null ? "" : $" (the server needs version {min.Major}.{min.Minor}.{min.Patch})";
                throw new InvalidOperationException($"Login of {Username} failed: {failed.Status}{needs}");
            }

            token = ((LoginSuccess)reply).Key;
        }

        _game = await ConnectAsync("game", gameEndpoint, MODE_GAME, cancellationToken);
        await _game.WaitForAsync<GcPhase>(p => p.Phase == EPhase.LOGIN, _timeout, cancellationToken);
        await _game.SendAsync(new TokenLogin { Username = Username, Key = token, Xteakeys = xteaKey },
            cancellationToken);
        AccountEmpire = (await _game.WaitForAsync<Empire>(null, _timeout, cancellationToken)).EmpireId;
        Characters = await _game.WaitForAsync<Characters>(null, _timeout, cancellationToken);
    }

    /// <summary>
    /// Selects the character called <paramref name="name"/>, creating it in the first free slot if the account
    /// does not have it. Returns once the server is in the loading phase.
    /// For a new account the empire sent is <see cref="AccountEmpire"/>; send another <see cref="API.Packets.Empire"/>
    /// before this call to choose a different one.
    /// </summary>
    public async Task<Character> CreateOrSelectCharacterAsync(string name, EPlayerClassGendered playerClass,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(name);
        var list = Characters.CharacterList;
        var slot = Array.FindIndex(list, c => c.Id != 0 && c.Name == name);
        if (slot < 0)
        {
            slot = Array.FindIndex(list, c => c.Id == 0);
            if (slot < 0)
            {
                throw new InvalidOperationException($"Account {Username} has no free character slot");
            }

            if (list.All(c => c.Id == 0))
            {
                // like the empire selection screen of a new account
                await Game.SendAsync(new Empire { EmpireId = AccountEmpire }, cancellationToken);
            }

            await Game.SendAsync(new CreateCharacter { Slot = (byte)slot, Name = name, Class = playerClass },
                cancellationToken);
            var reply = await Game.WaitForAsync<object>(
                p => p is CreateCharacterSuccess or CreateCharacterFailure, _timeout, cancellationToken);
            if (reply is CreateCharacterFailure failure)
            {
                throw new InvalidOperationException($"Creating character {name} failed (error {failure.Error})");
            }

            var success = (CreateCharacterSuccess)reply;
            slot = success.Slot;
            list[slot] = success.Character;
        }

        await Game.SendAsync(new SelectCharacter { Slot = (byte)slot }, cancellationToken);
        await Game.WaitForAsync<GcPhase>(p => p.Phase == EPhase.LOADING, _timeout, cancellationToken);
        return list[slot];
    }

    /// <summary>Sends <see cref="EnterGame"/> and waits until the server is in the game phase</summary>
    public async Task EnterGameAsync(CancellationToken cancellationToken = default)
    {
        await Game.SendAsync(new EnterGame(), cancellationToken);
        await Game.WaitForAsync<GcPhase>(p => p.Phase == EPhase.GAME, _timeout, cancellationToken);
    }

    /// <summary>
    /// Starts walking to (<paramref name="x"/>, <paramref name="y"/>), like a click on the ground. The server
    /// does not answer the mover; nearby players get a <see cref="CharacterMoveOut"/>.
    /// </summary>
    public Task MoveToAsync(int x, int y, CancellationToken cancellationToken = default)
    {
        return Game.SendAsync(new CharacterMove
        {
            MovementType = CharacterMovementType.MOVE,
            PositionX = x,
            PositionY = y,
            Time = (uint)_clock.ElapsedMilliseconds
        }, cancellationToken);
    }

    /// <summary>Normal attack on <paramref name="vid"/>; returns the <see cref="DamageInfo"/> of that hit</summary>
    public async Task<DamageInfo> AttackAsync(uint vid, CancellationToken cancellationToken = default)
    {
        await PaceAttackAsync(cancellationToken);
        await Game.SendAsync(new Attack { Vid = vid, Time = (uint)_clock.ElapsedMilliseconds }, cancellationToken);
        var damage = await Game.WaitForAsync<DamageInfo>(d => d.Vid == vid, _timeout, cancellationToken);
        _lastAttack = _clock.Elapsed; // the server ran it, and the hits sent before it, before this
        _attackUnconfirmed = false;
        return damage;
    }

    private async Task PaceAttackAsync(CancellationToken cancellationToken)
    {
        var wait = _lastAttack + AttackInterval - _clock.Elapsed;
        if (wait > TimeSpan.Zero) await Task.Delay(wait.Value, cancellationToken);
        _lastAttack = _clock.Elapsed;
    }

    /// <summary>Says <paramref name="message"/> in normal chat (or runs it, if it starts with '/')</summary>
    public Task ChatAsync(string message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        return Game.SendAsync(new ChatIncoming { MessageType = ChatMessageType.NORMAL, Message = message },
            cancellationToken);
    }

    /// <summary>
    /// Returns once the server has handled every packet sent before this call: the packets of one connection are
    /// handled in order, and a normal chat line comes back to the sender. Nearby players see the line too.
    /// </summary>
    public async Task SyncAsync(CancellationToken cancellationToken = default)
    {
        var line = $"sync {Interlocked.Increment(ref _syncs)}";
        await ChatAsync(line, cancellationToken);
        await Game.WaitForAsync<ChatOutcoming>(m => m.Message.EndsWith(": " + line, StringComparison.Ordinal),
            _timeout, cancellationToken);
        if (_attackUnconfirmed)
        {
            _attackUnconfirmed = false;
            _lastAttack = _clock.Elapsed; // the server ran the hits sent before the line
        }
    }

    /// <summary>Sends any client packet on the game connection; a normal hit (<see cref="Attack"/>) at <see cref="AttackInterval"/></summary>
    public async Task SendAsync<T>(T packet, CancellationToken cancellationToken = default)
        where T : IPacketSerializable
    {
        if (packet is Attack { SkillMotion: 0 })
        {
            await PaceAttackAsync(cancellationToken); // the server paces only these
            _attackUnconfirmed = true;
        }

        await Game.SendAsync(packet, cancellationToken);
    }

    /// <inheritdoc cref="PacketConnection.SendRawAsync"/>
    internal Task SendRawAsync(ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken = default) =>
        Game.SendRawAsync(bytes, cancellationToken);

    /// <inheritdoc cref="PacketConnection.WaitForAsync{T}"/>
    public Task<T> WaitForAsync<T>(Func<T, bool>? predicate, TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        return Game.WaitForAsync(predicate, timeout, cancellationToken);
    }

    /// <inheritdoc cref="PacketConnection.TryTake{T}"/>
    public bool TryTake<T>(Func<T, bool>? predicate, [MaybeNullWhen(false)] out T packet) =>
        Game.TryTake(predicate, out packet);

    /// <summary>Reader for the packets the auth (<see cref="MODE_AUTH"/>) or game server sends</summary>
    internal static IPacketReader GetPacketReader(string mode) =>
        PacketServices.GetRequiredKeyedService<IPacketReader>(mode);

    private async Task<PacketConnection> ConnectAsync(string name, IPEndPoint endpoint, string mode,
        CancellationToken cancellationToken)
    {
        var service = mode == MODE_AUTH ? CipherService.Auth : CipherService.Game;
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return await PacketConnection.ConnectAsync(name, endpoint, GetPacketReader(mode), Log, _timeout,
                    _cipherOptions, service, cancellationToken);
            }
            catch (IOException) when (_cipherOptions is not null && attempt < 4)
            {
                // the server closed during the negotiation (its limits): wait, longer each time and by chance
                var wait = TimeSpan.FromMilliseconds(100 * (1 << attempt) * (1 + RandomNumberGenerator.GetInt32(1000) / 1000.0));
                await Task.Delay(wait, cancellationToken);
            }
        }
    }

    private void Log(PacketConnection connection, bool sent, object packet)
    {
        lock (_log)
        {
            _log.Add(new PacketLogEntry(_clock.Elapsed, connection.Name, sent, Redact(packet)));
        }
    }

    /// <summary>
    /// The log ends up in bug reports: copies of the packets with the password, the session token and the
    /// XTEA key left out (rule 8 of CLAUDE.md). Other packets are kept as they are.
    /// </summary>
    internal static object Redact(object packet) => packet switch
    {
        LoginRequest login => new LoginRequest { Username = login.Username, Password = "***" },
        LoginSuccess success => new LoginSuccess { Result = success.Result },
        TokenLogin tokenLogin => new TokenLogin { Username = tokenLogin.Username },
        _ => packet
    };

    public async ValueTask DisposeAsync()
    {
        if (_game is not null)
        {
            await _game.DisposeAsync();
        }
    }
}

/// <summary>One packet of <see cref="HeadlessClient.PacketLog"/></summary>
public readonly record struct PacketLogEntry(TimeSpan Time, string Connection, bool Sent, object Packet)
{
    public override string ToString() =>
        $"{Time.TotalMilliseconds,7:0} ms {Connection} {(Sent ? ">>" : "<<")} {Packet.GetType().Name}";
}
