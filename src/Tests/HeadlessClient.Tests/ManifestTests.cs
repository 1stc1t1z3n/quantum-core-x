#pragma warning disable CA2000 // tests: the keys live as long as the test
using System.Security.Cryptography;
using System.Text;
using AwesomeAssertions;
using QuantumCore.ManifestTool;
using QuantumCore.Networking.Manifest;
using Xunit;

namespace HeadlessClient.Tests;

public sealed class ManifestTests : IDisposable
{
    private readonly ECDsa _root = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly ECDsa _server = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);
    private static readonly System.Text.Json.JsonSerializerOptions Web = new(System.Text.Json.JsonSerializerDefaults.Web);
    private static readonly string[] Plain = ["a.bin", "data/maps/map1.dat", "pack/ui.epk", "COMX/a", "comma.txt"];
    private static readonly byte[] Content = "hello"u8.ToArray();

    public void Dispose()
    {
        _root.Dispose();
        _server.Dispose();
    }

    private ReleaseManifest Make(long version = 5, IEnumerable<ManifestFile>? files = null, TimeSpan? validity = null,
        DateTimeOffset? issued = null, IEnumerable<ManifestRealm>? realms = null)
    {
        var at = issued ?? Now.AddHours(-1);
        return new ReleaseManifest(1, version, at, at + (validity ?? TimeSpan.FromDays(2)),
            (files ?? [new ManifestFile("data/a.bin", Convert.ToHexStringLower(SHA256.HashData(Content)), Content.Length)]).ToList(),
            (realms ?? [new ManifestRealm("r", true, ManifestEndpoint.For("127.0.0.1:13001", _server),
                ManifestEndpoint.For("127.0.0.1:13002", _server))]).ToList());
    }

    private ManifestError Open(byte[] bytes, byte[]? signature = null, ECDsa? key = null, long last = 0, DateTimeOffset? now = null, string? hash = null) =>
        ManifestSigning.TryOpen(bytes, signature ?? ManifestSigning.Sign(_root, bytes), [key ?? _root], now ?? Now, last, hash, out _);

    [Fact]
    public void ASignedManifest_IsOpened_AndFilesAndRealmsAreThere()
    {
        var bytes = ManifestSigning.Serialize(Make());
        ManifestSigning.TryOpen(bytes, ManifestSigning.Sign(_root, bytes), [_root], Now, 5, null, out var opened).Should().Be(ManifestError.None);
        var m = opened!.Manifest;
        m.Files.Should().ContainSingle(f => f.Matches(Content));
        m.FindRealm("r")!.CipherRequired.Should().BeTrue();
    }

    [Fact]
    public void AManifestChangedByOneBit_IsRefused_BeforeItIsRead()
    {
        var bytes = ManifestSigning.Serialize(Make());
        var signature = ManifestSigning.Sign(_root, bytes);
        for (var i = 0; i < bytes.Length; i += 7)
        {
            var copy = (byte[])bytes.Clone();
            copy[i] ^= 1;
            Open(copy, signature).Should().Be(ManifestError.BadSignature);
        }

        var badSig = (byte[])signature.Clone();
        badSig[3] ^= 1;
        Open(bytes, badSig).Should().Be(ManifestError.BadSignature);
        Open(bytes, signature[..63]).Should().Be(ManifestError.BadSignature);
    }

    [Fact]
    public void AManifestSignedByAnotherKey_IsRefused_AndTheNextKeyIsAccepted()
    {
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var bytes = ManifestSigning.Serialize(Make());
        Open(bytes, key: other).Should().Be(ManifestError.BadSignature);
        ManifestSigning.TryOpen(bytes, ManifestSigning.Sign(other, bytes), [_root, other], Now, 0, null, out _).Should().Be(ManifestError.None);
    }

    [Fact]
    public void TheSignatureOfTheCipher_IsNotASignatureOfAManifest()
    {
        var bytes = ManifestSigning.Serialize(Make());
        // same key, same bytes, but signed as the cipher signs (a SHA-256 hash of the content, no manifest context)
        var asCipher = _root.SignHash(SHA256.HashData(bytes), DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        Open(bytes, asCipher).Should().Be(ManifestError.BadSignature);
    }

    [Fact]
    public void AnExpiredManifest_AnOlderOne_AndOneFromTheFuture_AreRefused()
    {
        Open(ManifestSigning.Serialize(Make()), now: Now.AddDays(3)).Should().Be(ManifestError.Expired);
        Open(ManifestSigning.Serialize(Make()), last: 6).Should().Be(ManifestError.Older);
        Open(ManifestSigning.Serialize(Make()), last: 5).Should().Be(ManifestError.None); // the same one again is fine
        Open(ManifestSigning.Serialize(Make(issued: Now.AddDays(1)))).Should().Be(ManifestError.NotYetValid);
        Open(ManifestSigning.Serialize(Make(validity: TimeSpan.FromDays(60)))).Should().Be(ManifestError.ValidityTooLong);
    }

    [Theory]
    [InlineData("/etc/passwd")]
    [InlineData("\\windows\\x")]
    [InlineData("C:/x.txt")]
    [InlineData("c:x")]
    [InlineData("a/../b")]
    [InlineData("../b")]
    [InlineData("a/./b")]
    [InlineData("a//b")]
    [InlineData("a/")]
    [InlineData("a\\b")]
    [InlineData("a/CON")]
    [InlineData("nul.txt")]
    [InlineData("COM1")]
    [InlineData("lpt9.dat")]
    [InlineData("a/file.")]
    [InlineData("a/file ")]
    [InlineData("a:stream")]
    [InlineData("a/b*")]
    [InlineData("")]
    [InlineData("//server/share/x")]
    [InlineData("cafe\u0301")]
    public void DangerousPaths_AreRefused(string path)
    {
        ManifestPath.IsSafe(path).Should().BeFalse();
        var hash = Convert.ToHexStringLower(SHA256.HashData(Content));
        Open(ManifestSigning.Serialize(Make(files: [new ManifestFile(path, hash, 5)]))).Should().Be(ManifestError.BadPath);
    }

    [Fact]
    public void PlainPaths_AreAccepted() =>
        Plain.Should().OnlyContain(p => ManifestPath.IsSafe(p));

    [Fact]
    public void RepeatedEntries_AreRefused_AlsoByCaseAndWithABadHash()
    {
        var hash = Convert.ToHexStringLower(SHA256.HashData(Content));
        Open(ManifestSigning.Serialize(Make(files: [new("a/x", hash, 5), new("a/x", hash, 5)]))).Should().Be(ManifestError.DuplicatePath);
        Open(ManifestSigning.Serialize(Make(files: [new("a/x", hash, 5), new("A/X", hash, 5)]))).Should().Be(ManifestError.DuplicatePath);
        Open(ManifestSigning.Serialize(Make(files: [new("a/x", "zz", 5)]))).Should().Be(ManifestError.BadFile);
        Open(ManifestSigning.Serialize(Make(files: [new("a/x", hash.ToUpperInvariant(), 5)]))).Should().Be(ManifestError.BadFile);
        Open(ManifestSigning.Serialize(Make(files: [new("a/x", hash, -1)]))).Should().Be(ManifestError.BadFile);
    }

    [Fact]
    public void AnEndpointHasOneOrTwoDifferentKeys()
    {
        using var next = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var third = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var realm = Make().Realms[0];
        ManifestRealm With(IReadOnlyList<ManifestKey> keys) => realm with { Auth = realm.Auth with { Keys = keys } };
        var k = ManifestKey.For(_server);
        Open(ManifestSigning.Serialize(Make(realms: [With([k, ManifestKey.For(next)])]))).Should().Be(ManifestError.None);
        Open(ManifestSigning.Serialize(Make(realms: [With([])]))).Should().Be(ManifestError.BadKey);
        Open(ManifestSigning.Serialize(Make(realms: [With([k, ManifestKey.For(next), ManifestKey.For(third)])]))).Should().Be(ManifestError.BadKey);
        Open(ManifestSigning.Serialize(Make(realms: [With([k, k])]))).Should().Be(ManifestError.BadKey);
    }

    [Fact]
    public void TheClientAcceptsTheSecondKey_ByItsFingerprint()
    {
        using var next = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var bytes = ManifestSigning.Serialize(Make(realms: [new ManifestRealm("r", false,
            ManifestEndpoint.For("h:1", _server, next), ManifestEndpoint.For("h:2", _server))]));
        ManifestSigning.TryOpen(bytes, ManifestSigning.Sign(_root, bytes), [_root], Now, 0, null, out var opened).Should().Be(ManifestError.None);
        var options = QuantumCore.HeadlessClient.CipherClientOptions.FromManifest(opened!, "r");
        var auth = QuantumCore.Networking.Cipher.CipherService.Auth;
        options.FindKey(auth, QuantumCore.Networking.Cipher.CipherSigning.KeyFingerprint(next)).Should().NotBeNull();
        options.FindKey(auth, QuantumCore.Networking.Cipher.CipherSigning.KeyFingerprint(_server)).Should().NotBeNull();
        options.FindKey(auth, QuantumCore.Networking.Cipher.CipherSigning.KeyFingerprint(other)).Should().BeNull();
    }

    [Fact]
    public void DuplicatePropertiesAndOtherCaseNames_AreRefused()
    {
        var text = Encoding.UTF8.GetString(ManifestSigning.Serialize(Make()));
        Open(Encoding.UTF8.GetBytes(text.Replace("\"version\": 5,", "\"version\": 5, \"version\": 6,"))).Should().Be(ManifestError.Malformed);
        Open(Encoding.UTF8.GetBytes(text.Replace("\"version\"", "\"Version\""))).Should().Be(ManifestError.Malformed);
    }

    [Fact]
    public void AFileAndTheFolderOfAnother_AreRefused()
    {
        var hash = Convert.ToHexStringLower(SHA256.HashData(Content));
        Open(ManifestSigning.Serialize(Make(files: [new("a", hash, 5), new("a/b", hash, 5)]))).Should().Be(ManifestError.FileAndFolder);
        Open(ManifestSigning.Serialize(Make(files: [new("data/A", hash, 5), new("DATA/a/b", hash, 5)]))).Should().Be(ManifestError.FileAndFolder);
        Open(ManifestSigning.Serialize(Make(files: [new("a", hash, 5), new("ab/b", hash, 5)]))).Should().Be(ManifestError.None);
    }

    [Fact]
    public void TheSameVersionWithOtherContent_IsRefused()
    {
        var bytes = ManifestSigning.Serialize(Make());
        ManifestSigning.TryOpen(bytes, ManifestSigning.Sign(_root, bytes), [_root], Now, 5, null, out var first).Should().Be(ManifestError.None);
        Open(bytes, last: 5, hash: first!.ContentHash).Should().Be(ManifestError.None);
        var other = ManifestSigning.Serialize(Make(validity: TimeSpan.FromDays(3)));
        Open(other, last: 5, hash: first.ContentHash).Should().Be(ManifestError.SameVersionOtherContent);
        Open(other, last: 4, hash: first.ContentHash).Should().Be(ManifestError.None); // a higher version is a new manifest
    }

    [Fact]
    public async Task AFileWithTheWrongHashOrSize_DoesNotMatchAsync()
    {
        var file = Make().Files[0];
        file.Matches(Content).Should().BeTrue();
        file.Matches("hellp"u8).Should().BeFalse();
        file.Matches("hello!"u8).Should().BeFalse();
        (await file.MatchesAsync(new MemoryStream(Content), TestContext.Current.CancellationToken)).Should().BeTrue();
        (await file.MatchesAsync(new MemoryStream("hellp"u8.ToArray()), TestContext.Current.CancellationToken)).Should().BeFalse();
        (await file.MatchesAsync(new MemoryStream("hello!"u8.ToArray()), TestContext.Current.CancellationToken)).Should().BeFalse();
        var resolve = () => file.Resolve(Path.GetTempPath());
        resolve.Should().NotThrow();
        var escape = () => (file with { Path = "../x" }).Resolve(Path.GetTempPath());
        escape.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void BadContent_IsRefusedAfterTheSignatureVerifies()
    {
        Open("not json"u8.ToArray()).Should().Be(ManifestError.Malformed);
        Open("{}"u8.ToArray()).Should().Be(ManifestError.Malformed);
        Open(Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(ManifestSigning.Serialize(Make())).Replace("\"cipherRequired\": true,", "")))
            .Should().Be(ManifestError.Malformed); // the mode is never taken by default
        Open(new byte[ManifestSigning.MaxManifestBytes + 1]).Should().Be(ManifestError.TooLarge);
        Open(ManifestSigning.Serialize(Make() with { Format = 2 })).Should().Be(ManifestError.UnsupportedFormat);
        var realm = Make().Realms[0];
        Open(ManifestSigning.Serialize(Make(realms: [realm, realm]))).Should().Be(ManifestError.BadRealm);
        Open(ManifestSigning.Serialize(Make(realms: [realm with { Auth = realm.Auth with { Keys = [realm.Auth.Keys[0] with { Fingerprint = "0000000000000000" }] } }])))
            .Should().Be(ManifestError.BadKey);
        Open(ManifestSigning.Serialize(Make(realms: [realm with { Game = realm.Game with { Keys = [realm.Game.Keys[0] with { PublicKey = "AAAA" }] } }])))
            .Should().Be(ManifestError.BadKey);
        using var p384 = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        Open(ManifestSigning.Serialize(Make(realms: [realm with { Game = ManifestEndpoint.For("h:1", p384) }])))
            .Should().Be(ManifestError.BadKey);
    }

    [Fact]
    public void TheTool_MakesSignsAndVerifies_AndRefusesAChangedFolder()
    {
        var dir = Directory.CreateTempSubdirectory("qc-manifest-tool-").FullName;
        try
        {
            var site = Path.Combine(dir, "site");
            Directory.CreateDirectory(Path.Combine(site, "data"));
            File.WriteAllText(Path.Combine(site, "data", "a.bin"), "hello");
            string P(string n) => Path.Combine(dir, n);
            int Run(params string[] a)
            {
                var o = new StringWriter();
                var e = new StringWriter();
                var code = Program.Run(a, o, e);
                (o.ToString() + e).Should().NotContain("PRIVATE KEY");
                return code;
            }

            Run("keygen", P("root.key"), P("root.pub")).Should().Be(0);
            Run("keygen", P("root.key"), P("root.pub")).Should().Be(2); // never over an existing key
            Run("keygen", P("new.key"), P("root.pub")).Should().Be(2);
            File.Exists(P("new.key")).Should().BeFalse(); // and nothing half made
            var realms = ManifestEndpoint.For("127.0.0.1:13001", _server);
            File.WriteAllText(P("realms.json"), System.Text.Json.JsonSerializer.Serialize(
                new[] { new ManifestRealm("r", true, realms, realms) }, Web));
            var manifest = Path.Combine(site, "manifest.json");
            File.WriteAllText(Path.Combine(site, "link-target"), "x");
            try
            {
                File.CreateSymbolicLink(Path.Combine(site, "link"), Path.Combine(site, "link-target"));
                Run("create", site, "--version", "3", "--valid-days", "2", "--out", manifest).Should().Be(2);
                File.Delete(Path.Combine(site, "link"));
            }
            catch (Exception e) when (e is UnauthorizedAccessException or IOException)
            {
                // no right to make links here: the rest still runs
            }

            File.Delete(Path.Combine(site, "link-target"));
            Run("create", site, "--version", "3", "--valid-days", "2", "--realms", P("realms.json"), "--out", manifest).Should().Be(0);
            Run("sign", manifest, "--key", P("root.key")).Should().Be(0);
            Run("verify", manifest, "--key", P("root.pub"), "--folder", site).Should().Be(0);
            Run("verify", manifest, "--key", P("root.pub"), "--last-seen", "4").Should().Be(1);
            Run("create", site, "--version", "3", "--valid-days", "15", "--out", manifest).Should().Be(2);
            Run("create", site, "--version", "0", "--valid-days", "2", "--out", manifest).Should().Be(2);
            Run("create", site, "--version", "99999999999999999999", "--valid-days", "2", "--out", manifest).Should().Be(2);
            Run("create", site, "--version", "4", "--valid-days", "1e300", "--out", manifest).Should().Be(2);
            using (var wrong = ECDsa.Create(ECCurve.NamedCurves.nistP384))
                File.WriteAllText(P("p384.key"), wrong.ExportPkcs8PrivateKeyPem());
            Run("sign", manifest, "--key", P("p384.key")).Should().Be(2);
            Run("pubkey", P("root.key")).Should().Be(0);
            File.WriteAllText(Path.Combine(site, "data", "a.bin"), "hellp");
            Run("verify", manifest, "--key", P("root.pub"), "--folder", site).Should().Be(1);
            File.AppendAllText(manifest, " ");
            Run("verify", manifest, "--key", P("root.pub")).Should().Be(1);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
