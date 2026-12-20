using System.Net;
using System.Net.Sockets;
using AwesomeAssertions;
using QuantumCore.API.Game.Types;
using QuantumCore.API.Packets;
using QuantumCore.Core.Packets;
using QuantumCore.HeadlessClient;
using Xunit;

namespace HeadlessClient.Tests;

/// <summary>
/// The bot against a fake game server on loopback: the test plays the server and checks the raw bytes.
/// </summary>
public sealed class PacketConnectionTests : IAsyncLifetime
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly List<(bool Sent, object Packet)> _log = [];
    private PacketConnection _bot = null!;
    private TcpClient _serverSide = null!;
    private NetworkStream _server = null!;

    public async ValueTask InitializeAsync()
    {
        _listener.Start();
        var accept = _listener.AcceptTcpClientAsync();
        _bot = await PacketConnection.ConnectAsync("game", (IPEndPoint)_listener.LocalEndpoint,
            QuantumCore.HeadlessClient.HeadlessClient.GetPacketReader(QuantumCore.HeadlessClient.HeadlessClient.MODE_GAME),
            (_, sent, packet) =>
            {
                lock (_log) _log.Add((sent, packet));
            }, Timeout);
        _serverSide = await accept;
        _server = _serverSide.GetStream();
    }

    public async ValueTask DisposeAsync()
    {
        await _bot.DisposeAsync();
        await _server.DisposeAsync();
        _serverSide.Dispose();
        _listener.Stop();
        _listener.Dispose();
    }

    [Fact]
    public async Task Handshake_IsAnsweredWithServerTimePlusDeltaAsync()
    {
        await ServerSendsAsync(new GcHandshake(0xDEADBEEF, 1000, 7));

        var answer = GcHandshake.Deserialize<GcHandshake>(await ServerReadsAsync(13), 1);

        answer.Should().Be(new GcHandshake(0xDEADBEEF, 1007, 7));
    }

    [Fact]
    public async Task Ping_IsAnsweredOnce_NotTheAckRightAfterThePongAsync()
    {
        // Ping has Sequence = true on our server: header + sequence byte
        await _server.WriteAsync(new byte[] { 0x2C, 0x00, 0x2C, 0x00 }, TestContext.Current.CancellationToken);

        (await ServerReadsAsync(1)).Should().Equal(0xFE);
        await WaitUntilAsync(() => _log.Count(x => x.Packet is Ping) == 2);
        await Task.Delay(100, TestContext.Current.CancellationToken); // time for a wrong second Pong to go out
        await _bot.SendAsync(new EnterGame(), TestContext.Current.CancellationToken);
        // the next bytes are the EnterGame, so no second Pong was sent
        (await ServerReadsAsync(2)).Should().Equal(0x0A, 0x00);
    }

    [Fact]
    public async Task ClientPackets_CarryTheSequenceByteAsync()
    {
        await _bot.SendAsync(new SelectCharacter { Slot = 2 }, TestContext.Current.CancellationToken);

        (await ServerReadsAsync(3)).Should().Equal(0x06, 0x02, 0x00);
    }

    [Fact]
    public async Task Framing_PacketsSplitAndJoinedAcrossWrites_AreAllReadAsync()
    {
        var empire = Serialize(new Empire { EmpireId = EEmpire.JINNO });
        var phase = Serialize(new GcPhase { Phase = EPhase.SELECT });
        // the Empire and half of the GcPhase in one write, the rest in another
        await _server.WriteAsync(empire.Concat(phase[..1]).ToArray(), TestContext.Current.CancellationToken);
        await _server.FlushAsync(TestContext.Current.CancellationToken);
        await Task.Delay(50, TestContext.Current.CancellationToken);
        await _server.WriteAsync(phase.AsMemory(1), TestContext.Current.CancellationToken);

        // waiting in the opposite order of arrival still finds both
        (await _bot.WaitForAsync<GcPhase>(null, Timeout, TestContext.Current.CancellationToken)).Phase
            .Should().Be(EPhase.SELECT);
        (await _bot.WaitForAsync<Empire>(null, Timeout, TestContext.Current.CancellationToken)).EmpireId
            .Should().Be(EEmpire.JINNO);
    }

    [Fact]
    public async Task TryTake_TakesOnlyAMatchOnceAndNeverWaitsAsync()
    {
        _bot.TryTake<Empire>(null, out _).Should().BeFalse("nothing came in yet");
        await ServerSendsAsync(new Empire { EmpireId = EEmpire.JINNO });
        await ServerSendsAsync(new Empire { EmpireId = EEmpire.CHUNJO });
        await _bot.WaitForAsync<Empire>(e => e.EmpireId == EEmpire.CHUNJO, Timeout,
            TestContext.Current.CancellationToken);

        _bot.TryTake<Empire>(e => e.EmpireId == EEmpire.CHUNJO, out _).Should().BeFalse("WaitFor already took it");
        _bot.TryTake<Empire>(null, out var first).Should().BeTrue();
        first!.EmpireId.Should().Be(EEmpire.JINNO);
        _bot.TryTake<Empire>(null, out _).Should().BeFalse("each packet is taken once");
    }

    [Fact]
    public async Task WaitFor_FailsAtOnceWhenTheServerClosesAsync()
    {
        var wait = _bot.WaitForAsync<Characters>(null, TimeSpan.FromSeconds(30),
            TestContext.Current.CancellationToken);
        _serverSide.Close();

        var act = () => wait.WaitAsync(Timeout, TestContext.Current.CancellationToken);
        await act.Should().ThrowAsync<IOException>();
    }

    private static byte[] Serialize<T>(T packet) where T : QuantumCore.Networking.IPacketSerializable
    {
        var bytes = new byte[packet.GetSize()];
        packet.Serialize(bytes);
        return bytes;
    }

    private async Task ServerSendsAsync<T>(T packet) where T : QuantumCore.Networking.IPacketSerializable
    {
        await _server.WriteAsync(Serialize(packet), TestContext.Current.CancellationToken);
    }

    private async Task<byte[]> ServerReadsAsync(int count)
    {
        var bytes = new byte[count];
        await _server.ReadExactlyAsync(bytes, TestContext.Current.CancellationToken).AsTask().WaitAsync(Timeout);
        return bytes;
    }

    private async Task WaitUntilAsync(Func<bool> condition)
    {
        var until = DateTime.UtcNow + Timeout;
        while (true)
        {
            lock (_log)
            {
                if (condition()) return;
            }

            if (DateTime.UtcNow > until) throw new TimeoutException();
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }
}
