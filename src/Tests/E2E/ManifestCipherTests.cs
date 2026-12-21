#pragma warning disable CA2000, CA2213 // tests: the keys live as long as the test
using System.Security.Cryptography;
using AwesomeAssertions;
using QuantumCore;
using QuantumCore.API.Packets;
using QuantumCore.HeadlessClient;
using QuantumCore.Networking.Cipher;
using QuantumCore.Networking.Manifest;
using Xunit;

namespace E2E;

/// <summary>ADR-006: the headless client takes the keys and the mode from a signed manifest and enters a server that requires the cipher</summary>
public sealed class ManifestCipherServer : IAsyncLifetime
{
    public const string Realm = "manifest-realm";
    private readonly string _dir = Directory.CreateTempSubdirectory("qc-manifest-").FullName;
    public ECDsa AuthKey { get; } = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    public ECDsa GameKey { get; } = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    public TestServer Server { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        var auth = Path.Combine(_dir, "auth.pem");
        var game = Path.Combine(_dir, "game.pem");
        await File.WriteAllTextAsync(auth, AuthKey.ExportPkcs8PrivateKeyPem());
        await File.WriteAllTextAsync(game, GameKey.ExportPkcs8PrivateKeyPem());
        Server = new TestServer
        {
            Hosting = (name, opts) =>
                opts.Cipher = new CipherOptions
                {
                    Mode = CipherPolicy.Required, Realm = Realm, KeyFile = name == HostingOptions.MODE_AUTH ? auth : game,
                },
        };
        await Server.InitializeAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await Server.DisposeAsync();
        AuthKey.Dispose();
        GameKey.Dispose();
        Directory.Delete(_dir, true);
    }
}

public sealed class ManifestCipherTests(ManifestCipherServer fixture) : IClassFixture<ManifestCipherServer>
{
    private static (byte[] Manifest, byte[] Signature, ECDsa Root) Signed(ManifestRealm realm)
    {
        var root = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var now = DateTimeOffset.UtcNow;
        var manifest = ManifestSigning.Serialize(new ReleaseManifest(1, 1, now, now.AddDays(1), [], [realm]));
        return (manifest, ManifestSigning.Sign(root, manifest), root);
    }

    private ManifestRealm Realm(ECDsa authKey) => new(ManifestCipherServer.Realm, true,
        ManifestEndpoint.For("127.0.0.1:1", authKey), ManifestEndpoint.For("127.0.0.1:2", fixture.GameKey));

    [Fact]
    public async Task ClientWithTheKeysOfASignedManifest_EntersAServerThatRequiresTheCipherAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (manifest, signature, root) = Signed(Realm(fixture.AuthKey));
        using var _ = root;
        ManifestSigning.TryOpen(manifest, signature, [root], DateTimeOffset.UtcNow, 0, null, out var opened).Should().Be(ManifestError.None);
        var cipher = CipherClientOptions.FromManifest(opened!, ManifestCipherServer.Realm);
        cipher.Required.Should().BeTrue();

        var server = fixture.Server;
        await server.CreateAccountAsync("manifesto");
        await using var bot = await HeadlessClient.ConnectAsync(server.Auth, server.Game, "manifesto",
            TestServer.Password, cipher, cancellationToken: ct);
        await bot.CreateOrSelectCharacterAsync("Manifesto", QuantumCore.API.Game.Types.Players.EPlayerClassGendered.SURA_MALE, ct);
        await bot.EnterGameAsync(ct);
        bot.PacketLog.Should().Contain(e => e.Packet is CipherAccept && e.Connection == "auth");
        bot.PacketLog.Should().Contain(e => e.Packet is CipherAccept && e.Connection == "game");
    }

    [Fact]
    public async Task ManifestWithAnotherAuthKey_GivesAClientThatTheServerRefusesAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var (manifest, signature, root) = Signed(Realm(other));
        using var _ = root;
        ManifestSigning.TryOpen(manifest, signature, [root], DateTimeOffset.UtcNow, 0, null, out var opened).Should().Be(ManifestError.None);
        var cipher = CipherClientOptions.FromManifest(opened!, ManifestCipherServer.Realm);
        var connect = () => HeadlessClient.ConnectAsync(fixture.Server.Auth, fixture.Server.Game, "admin",
            TestServer.Password, cipher, cancellationToken: ct);
        await connect.Should().ThrowAsync<CryptographicException>();
    }
}
