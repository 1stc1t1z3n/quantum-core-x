#pragma warning disable CA2000, CA1832, CA2022 // tests: the sessions and streams live for the test
using System.Buffers;
using System.Security.Cryptography;
using AwesomeAssertions;
using QuantumCore.Networking.Cipher;
using Xunit;

namespace Core.Tests;

/// <summary>ADR-005, PR 2: the stream that wraps the socket and turns the cipher on</summary>
public class CipherStreamTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static (CipherSession Server, CipherSession Client) Pair()
    {
        using var s = CipherKeyAgreement.CreateEphemeral();
        var a = CipherKeyAgreement.CreateEphemeral();
        var b = CipherKeyAgreement.CreateEphemeral();
        var pa = CipherKeyAgreement.ExportPoint(a);
        var pb = CipherKeyAgreement.ExportPoint(b);
        var t = SHA256.HashData("t"u8);
        CipherSession.TryCreate(a, pb, t, CipherRole.Client, out var client).Should().BeTrue();
        CipherSession.TryCreate(b, pa, t, CipherRole.Server, out var server).Should().BeTrue();
        return (server!, client!);
    }

    /// <summary>The bytes the server writes: what a connection writes in plain, the empty record, and records</summary>
    private static byte[] Seal(CipherSession session, params byte[][] plains)
    {
        var all = new List<byte>();
        foreach (var plain in plains)
        {
            var record = new byte[plain.Length + CipherConstants.RecordOverhead];
            session.TrySeal(plain, record, out _).Should().BeTrue();
            all.AddRange(record);
        }

        return [.. all];
    }

    private sealed class Recording : MemoryStream
    {
        public readonly List<int> Reads = [];
        public readonly List<int> Writes = [];

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var n = await base.ReadAsync(buffer, cancellationToken);
            Reads.Add(n);
            return n;
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Writes.Add(buffer.Length);
            return base.WriteAsync(buffer, cancellationToken);
        }
    }

    [Fact]
    public async Task BeforeTheCipher_ItIsTheSocket_AndTheClientTakesOneByteAtATimeAsync()
    {
        var plain = new CipherStream(new MemoryStream([1, 2, 3, 4]));
        var buffer = new byte[16];
        (await plain.ReadAsync(buffer, Ct)).Should().Be(4);
        var client = new CipherStream(new MemoryStream([1, 2, 3, 4]), oneByteReads: true);
        (await client.ReadAsync(buffer, Ct)).Should().Be(1);
    }

    [Fact]
    public async Task TheAcceptAndTheFirstRecordInOneRead_ItNeverTakesBytesPastTheAcceptAsync()
    {
        var (server, client) = Pair();
        var accept = Enumerable.Range(0, CipherConstants.AcceptSize).Select(i => (byte)i).ToArray();
        byte[] wire = [.. accept, .. Seal(server, [], [7, 8, 9])]; // accept, empty record, a record
        var stream = new CipherStream(new MemoryStream(wire), oneByteReads: true);
        var buffer = new byte[4096];
        var got = new List<byte>();
        while (got.Count < accept.Length)
        {
            var n = await stream.ReadAsync(buffer, Ct);
            n.Should().Be(1);
            got.Add(buffer[0]);
        }

        got.Should().Equal(accept);
        stream.EnableReading(client);
        stream.EnableWriting();
        (await stream.ReadAsync(buffer, Ct)).Should().Be(3); // the empty one confirmed the keys, the next had the bytes
        buffer[..3].Should().Equal(7, 8, 9);
        stream.KeysConfirmed.IsCompletedSuccessfully.Should().BeTrue();
    }

    [Fact]
    public async Task Writes_AreRecords_OneWritePerBatch_SplitAtTheLimitAsync()
    {
        var (server, client) = Pair();
        var wire = new Recording();
        var stream = new CipherStream(wire);
        stream.EnableReading(server);
        stream.EnableWriting();
        var batch = RandomNumberGenerator.GetBytes(4096 * 2 + 10);

        await stream.WriteAsync(batch, Ct);

        wire.Writes.Should().Equal(batch.Length + 3 * CipherConstants.RecordOverhead); // one socket write, three records
        var opened = new List<byte>();
        var bytes = wire.ToArray();
        var at = 0;
        var plain = new byte[4096];
        while (at < bytes.Length)
        {
            CipherSession.TryReadLength(bytes.AsSpan(at), true, out var length).Should().BeTrue();
            var total = length + CipherConstants.RecordOverhead;
            client.TryOpen(bytes.AsSpan(at, total), plain, out var n).Should().BeTrue();
            opened.AddRange(plain[..n]);
            at += total;
        }

        opened.Should().Equal(batch);
    }

    [Fact]
    public async Task TheAcceptAndTheEmptyRecord_LeaveInOneWriteAsync()
    {
        var (server, client) = Pair();
        var wire = new Recording();
        var stream = new CipherStream(wire);
        stream.EnableReading(server);

        await stream.WriteAndEnableAsync(new byte[] { 1, 2, 3 }, Ct);
        await stream.WriteAsync(new byte[] { 9 }, Ct);

        wire.Writes.Should().Equal(3 + CipherConstants.RecordOverhead, 1 + CipherConstants.RecordOverhead);
        var bytes = wire.ToArray();
        bytes[..3].Should().Equal(1, 2, 3);
        client.TryOpen(bytes.AsSpan(3, CipherConstants.RecordOverhead), new byte[1], out var n).Should().BeTrue();
        n.Should().Be(0);
    }

    [Theory]
    [InlineData("altered")]
    [InlineData("repeated")]
    [InlineData("cut")]
    [InlineData("zero")]
    [InlineData("too long")]
    public async Task ARecordThatIsNotValid_EndsTheConnection_OnceTold_AndNothingFollowsAsync(string case_)
    {
        var (server, client) = Pair();
        var good = Seal(server, [1, 2, 3]);
        var next = Seal(server, [4]);
        var wire = case_ switch
        {
            "altered" => [.. good[..^1], (byte)(good[^1] ^ 1), .. next],
            "repeated" => [.. good, .. good],
            "cut" => good[..^4],
            "zero" => [0, 0], // an empty record to a server's reader
            _ => [0x01, 0x10, 0, 0, 0], // 4097
        };
        var refused = 0;
        var stream = new CipherStream(new MemoryStream(wire), onRefused: () => refused++);
        stream.EnableReading(case_ == "zero" ? server : client);
        var buffer = new byte[64];
        var read = async () =>
        {
            for (var i = 0; i < 3; i++) await stream.ReadAsync(buffer, Ct);
        };

        await read.Should().ThrowAsync<IOException>();
        if (case_ != "cut") refused.Should().Be(1);
    }

    [Fact]
    public async Task ACleanEndBetweenRecords_IsTheEndOfTheStreamAsync()
    {
        var (server, client) = Pair();
        var stream = new CipherStream(new MemoryStream(Seal(server, [1])));
        stream.EnableReading(client);
        var buffer = new byte[8];
        (await stream.ReadAsync(buffer, Ct)).Should().Be(1);
        (await stream.ReadAsync(buffer, Ct)).Should().Be(0);
    }

    [Fact]
    public void CanRead_FollowsTheSocket_AndTheBuffersGoBackClean()
    {
        var (_, client) = Pair();
        var inner = new MemoryStream();
        var stream = new CipherStream(inner);
        stream.CanRead.Should().BeTrue();
        stream.EnableReading(client);
        stream.Dispose();
        stream.CanRead.Should().BeFalse();
        var raw = ArrayPool<byte>.Shared.Rent(CipherConstants.MaxRecordPlaintext + CipherConstants.RecordOverhead);
        raw.Should().OnlyContain(b => b == 0);
        ArrayPool<byte>.Shared.Return(raw);
        var seal = () => client.TrySeal([1], new byte[32], out _);
        seal.Should().Throw<ObjectDisposedException>("the session is disposed with the stream");
    }

    [Fact]
    public async Task AReadAfterTheDispose_DoesNotKeepTheKeys_WhenAnotherWasRunningAsync()
    {
        var (_, client) = Pair();
        var pipe = new System.IO.Pipelines.Pipe();
        var stream = new CipherStream(pipe.Reader.AsStream(leaveOpen: true));
        stream.EnableReading(client);
        var running = stream.ReadAsync(new byte[1], Ct).AsTask();
        await stream.DisposeAsync();
        var late = async () => await stream.ReadAsync(new byte[1], Ct);
        await late.Should().ThrowAsync<ObjectDisposedException>();

        await pipe.Writer.CompleteAsync();
        await Task.WhenAny(running); // how it ends does not matter here

        var seal = () => client.TrySeal([1], new byte[32], out _);
        seal.Should().Throw<ObjectDisposedException>("the last one that was running released the session");
    }
}
