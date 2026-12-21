using System.Net;
using System.Security.Cryptography;
using BenchmarkDotNet.Attributes;
using Microsoft.Extensions.Logging.Abstractions;
using QuantumCore;
using QuantumCore.Core.Networking;
using QuantumCore.Networking.Cipher;

namespace Game.Benchmarks.Benchmarks;

/// <summary>
/// ADR-005, S2-27: what the negotiated cipher costs with it ON. <see cref="Seal"/> and <see cref="Open"/> by the size of what
/// goes in a record: a movement (24 bytes), a chat line (128) and the tick of 50 players moving (50 movements). The
/// handshake: the server's part and both parts. The records are made for the benchmark and nothing is sent: it is the
/// cipher, not the socket.
/// </summary>
[MemoryDiagnoser]
[SimpleJob(launchCount: 1, warmupCount: 3, iterationCount: 10)]
#pragma warning disable CA1001, CA2000 // disposed in the clean-up
public class CipherBenchmark
{
    private static readonly IPAddress Address = IPAddress.Loopback;

    [Params(24, 128, 1200)] public int Size;

    private CipherSession _seals = null!; // the server's side
    private CipherSession _opens = null!; // the client's
    private byte[] _plain = [];
    private byte[] _record = [];
    private byte[] _out = [];
    private string _dir = "";
    private ECDsa _key = null!;
    private CipherNegotiator _negotiator = null!;

    [GlobalSetup]
    public void Setup()
    {
        // two sessions that talk to each other: the keys of an agreement made here
        var client = CipherKeyAgreement.CreateEphemeral();
        var server = CipherKeyAgreement.CreateEphemeral();
        var clientPoint = CipherKeyAgreement.ExportPoint(client);
        var serverPoint = CipherKeyAgreement.ExportPoint(server);
        var transcript = new byte[32];
        if (!CipherSession.TryCreate(server, clientPoint, transcript, CipherRole.Server, out var s) ||
            !CipherSession.TryCreate(client, serverPoint, transcript, CipherRole.Client, out var c))
            throw new InvalidOperationException("cannot make the sessions");
        _seals = s!;
        _opens = c!;
        _plain = new byte[Size];
        _record = new byte[Size + CipherConstants.RecordOverhead];
        _out = new byte[Size];

        _dir = Directory.CreateTempSubdirectory("qc-bench-").FullName;
        _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var path = Path.Combine(_dir, "key.pem");
        File.WriteAllText(path, _key.ExportPkcs8PrivateKeyPem());
        var hosting = new HostingOptions
        {
            Cipher = new CipherOptions
            {
                Mode = CipherPolicy.Optional, Realm = "bench", KeyFile = path, PerIpBurst = int.MaxValue / 2,
                PerIpPerSecond = 1e9, GlobalBurst = int.MaxValue / 2, GlobalPerSecond = 1e9, MaxConcurrentHandshakes = 8,
            },
        };
        _negotiator = CipherNegotiator.Create(hosting, HostingOptions.MODE_GAME, NullLogger.Instance)!;
    }

    [Benchmark]
    public int Seal()
    {
        _seals.TrySeal(_plain, _record, out var n);
        return n;
    }

    /// <summary>A record opens once (its counter), so it is sealed and opened in the same call: the cost of opening is this
    /// minus <see cref="Seal"/></summary>
    [Benchmark]
    public int SealAndOpen()
    {
        _seals.TrySeal(_plain, _record, out var n);
        _opens.TryOpen(_record.AsSpan(0, n), _out, out var length);
        return length;
    }

    [Benchmark]
    public async Task<bool> ServerHandshakeAsync()
    {
        var local = CipherKeyAgreement.CreateEphemeral();
        var hello = new CipherHello { Point = CipherKeyAgreement.ExportPoint(local) };
        local.Dispose();
        var result = await _negotiator.NegotiateAsync(hello, Address, CancellationToken.None);
        result?.Session.Dispose();
        return result is not null;
    }

    /// <summary>Both sides: the client makes the hello, the server answers, the client checks the signature and derives</summary>
    [Benchmark]
    public async Task<bool> FullHandshakeAsync()
    {
        var local = CipherKeyAgreement.CreateEphemeral();
        var hello = new CipherHello { Point = CipherKeyAgreement.ExportPoint(local) };
        var result = await _negotiator.NegotiateAsync(hello, Address, CancellationToken.None);
        if (result is not var (accept, server))
        {
            local.Dispose();
            return false;
        }

        server.Dispose();
        var transcript = CipherSigning.Transcript(CipherService.Game, "bench", CipherServerMode.Optional,
            CipherSigning.Wire(hello), CipherSigning.AcceptSignedBytes(accept));
        if (!CipherSigning.Verify(_key, transcript, accept.Signature))
        {
            local.Dispose();
            return false;
        }

        var ok = CipherSession.TryCreate(local, accept.Point, transcript, CipherRole.Client, out var client);
        client?.Dispose();
        return ok;
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _seals.Dispose();
        _opens.Dispose();
        _negotiator.Dispose();
        _key.Dispose();
        Directory.Delete(_dir, true);
    }
}
