using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using QuantumCore;
using QuantumCore.API.Core.Timekeeping;
using QuantumCore.Core.Networking;
using QuantumCore.Networking;
using Xunit;

namespace Core.Tests;

public class ConnectionCloseTests
{
    [Fact]
    public async Task Close_CalledAgain_RunsOnCloseOnceAsync()
    {
        // the read loop calls Close in its catch and again after it, and a handler or the shutdown can close too:
        // each call ran OnCloseAsync (the logout save) once more, in parallel
        using var connection = new CountingConnection();

        connection.Close();
        connection.Close(false);
        connection.Close(false);
        await connection.Closing.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        connection.Closes.Should().Be(1);
        connection.Expected.Should().BeTrue("the first call decides");
    }

    [Fact]
    public async Task Closing_OnCloseThrows_StillCompletesAsync()
    {
        // the server waits for Closing on shutdown: a failed save must not hang it
        using var connection = new CountingConnection { Throw = true };

        connection.Close();

        await connection.Closing.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
    }

    private sealed class CountingConnection() : Connection(NullLogger.Instance, Substitute.For<IPacketReader>(), new HostingOptions())
    {
        private readonly ServerClock _clock = new(TimeProvider.System);
        private int _closes;

        public bool Throw { get; init; }
        public int Closes => _closes;
        public bool? Expected { get; private set; }

        protected override void OnHandshakeFinished()
        {
        }

        protected override async Task OnCloseAsync(bool expected = true)
        {
            Interlocked.Increment(ref _closes);
            Expected ??= expected;
            await Task.Yield();
            if (Throw) throw new InvalidOperationException("save failed");
        }

        protected override Task OnReceiveAsync(IPacketSerializable packet) => Task.CompletedTask;

        protected override ServerClock GetClock() => _clock;
    }
}
