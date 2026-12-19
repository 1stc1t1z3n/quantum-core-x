using System.Collections.Concurrent;
using AwesomeAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NSubstitute;
using QuantumCore.Auth.Packets;
using QuantumCore.Networking;
using Xunit;

namespace Auth.Tests;

/// <summary>Rule 8 of CLAUDE.md: the packet debug log never shows the password or the session key.</summary>
public class PacketLogRedactionTests
{
    private const string PASSWORD = "Segredo-123";

    [Fact]
    public async Task IncomingLoginRequest_DebugLogHasNoPasswordAsync()
    {
        using var log = new ListLoggerProvider();
        using var services = new ServiceCollection()
            .AddSingleton<IConfiguration>(new ConfigurationBuilder().Build())
            .AddLogging(b => b.AddProvider(log).SetMinimumLevel(LogLevel.Debug))
            .AddSingleton(Substitute.For<IHostEnvironment>())
            .AddKeyedSingleton<IPacketManager>("auth", (provider, _) =>
                new PacketManager(provider.GetRequiredService<ILogger<PacketManager>>(), [typeof(LoginRequest)]))
            .AddKeyedSingleton<IPacketReader, PacketReader>("auth")
            .BuildServiceProvider();
        var packet = new LoginRequest { Username = "conta", Password = PASSWORD, EncryptKey = [1, 2, 3, 4] };
        var bytes = new byte[packet.GetSize()];
        packet.Serialize(bytes);

        using var stream = new MemoryStream(bytes);
        await foreach (var _ in services.GetRequiredKeyedService<IPacketReader>("auth")
                           .EnumerateAsync(stream, TestContext.Current.CancellationToken))
        {
        }

        log.Messages.Should().Contain(m => m.Contains(nameof(LoginRequest), StringComparison.Ordinal));
        var passwordHex = Convert.ToHexString(System.Text.Encoding.ASCII.GetBytes(PASSWORD));
        foreach (var message in log.Messages)
        {
            message.Should().NotContain(PASSWORD).And.NotContain(passwordHex);
        }
    }

    [Fact]
    public void PacketsWithSecrets_AreRedactedInPacketLogs()
    {
        // OUT debug log in Connection skips the fields of these
        new LoginRequest().Should().BeAssignableTo<ISensitivePacket>();
        new LoginSuccess().Should().BeAssignableTo<ISensitivePacket>();
    }

    private sealed class ListLoggerProvider : ILoggerProvider, ILogger
    {
        public ConcurrentQueue<string> Messages { get; } = new();
        public ILogger CreateLogger(string categoryName) => this;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Messages.Enqueue(formatter(state, exception));

        public void Dispose()
        {
        }
    }
}
