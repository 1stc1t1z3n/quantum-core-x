#pragma warning disable CA2000, CA1832 // tests: the sessions and keys live for the test, and the slices are of small arrays
using System.Security.Cryptography;
using AwesomeAssertions;
using QuantumCore.Networking;
using QuantumCore.Networking.Cipher;
using Xunit;

namespace Core.Tests;

/// <summary>ADR-005 PR 1: the primitives of the negotiated cipher, against known vectors and exact bytes (the expected
/// values were computed apart, with another implementation) and the cases that close a connection.</summary>
public class CipherTests
{
    private static byte[] H(string hex) => Convert.FromHexString(hex);

    // RFC 5903, 8.1 (256-bit random ECP group): the initiator's private key i and the responder's r, and the shared secret
    private const string I = "C88F01F510D9AC3F70A292DAA2316DE544E9AAB8AFE84049C62A9C57862D1433";
    private const string R = "C6EF9C5D78AE012A011164ACB397CE2088685D8F06BF9BE0B283AB46476BEE53";
    private const string GI = "04dad0b65394221cf9b051e1feca5787d098dfe637fc90b9ef945d0c37725811805271a0461cdb8252d61f1c456fa3e59ab1f45b33accf5f58389e0577b8990bb3";
    private const string GR = "04d12dfb5289c8d4f81208b70270398c342296970a0bccb74c736fc7554494bf6356fbf3ca366cc23e8157854c13c58d6aac23f046ada30f8353e74f33039872ab";
    private const string Shared = "d6840f6b42f6edafd13116e0e12565202fef8e9ece7dce03812464d04b9442de";

    private static ECDiffieHellman Key(string d, string point) => ECDiffieHellman.Create(new ECParameters
    {
        Curve = ECCurve.NamedCurves.nistP256, D = H(d),
        Q = new ECPoint { X = H(point)[1..33], Y = H(point)[33..] },
    });

    private static byte[] Hello(byte flags = 1) => [0xF6, 1, flags, .. H(GI)];
    private static byte[] AcceptSigned() => [0xF7, 1, .. Enumerable.Repeat((byte)0x11, 8), .. H(GR)];

    private static byte[] T(CipherService s = CipherService.Game, string realm = "realm-1", CipherServerMode m = CipherServerMode.Required)
        => CipherSigning.Transcript(s, realm, m, Hello(), AcceptSigned());

    private static (CipherSession Server, CipherSession Client) Pair(byte[]? t = null, ulong max = CipherConstants.MaxRecords,
        ulong? clientMax = null)
    {
        t ??= T();
        CipherSession.TryCreate(Key(R, GR), H(GI), t, CipherRole.Server, out var server, max).Should().BeTrue();
        CipherSession.TryCreate(Key(I, GI), H(GR), t, CipherRole.Client, out var client, clientMax ?? max).Should().BeTrue();
        return (server!, client!);
    }

    private static byte[] Seal(CipherSession s, byte[] plain)
    {
        var buffer = new byte[plain.Length + CipherConstants.RecordOverhead];
        s.TrySeal(plain, buffer, out var n).Should().BeTrue();
        return buffer[..n];
    }

    // --- known vectors

    [Fact]
    public void Hkdf_Rfc5869_TestCase1()
    {
        var okm = HKDF.DeriveKey(HashAlgorithmName.SHA256, H("0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b"), 42,
            H("000102030405060708090a0b0c"), H("f0f1f2f3f4f5f6f7f8f9"));
        okm.Should().Equal(H("3cb25f25faacd57a90434f64d0362f2a2d2d0a90cf1a5a4c5db02d56ecc4c5bf34007208d5b887185865"));
    }

    [Fact]
    public void AesGcm_NistTestCase16()
    {
        // Test case 16 of the GCM specification: AES-256, 60 bytes of plaintext, 20 of AAD
        using var gcm = new AesGcm(H("feffe9928665731c6d6a8f9467308308feffe9928665731c6d6a8f9467308308"), 16);
        var plain = H("d9313225f88406e5a55909c5aff5269a86a7a9531534f7da2e4c303d8a318a721c3c0c95956809532fcf0e2449a6b525b16aedf5aa0de657ba637b39");
        var cipher = new byte[plain.Length];
        var tag = new byte[16];
        gcm.Encrypt(H("cafebabefacedbaddecaf888"), plain, cipher, tag, H("feedfacedeadbeeffeedfacedeadbeefabaddad2"));
        cipher.Should().Equal(H("522dc1f099567d07f47f37a32a84427d643a8cdcbfe5c0c97598a2bd2555d1aa8cb08e48590dbb3da7b08b1056828838c5f61e6393ba7a0abcc9f662"));
        tag.Should().Equal(H("76fc6ece0f4e1768cddf8853bb2d551b"));
    }

    [Fact]
    public void Ecdh_Rfc5903_SharedSecret_AndOurPointExport()
    {
        using var i = Key(I, GI);
        using var r = Key(R, GR);
        i.DeriveRawSecretAgreement(r.PublicKey).Should().Equal(H(Shared));
        r.DeriveRawSecretAgreement(i.PublicKey).Should().Equal(H(Shared));
        CipherKeyAgreement.ExportPoint(i).Should().Equal(H(GI));
    }

    // --- exact bytes

    [Fact]
    public void Transcript_IsTheExactHash_AndBindsServiceRealmAndMode()
    {
        T().Should().Equal(H("4f6d8bad63a9cd3c917b048f26d33025d8e4ed98558bb9638bca474ff4868841"));
        T(CipherService.Auth).Should().Equal(H("4d59e29d3632e07f23f84ba344419c3e5a4a7b445fbe17bbe3f1eae4fe41b4fc"));
        T(realm: "realm-2").Should().Equal(H("bd9e560954a3d54a35e415f591b722ba34b84ef22123d3da81d8c03aa5ba4d42"));
        T(m: CipherServerMode.Optional).Should().Equal(H("2b1ad7d0de8cd9a32c1beb671d84757e5bad5d70ff695bada0cdb4e1b829b5cc"));
    }

    [Fact]
    public void Records_AreTheExactBytes_BothWays()
    {
        var (server, client) = Pair();
        var plain = new byte[] { 1, 2, 3, 4, 5 };
        // counter 0: the empty record that confirms the keys; then two records
        var empty = new byte[CipherConstants.RecordOverhead];
        server.TrySeal([], empty, out _).Should().BeTrue();
        empty.Should().Equal(H("000017f6fe334e94ad602af1a8bde29750aa"));
        Seal(server, plain).Should().Equal(H("0500c353a630cd9853a074d77eff8e0badb913c590afd3"));
        Seal(server, plain).Should().Equal(H("05009e399b2cb7b67c3aa4ef571a7540bcdcba2d1aa20c"));
        Seal(client, plain).Should().Equal(H("0500b9d030f0d2be10d2b171196cc74e5316f1d62ece76"));
    }

    [Fact]
    public void Packets_AreTheExactBytes()
    {
        var hello = new CipherHello { Flags = 1, Point = H(GI) };
        CipherSigning.Wire(hello).Should().Equal(Hello()).And.HaveCount(CipherConstants.HelloSize);
        var accept = new CipherAccept { Fingerprint = [0x11, 0x11, 0x11, 0x11, 0x11, 0x11, 0x11, 0x11], Point = H(GR),
            Signature = new byte[64] };
        CipherSigning.AcceptSignedBytes(accept).Should().Equal(AcceptSigned());
        CipherSigning.Wire(accept).Should().HaveCount(CipherConstants.AcceptSize);
        CipherHello.Header.Should().Be(0xF6);
        CipherAccept.Header.Should().Be(0xF7);
    }

    [Fact]
    public async Task Packets_ReadBack()
    {
        var read = (CipherHello)await CipherHello.DeserializeFromStreamAsync(new MemoryStream(Hello()[1..]));
        read.Version.Should().Be(1);
        read.Flags.Should().Be(1);
        read.Point.Should().Equal(H(GI));
    }

    // --- signature

    [Fact]
    public void Signature_FromAnotherImplementation_Verifies_AndOnlyForThisTranscript()
    {
        using var key = ECDsa.Create();
        key.ImportSubjectPublicKeyInfo(H("3059301306072a8648ce3d020106082a8648ce3d03010703420004d8cd12ea5c67f2f8a00c1124893edcfa6754c4d6cede6be13bdf2295c810a97fa5a89d2d2a360c0ca9a4d6c7c9ed4b28d3e199d6627f2e696d689c310a5b0f48"), out _);
        var sig = H("10ac0ef134190c3b3e5db72ef0039e0d6cbf0731362d67319c13adc0f3fd52bd7e3f85b5c9665f47c8f24c475a46f1a47c176f5a8177fda21e8472d6476708d4");
        CipherSigning.Verify(key, T(), sig).Should().BeTrue();
        CipherSigning.KeyFingerprint(key).Should().Equal(H("56c3e8114463c124"));
        // the same signature does not serve another service, realm or mode
        CipherSigning.Verify(key, T(CipherService.Auth), sig).Should().BeFalse();
        CipherSigning.Verify(key, T(realm: "realm-2"), sig).Should().BeFalse();
        CipherSigning.Verify(key, T(m: CipherServerMode.Optional), sig).Should().BeFalse();
        CipherSigning.Verify(key, T(), sig[..63]).Should().BeFalse();
    }

    [Fact]
    public void Signature_RoundTrips_AndAnAlteredHelloDoesNotVerify()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var sig = CipherSigning.Sign(key, T());
        sig.Should().HaveCount(CipherConstants.SignatureSize);
        CipherSigning.Verify(key, T(), sig).Should().BeTrue();
        var altered = CipherSigning.Transcript(CipherService.Game, "realm-1", CipherServerMode.Required, Hello(0), AcceptSigned());
        CipherSigning.Verify(key, altered, sig).Should().BeFalse();
    }

    // --- records

    [Fact]
    public void Records_RoundTrip_AtTheLimits()
    {
        var (server, client) = Pair();
        foreach (var size in new[] { 1, 64, 4095, 4096 })
        {
            var plain = RandomNumberGenerator.GetBytes(size);
            var record = Seal(server, plain);
            var open = new byte[4096];
            client.TryOpen(record, open, out var n).Should().BeTrue();
            open[..n].Should().Equal(plain);
        }
    }

    [Fact]
    public void WrongKeys_OrAnotherTranscript_DoNotOpen()
    {
        var (server, _) = Pair();
        var (_, other) = Pair(T(CipherService.Auth)); // the same keys agreed, another service in T
        other.TryOpen(Seal(server, [1, 2, 3]), new byte[16], out _).Should().BeFalse();
    }

    [Theory]
    [InlineData(0)] // the length
    [InlineData(3)] // the ciphertext
    [InlineData(-1)] // the tag
    public void AlteredRecord_IsRefused(int index)
    {
        var (server, client) = Pair();
        var record = Seal(server, [1, 2, 3, 4, 5]);
        record[index < 0 ? record.Length + index : index] ^= 1;
        client.TryOpen(record, new byte[4096], out _).Should().BeFalse();
    }

    [Fact]
    public void RepeatedRecord_IsRefused()
    {
        var (server, client) = Pair();
        var record = Seal(server, [1, 2, 3]);
        client.TryOpen(record, new byte[16], out _).Should().BeTrue();
        client.TryOpen(record, new byte[16], out _).Should().BeFalse();
    }

    [Fact]
    public void ReorderedOrMissingRecord_IsRefused()
    {
        var (server, client) = Pair();
        var first = Seal(server, [1]);
        var second = Seal(server, [2]);
        client.TryOpen(second, new byte[16], out _).Should().BeFalse(); // the first one was dropped or is late
        _ = first;
    }

    [Fact]
    public void Lengths_AreChecked()
    {
        var (server, client) = Pair();
        CipherSession.TryReadLength([0x00, 0x00], false, out _).Should().BeFalse();
        CipherSession.TryReadLength([0x00, 0x00], true, out var zero).Should().BeTrue();
        zero.Should().Be(0);
        CipherSession.TryReadLength([0x00, 0x10], false, out _).Should().BeTrue(); // 4096
        CipherSession.TryReadLength([0x01, 0x10], false, out _).Should().BeFalse(); // 4097
        CipherSession.TryReadLength([0xFF, 0xFF], true, out _).Should().BeFalse();
        // an empty record is only valid as the first one the client gets: not later, and not for the server at all
        var empty = new byte[CipherConstants.RecordOverhead];
        server.TrySeal([], empty, out _).Should().BeTrue();
        client.NextMayBeEmpty.Should().BeTrue();
        server.NextMayBeEmpty.Should().BeFalse();
        var (s2, c2) = Pair();
        c2.TryOpen(Seal(s2, [1]), new byte[16], out _).Should().BeTrue();
        c2.NextMayBeEmpty.Should().BeFalse();
        var late = new byte[CipherConstants.RecordOverhead];
        s2.TrySeal([], late, out _).Should().BeTrue();
        c2.TryOpen(late, new byte[16], out _).Should().BeFalse();
        var (s3, c3) = Pair();
        var first = new byte[CipherConstants.RecordOverhead];
        c3.TrySeal([], first, out _).Should().BeTrue();
        s3.TryOpen(first, new byte[16], out _).Should().BeFalse(); // the server never takes an empty one
        // a plaintext above the limit is not sealed
        server.TrySeal(new byte[4097], new byte[4097 + 18], out _).Should().BeFalse();
    }

    [Theory]
    [InlineData(-1)] // cut
    [InlineData(1)] // a byte too many
    public void RecordOfAnotherSize_IsRefused(int difference)
    {
        var (server, client) = Pair();
        var record = Seal(server, [1, 2, 3]);
        Array.Resize(ref record, record.Length + difference);
        client.TryOpen(record, new byte[16], out _).Should().BeFalse();
    }

    [Fact]
    public void AfterARecordThatDoesNotOpen_NoOtherOpens()
    {
        var (server, client) = Pair();
        var good = Seal(server, [1, 2, 3]);
        var altered = (byte[])good.Clone();
        altered[^1] ^= 1;
        client.TryOpen(altered, new byte[16], out _).Should().BeFalse();
        client.TryOpen(good, new byte[16], out _).Should().BeFalse("the connection closes at the first one");
    }

    [Fact]
    public void EmptyRecord_ConfirmsTheKeys_OnceAllowed()
    {
        var (server, client) = Pair();
        var empty = new byte[CipherConstants.RecordOverhead];
        server.TrySeal([], empty, out _).Should().BeTrue();
        client.TryOpen(empty, new byte[1], out var n).Should().BeTrue();
        n.Should().Be(0);
    }

    [Fact]
    public void Counter_StopsAtTheLimit_BothWays()
    {
        // the sender may go further than the receiver: the receiver's limit is proved with valid records of the pair
        var (server, client) = Pair(max: 10, clientMax: 3);
        var buffer = new byte[32];
        for (var i = 0; i < 3; i++) client.TryOpen(Seal(server, [(byte)i]), buffer, out _).Should().BeTrue();
        client.TryOpen(Seal(server, [3]), buffer, out _).Should().BeFalse();
        // the sender stops at its own
        var (s2, _) = Pair(max: 3);
        for (var i = 0; i < 3; i++) s2.TrySeal([(byte)i], buffer, out _).Should().BeTrue();
        s2.TrySeal([9], buffer, out _).Should().BeFalse(); // the next one would be the limit
    }

    [Fact]
    public void MoreRecordsThanTheLimit_IsRefused_AndABadPointStillTakesTheLocalKey()
    {
        var local = Key(I, GI);
        var create = () => CipherSession.TryCreate(local, H(GR), T(), CipherRole.Client, out _, CipherConstants.MaxRecords + 1);
        create.Should().Throw<ArgumentOutOfRangeException>();
        local.Dispose();
        var key = Key(I, GI);
        CipherSession.TryCreate(key, new byte[65], T(), CipherRole.Client, out _).Should().BeFalse();
        var used = () => key.ExportParameters(false);
        used.Should().Throw<ObjectDisposedException>("the local key is disposed whatever the point");
    }

    [Theory]
    [InlineData(0, CipherServerMode.Required)]
    [InlineData(3, CipherServerMode.Required)]
    [InlineData(2, CipherServerMode.None)]
    [InlineData(2, (CipherServerMode)3)]
    public void Transcript_RefusesAServiceOrModeThatIsNotDefined(int service, CipherServerMode mode)
    {
        var make = () => CipherSigning.Transcript((CipherService)service, "r", mode, Hello(), AcceptSigned());
        make.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public async Task Accept_ReadsBack_WithASignatureOfNonZeroBytes()
    {
        var signature = Enumerable.Range(1, 64).Select(i => (byte)i).ToArray();
        var accept = new CipherAccept { Fingerprint = H("56c3e8114463c124"), Point = H(GR), Signature = signature };
        var wire = CipherSigning.Wire(accept);
        var read = (CipherAccept)await CipherAccept.DeserializeFromStreamAsync(new MemoryStream(wire[1..]));
        read.Version.Should().Be(1);
        read.Fingerprint.Should().Equal(accept.Fingerprint);
        read.Point.Should().Equal(H(GR));
        read.Signature.Should().Equal(signature);
    }

    [Fact]
    public void SealAndOpen_DoNotAllocate()
    {
        var (server, client) = Pair();
        var plain = new byte[512];
        var record = new byte[512 + CipherConstants.RecordOverhead];
        var open = new byte[512];
        for (var i = 0; i < 100; i++) // warm up (JIT, the first use of the primitives)
        {
            server.TrySeal(plain, record, out _);
            client.TryOpen(record, open, out _);
        }

        var ok = true;
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 1000; i++)
        {
            ok &= server.TrySeal(plain, record, out _);
            ok &= client.TryOpen(record, open, out _);
        }

        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        ok.Should().BeTrue();
        allocated.Should().Be(0);
    }

    // --- the point from the peer

    public static TheoryData<string, byte[]> BadPoints()
    {
        var good = H(GR);
        byte[] With(int index, byte value) { var p = (byte[])good.Clone(); p[index] = value; return p; }
        var p256 = H("ffffffff00000001000000000000000000000000ffffffffffffffffffffffff");
        return new TheoryData<string, byte[]>
        {
            {"short", good[..64]},
            {"long", [.. good, 0]},
            {"compressed 0x02", [0x02, .. good[1..33]]},
            {"prefix 0x03", With(0, 0x03)},
            {"prefix 0x00", With(0, 0x00)},
            {"infinity", new byte[65]},
            {"off the curve", With(64, (byte)(good[64] ^ 1))},
            {"x = p", [0x04, .. p256, .. good[33..]]},
            {"y = p", [0x04, .. good[1..33], .. p256]},
        };
    }

    [Theory]
    [MemberData(nameof(BadPoints))]
    public void InvalidPoint_IsRefused_WithoutAKey(string name, byte[] point)
    {
        _ = name;
        CipherKeyAgreement.TryImportPoint(point, out var peer).Should().BeFalse();
        peer.Should().BeNull();
        var local = Key(I, GI);
        CipherSession.TryCreate(local, point, T(), CipherRole.Client, out var session).Should().BeFalse();
        session.Should().BeNull();
    }

    [Fact]
    public void TryCreate_TakesTheLocalKey()
    {
        var local = Key(I, GI);
        CipherSession.TryCreate(local, H(GR), T(), CipherRole.Client, out var session).Should().BeTrue();
        var disposed = () => local.DeriveRawSecretAgreement(Key(R, GR).PublicKey);
        disposed.Should().Throw<ObjectDisposedException>();
        session!.Dispose();
    }

    [Fact]
    public void EphemeralKeys_AreNewEachTime_AndAgree()
    {
        using var a = CipherKeyAgreement.CreateEphemeral();
        using var b = CipherKeyAgreement.CreateEphemeral();
        var pa = CipherKeyAgreement.ExportPoint(a);
        var pb = CipherKeyAgreement.ExportPoint(b);
        pa.Should().NotEqual(pb);
        pa[0].Should().Be(0x04);
        var t = T();
        CipherSession.TryCreate(a, pb, t, CipherRole.Client, out var client).Should().BeTrue();
        CipherSession.TryCreate(b, pa, t, CipherRole.Server, out var server).Should().BeTrue();
        var open = new byte[8];
        client!.TryOpen(Seal(server!, [7]), open, out _).Should().BeTrue();
    }

    [Fact]
    public void Packets_AreNotRegistered_SoTheServerStillReadsThemAsUnknownHeaders()
    {
        ProtocolPackets.Auth(EDirection.INCOMING).Should().NotContain(typeof(CipherHello));
        ProtocolPackets.Game(EDirection.INCOMING).Should().NotContain(typeof(CipherHello));
        ProtocolPackets.Game(EDirection.OUTGOING).Should().NotContain(typeof(CipherAccept));
        ProtocolPackets.Auth(EDirection.OUTGOING).Should().NotContain(typeof(CipherAccept));
    }
}
