using System.Text;
using AwesomeAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using QuantumCore;
using QuantumCore.Auth.Packets;
using QuantumCore.Extensions;
using QuantumCore.Networking;
using Xunit;

namespace Core.Tests;

/// <summary>
/// S2-26, byte by byte: the version packets of our clients (0xF2 on the auth connection, not in the original
/// protocol) and the login packets of the original client, which must not change (TPacketCGLogin3,
/// TPacketGCLoginFailure, TPacketGCAuthSuccess in packet.h).
/// </summary>
public class ClientVersionPacketTests
{
    private readonly IPacketSerializer _serializer = new ServiceCollection()
        .AddCoreServices(new ConfigurationBuilder().Build())
        .AddSingleton<IPacketSerializer, DefaultPacketSerializer>()
        .AddLogging()
        .BuildServiceProvider()
        .GetRequiredService<IPacketSerializer>();

    [Fact]
    public void ClientVersion_IsHeaderThreeLittleEndianWordsAndTheSequence()
    {
        var bytes = _serializer.Serialize(new ClientVersion { Major = 1, Minor = 0x0203, Patch = 0xFFFF });

        bytes.Should().Equal(0xF2, 0x01, 0x00, 0x03, 0x02, 0xFF, 0xFF, 0x00);
        ClientVersion.HasSequence.Should().BeTrue();
        ClientVersion.HasStaticSize.Should().BeTrue();
    }

    [Fact]
    public async Task ClientVersion_ReadByTheAuthServer_AndTheLoginAfterItAsync()
    {
        // what a client of ours sends: the version, then the original login
        byte[] version = [0xF2, 0x01, 0x00, 0x02, 0x00, 0x03, 0x00, 0x00];
        var login = _serializer.Serialize(new LoginRequest { Username = "conta", Password = "segredo" });
        using var stream = new MemoryStream([..version, ..login]);
        var reader = new PacketReader("auth", NullLogger<PacketReader>.Instance, new ConfigurationBuilder().Build(),
            new ServiceCollection().AddKeyedSingleton<IPacketManager>("auth", new PacketManager(
                NullLogger<PacketManager>.Instance, ProtocolPackets.Auth(EDirection.INCOMING))).BuildServiceProvider());

        var packets = await reader.EnumerateAsync(stream, TestContext.Current.CancellationToken)
            .ToListAsync(TestContext.Current.CancellationToken);

        packets.Should().HaveCount(2);
        packets[0].Should().BeEquivalentTo(new ClientVersion { Major = 1, Minor = 2, Patch = 3 });
        packets[1].Should().BeOfType<LoginRequest>().Which.Username.Should().Be("conta");
    }

    [Fact]
    public void MinClientVersion_IsHeaderAndThreeLittleEndianWords()
    {
        var bytes = _serializer.Serialize(new MinClientVersion { Major = 1, Minor = 2, Patch = 0x0300 });

        bytes.Should().Equal(0xF2, 0x01, 0x00, 0x02, 0x00, 0x00, 0x03);
        MinClientVersion.HasSequence.Should().BeFalse();
    }

    [Fact]
    public void MinClientVersion_AndAllowLegacyClient_BindFromTheConfiguration()
    {
        var options = new HostingOptions();
        options.MinClientVersion.Should().BeNull("no minimum by default");
        options.AllowLegacyClient.Should().BeTrue("the original client logs in by default");

        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Hosting:MinClientVersion"] = "1.2.0", ["Hosting:AllowLegacyClient"] = "false"
            })
            .Build().GetSection("Hosting").Bind(options);

        options.MinClientVersion.Should().Be(new System.Version(1, 2, 0));
        options.AllowLegacyClient.Should().BeFalse();
        options.MinClientVersionIsValid.Should().BeTrue();
    }

    [Theory]
    [InlineData("1.2", true)]
    [InlineData("1.2.0", true)]
    [InlineData("1.2.0.5", false)] // a client sends no revision: 1.2.0 is below 1.2.0.5, as is every other
    public void MinClientVersion_WithARevision_IsNotValid(string version, bool valid)
    {
        new HostingOptions { MinClientVersion = System.Version.Parse(version) }.MinClientVersionIsValid.Should()
            .Be(valid);
    }

    [Fact]
    public void LoginRequest_OfTheOriginalClient_IsUnchanged()
    {
        // TPacketCGLogin3: header, login[31], passwd[17], adwClientKey[4]; plus the sequence byte
        var bytes = _serializer.Serialize(new LoginRequest
        {
            Username = "conta", Password = "segredo", EncryptKey = [1, 2, 3, 0x04030201]
        });

        bytes.Should().HaveCount(1 + 31 + 17 + 16 + 1);
        bytes[0].Should().Be(0x6F);
        Encoding.ASCII.GetString(bytes, 1, 5).Should().Be("conta");
        bytes[6].Should().Be(0);
        Encoding.ASCII.GetString(bytes, 32, 7).Should().Be("segredo");
        bytes[49..53].Should().Equal(1, 0, 0, 0);
        bytes[61..65].Should().Equal(1, 2, 3, 4);
        bytes[^1].Should().Be(0);
    }

    [Fact]
    public void LoginFailed_AndLoginSuccess_OfTheOriginalProtocol_AreUnchanged()
    {
        // TPacketGCLoginFailure: header, szStatus[9]; "VERSION" fits with its terminator
        var failed = _serializer.Serialize(new LoginFailed { Status = "VERSION" });
        failed.Should().HaveCount(10);
        failed[0].Should().Be(0x07);
        Encoding.ASCII.GetString(failed, 1, 7).Should().Be("VERSION");
        failed[8].Should().Be(0);

        // TPacketGCAuthSuccess: header, dwLoginKey, bResult
        _serializer.Serialize(new LoginSuccess { Key = 0x04030201, Result = 1 })
            .Should().Equal(0x96, 0x01, 0x02, 0x03, 0x04, 0x01);
    }
}
