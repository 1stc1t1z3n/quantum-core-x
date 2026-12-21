using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NSubstitute;
using QuantumCore;
using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Game.Guild;
using QuantumCore.API.Game.Types;
using QuantumCore.API.Game.World;
using QuantumCore.API.Packets;
using QuantumCore.Cache;
using QuantumCore.Caching;
using QuantumCore.Caching.InMemory;
using QuantumCore.Core.Event;
using QuantumCore.Core.Networking;
using QuantumCore.Game;
using QuantumCore.Game.PacketHandlers;
using QuantumCore.Networking;

namespace Game.Tests;

/// <summary>
/// Session token lifecycle (S1-13): SEC-12 (a, b) and SEC-13 of docs/qa/matriz-seguranca-e2e.md, against the
/// in-memory cache (PersistAsync is a no-op there, so "no key without TTL" is asserted on the calls made).
/// </summary>
public sealed class TokenSessionTests : IAsyncLifetime
{
    private const string USERNAME = "sessao";
    private const uint KEY = 0xDEADBEEF;
    private const uint NEW_KEY = 0x0BADF00D;
    private static readonly Guid AccountId = Guid.Parse("8f0e6d6a-61c4-4c1e-9a43-2a4b8d3e7f10");
    private static readonly string AccountTokenKey = $"account:token:{AccountId}";

    private readonly InMemoryRedisStore _server = new();
    private readonly InMemoryRedisStore _shared = new();
    private readonly IRedisStore _serverSpy;
    private readonly IRedisStore _sharedSpy;
    private readonly ICacheManager _cache = Substitute.For<ICacheManager>();
    private readonly ListLogger<TokenLoginHandler> _handlerLog = new();
    private readonly ListLogger<GameConnection> _connectionLog = new();
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly List<IDisposable> _disposables = [];
    private readonly EventSystem _events = new();
    private readonly TokenLoginHandler _handler;
    private readonly ISanctionService _sanctions = Substitute.For<ISanctionService>();

    public TokenSessionTests()
    {
        _serverSpy = Spy(_server);
        _sharedSpy = Spy(_shared);
        _cache.Server.Returns(_serverSpy);
        _cache.Shared.Returns(_sharedSpy);

        var playerManager = Substitute.For<IPlayerManager>();
        playerManager.GetPlayersAsync(AccountId).Returns(Task.FromResult(Array.Empty<PlayerData>()));
        _handler = new TokenLoginHandler(_handlerLog, _cache, Substitute.For<IWorld>(), playerManager,
            Substitute.For<IGuildManager>(), TestGameConnection.DefaultHosting(), _sanctions);
    }

    public ValueTask InitializeAsync()
    {
        _listener.Start();
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        foreach (var disposable in _disposables)
        {
            disposable.Dispose();
        }

        _listener.Stop();
        _listener.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task Sec13_SameTokenOnSecondConnectionWhileSessionLive_IsRefusedAsync()
    {
        await IssueTokenAsync(KEY);
        var first = await NewConnectionAsync();
        (await LoginAsync(first, KEY)).Should().BeTrue();

        var second = await NewConnectionAsync();
        (await LoginAsync(second, KEY)).Should().BeFalse();
        second.AccountId.Should().BeNull();
    }

    /// <summary>
    /// S2-50: a token issued before a sanction (or the one of a warp between cores, or a login that raced the sanction)
    /// does not enter: the game asks the auth server's sanctions at the door, and the session keys are freed
    /// </summary>
    [Fact]
    public async Task ATokenIssuedBeforeASanction_DoesNotEnter_AndFreesTheSessionAsync()
    {
        await IssueTokenAsync(KEY);
        _sanctions.GetLoginBlockAsync(AccountId, Arg.Any<CancellationToken>()).Returns(new SanctionData(Guid.NewGuid(),
            AccountId, SanctionKind.BAN, "motivo", "GM", DateTime.UtcNow, null, null, null, null));
        var connection = await NewConnectionAsync();

        (await LoginAsync(connection, KEY)).Should().BeFalse();

        connection.AccountId.Should().BeNull();
        (await _server.ExistsAsync($"token:{KEY}")).Should().Be(0, "the token is spent");
        (await _shared.ExistsAsync(AccountTokenKey)).Should().Be(0, "a lifted sanction finds the account free to log in");
    }

    /// <summary>If the auth server does not answer, the entry is refused: a sanction is not skipped because a call failed</summary>
    [Fact]
    public async Task IfTheSanctionsCannotBeRead_TheEntryIsRefused_AndTheTokenIsKeptAsync()
    {
        await IssueTokenAsync(KEY);
        _sanctions.GetLoginBlockAsync(AccountId, Arg.Any<CancellationToken>())
            .Returns<SanctionData?>(_ => throw new HttpRequestException("down"));

        (await LoginAsync(await NewConnectionAsync(), KEY)).Should().BeFalse();

        (await _server.ExistsAsync($"token:{KEY}")).Should().Be(1, "a new try with the auth server back is possible");
        _sanctions.GetLoginBlockAsync(AccountId, Arg.Any<CancellationToken>()).Returns((SanctionData?)null);
        (await LoginAsync(await NewConnectionAsync(), KEY)).Should().BeTrue();
    }

    [Fact]
    public async Task Sec12b_TokenReplayAfterClosingInSelect_IsRefusedAsync()
    {
        await IssueTokenAsync(KEY);
        var first = await NewConnectionAsync();
        (await LoginAsync(first, KEY)).Should().BeTrue();
        first.Phase.Should().Be(EPhase.SELECT);

        await first.EndAsync(expected: false);

        (await _server.ExistsAsync($"token:{KEY}")).Should().Be(0);
        (await _shared.ExistsAsync(AccountTokenKey)).Should().Be(0, "auth must accept a new login after leaving");
        (await LoginAsync(await NewConnectionAsync(), KEY)).Should().BeFalse();
    }

    [Fact]
    public async Task Sec12a_TokenReplayAfterLeavingGame_IsRefusedAsync()
    {
        await IssueTokenAsync(KEY);
        var first = await NewConnectionAsync();
        (await LoginAsync(first, KEY)).Should().BeTrue();
        var player = Substitute.For<IPlayerEntity>();
        player.Player.Returns(new PlayerData { Id = 1, AccountId = AccountId });
        first.Player = player;
        first.Phase = EPhase.GAME;

        await first.EndAsync(expected: false);

        (await _shared.ExistsAsync(AccountTokenKey)).Should().Be(0);
        (await LoginAsync(await NewConnectionAsync(), KEY)).Should().BeFalse();
    }

    /// <summary>
    /// S2-09 (ADR-002): each refused TokenLogin (here guessed keys) counts on the IP's login failures, which the auth
    /// reads; a valid key from that IP still enters, and counts nothing
    /// </summary>
    [Fact]
    public async Task RefusedTokenLogins_CountOnTheIpsLoginFailuresAsync()
    {
        var ipKey = LoginFailures.IpKey(IPAddress.Loopback);
        (await LoginAsync(await NewConnectionAsync(), 0x1234)).Should().BeFalse();
        (await LoginAsync(await NewConnectionAsync(), 0x5678)).Should().BeFalse();
        (await _shared.GetAsync<int>(ipKey)).Should().Be(2);

        await IssueTokenAsync(KEY);
        (await LoginAsync(await NewConnectionAsync(), KEY)).Should().BeTrue();
        (await _shared.GetAsync<int>(ipKey)).Should().Be(2);
    }

    // The key expires and auth issues it again for a new login between the old session's check and its delete:
    // deleting the new session's key let a third login in with the second still in the game (a dupe)
    [Fact]
    public async Task EndSession_KeyReissuedRightAfterTheCheck_KeepsTheNewSessionsKeyAsync()
    {
        await IssueTokenAsync(KEY);
        var first = await NewConnectionAsync();
        (await LoginAsync(first, KEY)).Should().BeTrue();
        await _shared.SetAsync(AccountTokenKey, NEW_KEY);
#pragma warning disable CA2012 // handed to NSubstitute, not awaited twice
        _sharedSpy.GetAsync<uint>(AccountTokenKey).Returns(ValueTask.FromResult(KEY)); // a GET just before the swap
#pragma warning restore CA2012

        await first.EndAsync(expected: false);

        (await _shared.GetAsync<uint>(AccountTokenKey)).Should().Be(NEW_KEY);
    }

    // Every core wiped all of account:* in the shared cache when it started: restarting one let the players online
    // on another log in a second time, two sessions saving over each other (a dupe)
    [Fact]
    public async Task CoreRestart_FreesOnlyItsOwnSessions_TheOtherCoresStayRefusedAsync()
    {
        var coreA = Core(13001);
        var coreB = Core(13002);
        var onA = Guid.NewGuid();
        var legacy = Guid.NewGuid();
        await IssueTokenAsync(KEY);
        (await LoginAsync(await NewConnectionAsync(core: coreB), KEY)).Should().BeTrue();
        await IssueTokenAsync(NEW_KEY, accountId: onA);
        (await LoginAsync(await NewConnectionAsync(core: coreA), NEW_KEY)).Should().BeTrue();
        await _shared.SetAsync($"account:token:{legacy}", 5u); // written before the owner existed

        await RestartAsync(coreA);

        (await _shared.ExistsAsync($"account:token:{onA}")).Should().Be(0, "core A frees the sessions it had");
        (await _shared.ExistsAsync(SessionManager.OwnerKey(onA))).Should().Be(0);
        (await _shared.ExistsAsync(AccountTokenKey)).Should().Be(1, "auth keeps answering ALREADY for core B's player");
        (await _shared.ExistsAsync(SessionManager.OwnerKey(AccountId))).Should().Be(1);
        (await _shared.ExistsAsync($"account:token:{legacy}")).Should().Be(1, "a key without an owner waits for its TTL");
    }

    // Review of #105 (1a): a warp's destination takes the session (same key) between the origin's read of the owner
    // and its delete. Freeing the account key then left the destination in the game without one: a second login.
    [Fact]
    public async Task CoreRestart_WarpDestinationTookTheSessionAfterTheRead_KeepsItAsync()
    {
        var coreA = Core(13001);
        var coreB = Core(13002);
        await IssueTokenAsync(KEY);
        var onA = await NewConnectionAsync(core: coreA);
        (await LoginAsync(onA, KEY)).Should().BeTrue();
        await _cache.ReissueSessionKeyForWarpAsync(onA);
        (await LoginAsync(await NewConnectionAsync(core: coreB), KEY)).Should().BeTrue();
        var staleOwner = SessionManager.Owner(coreA, KEY); // what A read just before
#pragma warning disable CA2012 // handed to NSubstitute, not awaited twice
        _sharedSpy.GetAsync<string>(SessionManager.OwnerKey(AccountId)).Returns(ValueTask.FromResult(staleOwner));
#pragma warning restore CA2012

        await RestartAsync(coreA, _sharedSpy);

        (await _shared.GetAsync<uint>(AccountTokenKey)).Should().Be(KEY, "the session is core B's now");
        (await _shared.GetAsync<string>(SessionManager.OwnerKey(AccountId))).Should()
            .Be(SessionManager.Owner(coreB, KEY));
    }

    // Review of #105 (1b): the destination connects after the origin restarted and freed the session. TokenLogin
    // took a missing account key as valid and entered without one: a second login.
    [Fact]
    public async Task WarpDestination_AfterTheOriginFreedTheSession_IsRefusedAsync()
    {
        var coreA = Core(13001);
        await IssueTokenAsync(KEY);
        var onA = await NewConnectionAsync(core: coreA);
        (await LoginAsync(onA, KEY)).Should().BeTrue();
        await _cache.ReissueSessionKeyForWarpAsync(onA);
        await RestartAsync(coreA);

        (await LoginAsync(await NewConnectionAsync(core: Core(13002)), KEY)).Should().BeFalse();
        (await _shared.ExistsAsync(SessionManager.OwnerKey(AccountId))).Should().Be(0);
    }

    // The same, with the origin freeing the session between the destination's check and its hold of the key
    [Fact]
    public async Task WarpDestination_SessionFreedAfterTheCheck_IsRefusedAndOwnsNothingAsync()
    {
        await IssueTokenAsync(KEY);
        await _shared.DelAsync(AccountTokenKey);
#pragma warning disable CA2012 // handed to NSubstitute, not awaited twice
        _sharedSpy.GetAsync<uint>(AccountTokenKey).Returns(ValueTask.FromResult(KEY)); // what the check read
#pragma warning restore CA2012

        (await LoginAsync(await NewConnectionAsync(core: Core(13002)), KEY)).Should().BeFalse();
        (await _shared.ExistsAsync(SessionManager.OwnerKey(AccountId))).Should().Be(0);
        (await _shared.ExistsAsync(AccountTokenKey)).Should().Be(0);
    }

    // Review of #105 (2): with an unspecified address (0.0.0.0, no Hosting:AdvertisedIpAddress) cores in different
    // containers on the same port share the id, and one freed the live sessions of the others
    [Fact]
    public async Task CoreRestart_UnspecifiedAddress_FreesNothingAsync()
    {
        await IssueTokenAsync(KEY);
        (await LoginAsync(await NewConnectionAsync(core: Core(13001, IPAddress.Any)), KEY)).Should().BeTrue();

        await RestartAsync(Core(13001, IPAddress.Any));

        (await _shared.ExistsAsync(AccountTokenKey)).Should().Be(1);
        (await _shared.ExistsAsync(SessionManager.OwnerKey(AccountId))).Should().Be(1);
    }

    [Fact]
    public async Task CoreRestart_AnotherLiveCoreWithTheSameId_FreesNothingAsync()
    {
        var coreA = Core(13001);
        await IssueTokenAsync(KEY);
        (await LoginAsync(await NewConnectionAsync(core: Core(13001)), KEY)).Should().BeTrue();
        await _shared.SetAsync(SessionManager.AliveKey(coreA), "another instance", SessionManager.AliveTtl);

        await RestartAsync(coreA);

        (await _shared.ExistsAsync(AccountTokenKey)).Should().Be(1, "the other core with this id keeps its player");
        (await _shared.ExistsAsync(SessionManager.OwnerKey(AccountId))).Should().Be(1);
    }

    [Fact]
    public async Task DropConnection_ClosesEveryConnectionOfTheAccountAsync()
    {
        Action<Guid>? drop = null;
        var subscriber = Substitute.For<IRedisSubscriber>();
        subscriber.Register("account:drop-connection", Arg.Do<Action<Guid>>(x => drop = x));
        _sharedSpy.Subscribe().Returns(subscriber);
        IGameConnection[] connections = [Connection(AccountId), Connection(AccountId), Connection(Guid.NewGuid())];
        var server = Substitute.For<IGameServer>();
        server.Connections.Returns([.. connections]);
        using var manager = new SessionManager(new ListLogger<SessionManager>(), _cache, server, Core(13001));
        await manager.LoadAsync(TestContext.Current.CancellationToken);

        drop!(AccountId);

        connections[0].Received(1).Close();
        connections[1].Received(1).Close();
        connections[2].DidNotReceiveWithAnyArgs().Close();

        static IGameConnection Connection(Guid accountId)
        {
            var connection = Substitute.For<IGameConnection>();
            connection.AccountId.Returns(accountId);
            return connection;
        }
    }

    /// <summary>
    /// S2-50: a core that lost the message of a sanction finds it at the check of the open sessions: the accounts with a
    /// suspension or ban in force are closed; if the auth server does not answer, nobody is closed and the next pass tries again
    /// </summary>
    [Fact]
    public async Task TheCheckOfTheOpenSessions_ClosesTheSanctioned_AndIfTheAuthServerIsDown_NobodyAsync()
    {
        var banned = Guid.NewGuid();
        IGameConnection[] connections = [Connection(AccountId), Connection(banned), Connection(banned)];
        var server = Substitute.For<IGameServer>();
        server.Connections.Returns([.. connections]);
        var sanctions = Substitute.For<ISanctionService>();
        await using var provider = new ServiceCollection()
            .AddScoped(_ => sanctions).BuildServiceProvider();
        using var manager = new SessionManager(new ListLogger<SessionManager>(), _cache, server, Core(13001),
            provider.GetRequiredService<IServiceScopeFactory>());
        sanctions.BlockedAmongAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<CancellationToken>())
            .Returns<IReadOnlyList<Guid>>(_ => throw new HttpRequestException("down"));

        await manager.RecheckAsync(TestContext.Current.CancellationToken);
        foreach (var connection in connections) connection.DidNotReceiveWithAnyArgs().Close();

        sanctions.BlockedAmongAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<CancellationToken>())
            .Returns<IReadOnlyList<Guid>>([banned]);
        await manager.RecheckAsync(TestContext.Current.CancellationToken);

        connections[0].DidNotReceiveWithAnyArgs().Close();
        connections[1].Received(1).Close();
        connections[2].Received(1).Close();
        static IGameConnection Connection(Guid accountId)
        {
            var connection = Substitute.For<IGameConnection>();
            connection.AccountId.Returns(accountId);
            return connection;
        }
    }

    private async Task RestartAsync(IServerBase core, IRedisStore? shared = null)
    {
        var cache = Substitute.For<ICacheManager>();
        cache.Shared.Returns(shared ?? _shared);
        cache.Server.Returns(_server);
        using var manager = new SessionManager(new ListLogger<SessionManager>(), cache, Substitute.For<IGameServer>(),
            core);
        await manager.LoadAsync(TestContext.Current.CancellationToken);
    }

    private static IServerBase Core(ushort port, IPAddress? address = null)
    {
        var core = Substitute.For<IServerBase>();
        core.AdvertisedIpAddress.Returns(address ?? IPAddress.Loopback);
        core.Port.Returns(port);
        return core;
    }

    [Fact]
    public async Task ConnectionAfterAWarp_OnlyAnswersPingsAsync()
    {
        // the session continues on the connection that reconnected
        var core = Substitute.For<IServerBase>();
        var connection = await NewConnectionAsync(core: core);
        connection.WarpPending = true;

        await connection.ReceiveAsync(new SelectCharacter { Slot = 0 });
        await connection.ReceiveAsync(new Pong());

        await core.Received(1).CallListenerAsync(connection, Arg.Any<Pong>());
        await core.ReceivedWithAnyArgs(1).CallListenerAsync(default!, default!);
    }

    [Fact]
    public async Task NormalLogin_LeaveAndComeBackWithNewKey_WorksAsync()
    {
        await IssueTokenAsync(KEY);
        var first = await NewConnectionAsync();
        (await LoginAsync(first, KEY)).Should().BeTrue();
        await first.EndAsync(expected: false);

        // LoginRequestHandler answers ALREADY while account:token exists
        (await _shared.ExistsAsync(AccountTokenKey)).Should().Be(0);
        await IssueTokenAsync(NEW_KEY);
        (await LoginAsync(await NewConnectionAsync(), NEW_KEY)).Should().BeTrue();
    }

    [Fact]
    public async Task Warp_ReconnectBeforeOldCloseRuns_EntersAsync()
    {
        await IssueTokenAsync(KEY);
        var first = await NewConnectionAsync();
        (await LoginAsync(first, KEY)).Should().BeTrue();

        // What PlayerEntity.Warp does before sending the Warp packet
        await _cache.ReissueSessionKeyForWarpAsync(first);

        // The original client reconnects with the same key at once; the old close has not run yet
        var afterWarp = await NewConnectionAsync();
        (await LoginAsync(afterWarp, KEY)).Should().BeTrue();
        (await LoginAsync(await NewConnectionAsync(), KEY)).Should().BeFalse("the reissued key is single use too");

        await first.EndAsync(expected: false);
        (await _shared.GetAsync<uint>(AccountTokenKey)).Should().Be(KEY, "the destination session is still live");
    }

    [Fact]
    public async Task Warp_KeyConsumedByDestination_IsNotValidAfterOldCloseAsync()
    {
        await IssueTokenAsync(KEY);
        var first = await NewConnectionAsync();
        (await LoginAsync(first, KEY)).Should().BeTrue();
        await _cache.ReissueSessionKeyForWarpAsync(first);
        var afterWarp = await NewConnectionAsync();
        (await LoginAsync(afterWarp, KEY)).Should().BeTrue();

        await first.EndAsync(expected: false);

        (await _server.ExistsAsync($"token:{KEY}")).Should().Be(0);
        (await LoginAsync(await NewConnectionAsync(), KEY)).Should().BeFalse();

        await afterWarp.EndAsync(expected: false);
        (await LoginAsync(await NewConnectionAsync(), KEY)).Should().BeFalse();
        (await _shared.ExistsAsync(AccountTokenKey)).Should().Be(0);
    }

    [Fact]
    public async Task SessionEnd_LeavesNewerKeyFromAuthAloneAsync()
    {
        await IssueTokenAsync(KEY);
        var first = await NewConnectionAsync();
        (await LoginAsync(first, KEY)).Should().BeTrue();

        // Second password login dropped this session and issued a new key before this close ran
        await IssueTokenAsync(NEW_KEY);
        await first.EndAsync(expected: false);

        (await _shared.GetAsync<uint>(AccountTokenKey)).Should().Be(NEW_KEY);
        (await LoginAsync(await NewConnectionAsync(), NEW_KEY)).Should().BeTrue();
    }

    [Fact]
    public async Task NoSessionKeyIsLeftWithoutTtlAsync()
    {
        await IssueTokenAsync(KEY);
        var first = await NewConnectionAsync();
        await LoginAsync(first, KEY);
        await _cache.ReissueSessionKeyForWarpAsync(first);
        var second = await NewConnectionAsync();
        await LoginAsync(second, KEY);
        await first.EndAsync(expected: false);
        await second.EndAsync(expected: false);

        foreach (var store in new[] { _serverSpy, _sharedSpy })
        {
            var calls = store.ReceivedCalls().Select(c => (c.GetMethodInfo().Name, Key: (string)c.GetArguments()[0]!))
                .ToArray();
            calls.Should().NotContain(c => c.Name == nameof(IRedisStore.PersistAsync));
            // a SetAsync with its TTL (three arguments) needs nothing more
            var setsWithoutTtl = store.ReceivedCalls()
                .Where(c => c.GetMethodInfo().Name == nameof(IRedisStore.SetAsync) && c.GetArguments().Length == 2)
                .Select(c => (string)c.GetArguments()[0]!);
            foreach (var key in setsWithoutTtl)
            {
                calls.Should().Contain(c => c.Key == key &&
                                            (c.Name == nameof(IRedisStore.ExpireAsync) ||
                                             c.Name == nameof(IRedisStore.DelAsync)),
                    $"{key} must get a TTL or be deleted");
            }
        }
    }

    [Fact]
    public async Task S121_TokenFromAnotherIp_IsRefusedAndNotBurnedAsync()
    {
        // Auth saw the client at 198.51.100.7; the TokenLogin comes from 127.0.0.1
        await IssueTokenAsync(KEY, ip: "198.51.100.7");

        (await LoginAsync(await NewConnectionAsync(), KEY)).Should().BeFalse();
        (await _server.ExistsAsync($"token:{KEY}")).Should().Be(1, "the owner can still use it");
    }

    [Fact]
    public async Task S121_IPv4MappedAddressOnDualStackListener_MatchesTheIPv4OfAuthAsync()
    {
        await IssueTokenAsync(KEY);
        // loopback only: listening on IPv6Any makes the Windows Firewall prompt on every new folder
        using var dualStack = new TcpListener(IPAddress.Loopback.MapToIPv6(), 0);
        dualStack.Server.DualMode = true;
        dualStack.Start();
        using var client = new TcpClient(AddressFamily.InterNetwork);
        var accept = dualStack.AcceptTcpClientAsync(TestContext.Current.CancellationToken);
        await client.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)dualStack.LocalEndpoint).Port,
            TestContext.Current.CancellationToken);
        var accepted = await accept;
        ((IPEndPoint)accepted.Client.RemoteEndPoint!).Address.IsIPv4MappedToIPv6.Should().BeTrue();
        var connection = new TestGameConnection(Substitute.For<IServerBase>(), accepted, _connectionLog,
            Substitute.For<IWorld>(), Substitute.For<IPacketReader>(), _cache, new EventSystem());
        _disposables.Add(connection);

        connection.RemoteIpAddress.Should().Be(IPAddress.Loopback);
        (await LoginAsync(connection, KEY)).Should().BeTrue();
    }

    [Fact]
    public async Task S121_WarpReissue_KeepsTheClientIpAsync()
    {
        await IssueTokenAsync(KEY);
        var first = await NewConnectionAsync();
        (await LoginAsync(first, KEY)).Should().BeTrue();

        await _cache.ReissueSessionKeyForWarpAsync(first);

        (await _server.GetAsync<Token>($"token:{KEY}")).Ip.Should().Be("127.0.0.1");
        (await LoginAsync(await NewConnectionAsync(), KEY)).Should().BeTrue();
    }

    [Fact]
    public async Task SessionKeyIsNeverLoggedAsync()
    {
        // Unknown key, already used key and a key that is not the account's current session
        await LoginAsync(await NewConnectionAsync(), KEY);
        await IssueTokenAsync(KEY);
        await LoginAsync(await NewConnectionAsync(), KEY);
        await LoginAsync(await NewConnectionAsync(), KEY);
        await _server.SetAsync($"token:{NEW_KEY}", new Token { Username = USERNAME, AccountId = AccountId, Ip = "127.0.0.1" });
        await LoginAsync(await NewConnectionAsync(), NEW_KEY);

        _handlerLog.Messages.Should().HaveCountGreaterThanOrEqualTo(3);
        foreach (var message in _handlerLog.Messages.Concat(_connectionLog.Messages))
        {
            message.Should().NotContain(KEY.ToString()).And.NotContain(NEW_KEY.ToString());
        }

        // The IN/OUT packet debug logs print only the type of these (PacketReader, Connection)
        new TokenLogin().Should().BeAssignableTo<ISensitivePacket>();
    }

    private async Task IssueTokenAsync(uint key, string ip = "127.0.0.1", Guid? accountId = null)
    {
        // Same keys and TTLs as LoginRequestHandler after a successful password check (the bots connect from loopback)
        var account = accountId ?? AccountId;
        await _server.SetAsync($"token:{key}", new Token { Username = USERNAME, AccountId = account, Ip = ip },
            ExpiresIn.ThirtySeconds);
        await _shared.SetAsync($"account:token:{account}", key, ExpiresIn.ThirtySeconds);
    }

    [Fact]
    public async Task S1_34_OpenedAndClosedConnections_LeaveNoPendingEventsAsync()
    {
        // The ping scheduled when the handshake finishes was never cancelled: every closed connection kept a
        // 5 s event alive forever, queueing pings on a dead connection
        var before = _events.Count;
        for (var i = 0; i < 5; i++)
        {
            var connection = await NewConnectionAsync();
            connection.FinishHandshake();
            connection.Close(false);
        }

        _events.Count.Should().Be(before);
    }

    [Fact]
    public async Task S1_34_HandshakeFinishingAfterClose_SchedulesNoPingAsync()
    {
        // the connection can close on another thread just as the handshake finishes
        var before = _events.Count;
        var connection = await NewConnectionAsync();
        connection.Close(false);
        connection.FinishHandshake();

        _events.Count.Should().Be(before);
    }

    private async Task<bool> LoginAsync(TestGameConnection connection, uint key)
    {
        await _handler.ExecuteAsync(new GamePacketContext<TokenLogin>
        {
            Packet = new TokenLogin { Username = USERNAME, Key = key }, Connection = connection
        }, TestContext.Current.CancellationToken);
        return connection.SessionKey == key;
    }

    private async Task<TestGameConnection> NewConnectionAsync(IWorld? world = null, IServerBase? core = null)
    {
        var client = new TcpClient();
        _disposables.Add(client);
        var accept = _listener.AcceptTcpClientAsync(TestContext.Current.CancellationToken);
        await client.ConnectAsync((IPEndPoint)_listener.LocalEndpoint, TestContext.Current.CancellationToken);
        var connection = new TestGameConnection(core ?? Substitute.For<IServerBase>(), await accept, _connectionLog,
            world ?? Substitute.For<IWorld>(), Substitute.For<IPacketReader>(), _cache, _events);
        _disposables.Add(connection);
        return connection;
    }

#pragma warning disable CA2012 // ValueTask results are returned to the caller, not stored
    private static IRedisStore Spy(InMemoryRedisStore real)
    {
        var spy = Substitute.For<IRedisStore>();
        spy.ExistsAsync(Arg.Any<string>()).Returns(c => real.ExistsAsync(c.Arg<string>()));
        spy.GetAsync<Token>(Arg.Any<string>()).Returns(c => real.GetAsync<Token>(c.Arg<string>()));
        spy.GetAsync<uint>(Arg.Any<string>()).Returns(c => real.GetAsync<uint>(c.Arg<string>()));
        spy.GetAsync<string>(Arg.Any<string>()).Returns(c => real.GetAsync<string>(c.Arg<string>()));
        spy.GetAsync<int>(Arg.Any<string>()).Returns(c => real.GetAsync<int>(c.Arg<string>()));
        spy.IncrAsync(Arg.Any<string>(), Arg.Any<TimeSpan>())
            .Returns(c => real.IncrAsync(c.ArgAt<string>(0), c.ArgAt<TimeSpan>(1)));
        spy.KeysAsync(Arg.Any<string>()).Returns(c => real.KeysAsync(c.Arg<string>()));
        spy.SetAsync(Arg.Any<string>(), Arg.Any<object>())
            .Returns(c => real.SetAsync(c.ArgAt<string>(0), c.ArgAt<object>(1)));
        spy.SetAsync(Arg.Any<string>(), Arg.Any<object>(), Arg.Any<TimeSpan>())
            .Returns(c => real.SetAsync(c.ArgAt<string>(0), c.ArgAt<object>(1), c.ArgAt<TimeSpan>(2)));
        spy.ExpireAsync(Arg.Any<string>(), Arg.Any<TimeSpan>())
            .Returns(c => real.ExpireAsync(c.ArgAt<string>(0), c.ArgAt<TimeSpan>(1)));
        spy.DelAsync(Arg.Any<string>()).Returns(c => real.DelAsync(c.Arg<string>()));
        spy.ExpireIfEqualsAsync(Arg.Any<string>(), Arg.Any<object>(), Arg.Any<TimeSpan>())
            .Returns(c => real.ExpireIfEqualsAsync(c.ArgAt<string>(0), c.ArgAt<object>(1), c.ArgAt<TimeSpan>(2)));
        spy.DelIfEqualsAsync(Arg.Any<string>(), Arg.Any<object>())
            .Returns(c => real.DelIfEqualsAsync(c.ArgAt<string>(0), c.ArgAt<object>(1)));
        spy.DelIfEqualsAsync(Arg.Any<string>(), Arg.Any<object>(), Arg.Any<string>(), Arg.Any<object>())
            .Returns(c => real.DelIfEqualsAsync(c.ArgAt<string>(0), c.ArgAt<object>(1), c.ArgAt<string>(2),
                c.ArgAt<object>(3)));
        spy.PersistAsync(Arg.Any<string>()).Returns(c => real.PersistAsync(c.Arg<string>()));
        spy.DelAllAsync(Arg.Any<string>()).Returns(c => real.DelAllAsync(c.Arg<string>()));
        return spy;
    }
#pragma warning restore CA2012

    internal sealed class TestGameConnection(
        IServerBase server,
        TcpClient client,
        ILogger<GameConnection> logger,
        IWorld world,
        IPacketReader packetReader,
        ICacheManager cacheManager,
        EventSystem events,
        IServiceProvider? services = null)
        : GameConnection(server, client, logger, world, packetReader, cacheManager, events, DefaultHosting(), services)
    {
        internal static IOptionsMonitor<HostingOptions> DefaultHosting()
        {
            var hosting = Substitute.For<IOptionsMonitor<HostingOptions>>();
            hosting.Get(Arg.Any<string?>()).Returns(new HostingOptions());
            return hosting;
        }

        public Task EndAsync(bool expected) => OnCloseAsync(expected);
        public Task ReceiveAsync(IPacketSerializable packet) => OnReceiveAsync(packet);
        public void FinishHandshake() => OnHandshakeFinished();
    }
}

internal sealed class ListLogger<T> : ILogger<T>
{
    public ConcurrentQueue<string> Messages { get; } = new();

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        Messages.Enqueue(formatter(state, exception));
    }
}
