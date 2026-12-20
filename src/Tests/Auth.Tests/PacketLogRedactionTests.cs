using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using AwesomeAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NSubstitute;
using QuantumCore;
using QuantumCore.API.Core.Timekeeping;
using QuantumCore.Auth.Packets;
using QuantumCore.Core.Networking;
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
    public async Task OutgoingLoginSuccess_DebugLogHasNoKeyAsync()
    {
        const uint KEY = 0xDEADBEEF;
        using var log = new ListLoggerProvider();
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var client = new TcpClient();
        var accept = listener.AcceptTcpClientAsync(TestContext.Current.CancellationToken);
        await client.ConnectAsync((IPEndPoint)listener.LocalEndpoint, TestContext.Current.CancellationToken);
        var reader = Substitute.For<IPacketReader>();
        reader.EnumerateAsync(Arg.Any<Stream>(), Arg.Any<CancellationToken>())
            .Returns(c => WaitForeverAsync(c.Arg<CancellationToken>()));
        using var connection = new TestConnection(log, reader, await accept);
        await connection.StartAsync(TestContext.Current.CancellationToken);
        // ExecuteAsync runs in the background; the stream is ready once the handshake went out
        await WaitForLogAsync(log, m => m.StartsWith("OUT:", StringComparison.Ordinal));

        connection.Send(new LoginSuccess { Key = KEY, Result = 1 });
        await WaitForLogAsync(log, IsLoginSuccessOut);

        log.Messages.Should().Contain(m => IsLoginSuccessOut(m));
        foreach (var message in log.Messages)
        {
            message.Should().NotContain(KEY.ToString()).And.NotContain("EFBEADDE");
        }

        connection.Close();
    }

    private static async Task WaitForLogAsync(ListLoggerProvider log, Func<string, bool> match)
    {
        var sw = Stopwatch.StartNew();
        while (!log.Messages.Any(match) && sw.Elapsed < TimeSpan.FromSeconds(5))
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }

    private static bool IsLoginSuccessOut(string message) =>
        message.StartsWith("OUT:", StringComparison.Ordinal) &&
        message.Contains(nameof(LoginSuccess), StringComparison.Ordinal);

    private static async IAsyncEnumerable<object> WaitForeverAsync([EnumeratorCancellation] CancellationToken token)
    {
        await Task.Delay(Timeout.Infinite, token);
        yield break;
    }

    private sealed class TestConnection : Connection
    {
        private readonly ServerClock _clock = new(TimeProvider.System);

        public TestConnection(ILogger logger, IPacketReader reader, TcpClient client)
            : base(logger, reader, new HostingOptions())
        {
            Init(client);
        }

        protected override void OnHandshakeFinished()
        {
        }

        protected override Task OnCloseAsync(bool expected = true) => Task.CompletedTask;

        protected override Task OnReceiveAsync(IPacketSerializable packet) => Task.CompletedTask;

        protected override ServerClock GetClock() => _clock;
    }

    internal sealed class ListLoggerProvider : ILoggerProvider, ILogger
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
