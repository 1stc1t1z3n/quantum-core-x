using AwesomeAssertions;
using Game.Tests.Extensions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Core.Timekeeping;
using QuantumCore.API.Game.Types;
using QuantumCore.Extensions;
using QuantumCore.Game.Extensions;
using QuantumCore.Game.World.Entities;
using Xunit;

namespace Game.Tests;

/// <summary>
/// A warp and the close of the connection can count the play time at once (the warp runs on the thread pool since
/// S1-60): the session is counted once
/// </summary>
public sealed class PlayTimeCountTests : IAsyncDisposable
{
    private const string Key = "player:1:loggedInTime";

    private readonly FakeTimeProvider _time = new();
    private readonly IRedisStore _store = Substitute.For<IRedisStore>();
    private readonly ServiceProvider _services;
    private readonly PlayerEntity _player;

    // the session start, as the cache keeps it; read n answers once _gates[n] opens
    private long _started;
    private readonly TaskCompletionSource[] _gates = [new(), new()];
    private int _reads;

    public PlayTimeCountTests()
    {
        var cache = Substitute.For<ICacheManager>();
        cache.Server.Returns(_store);
#pragma warning disable CA2012 // NSubstitute configuration: the call only names what to return
        _store.GetAsync<long>(Key).Returns(_ => new ValueTask<long>(ReadAsync()));
        _store.SetAsync(Key, Arg.Any<object>()).Returns(ci =>
        {
            _started = (long)ci[1];
            return new ValueTask<string>("OK");
        });
#pragma warning restore CA2012

        _services = new ServiceCollection()
            .AddCoreServices(new ConfigurationBuilder().Build())
            .AddGameServices()
            .AddSingleton(Substitute.For<IServerBase>())
            .AddQuantumCoreTestLogger()
            .AddSingleton(Substitute.For<IHostEnvironment>())
            .AddSingleton<IConfiguration>(_ => new ConfigurationBuilder()
                .AddQuantumCoreDefaults()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    { "Database:Provider", "sqlite" },
                    { "Database:ConnectionString", "Data Source=play_time.db" },
                })
                .Build())
            .Replace(new ServiceDescriptor(typeof(ICacheManager), _ => cache, ServiceLifetime.Singleton))
            .Replace(new ServiceDescriptor(typeof(IFileProvider), _ => Substitute.For<IFileProvider>(),
                ServiceLifetime.Singleton))
            .BuildServiceProvider();

        var connection = Substitute.For<IGameConnection>();
        connection.Server.Clock.Returns(new ServerClock(_time));
        _player = ActivatorUtilities.CreateInstance<PlayerEntity>(_services,
            new PlayerData { Id = 1, Name = "Tempo", Level = 1, Empire = EEmpire.CHUNJO }, connection);
        connection.Player.Returns(_player);
    }

    /// <summary>The value at the time of the read, which answers once its gate opens</summary>
    private async Task<long> ReadAsync()
    {
        var started = _started;
        var gate = _gates[Interlocked.Increment(ref _reads) - 1];
#pragma warning disable VSTHRD003 // the test completes it
        await gate.Task;
#pragma warning restore VSTHRD003
        return started;
    }

    [Fact]
    public async Task WarpAndCloseAtOnce_CountTheSessionOnce()
    {
        _time.Advance(TimeSpan.FromHours(1));

        // the close reads the start before the warp has moved it (two threads); the answers come one after the
        // other, so the result does not depend on the thread pool
        var warp = _player.CalculatePlayedTimeAsync();
        var close = _player.CalculatePlayedTimeAsync();
        _gates[0].SetResult();
        await warp;
        _gates[1].SetResult();
        await close;

        TimeSpan.FromMilliseconds(_player.Player.PlayTime).Should().Be(TimeSpan.FromHours(1));
    }

    [Fact]
    public async Task SecondCount_AddsOnlyTheTimeSinceTheFirst()
    {
        foreach (var gate in _gates) gate.SetResult();
        _time.Advance(TimeSpan.FromHours(1));
        await _player.CalculatePlayedTimeAsync();
        _time.Advance(TimeSpan.FromMinutes(5));
        await _player.CalculatePlayedTimeAsync();

        TimeSpan.FromMilliseconds(_player.Player.PlayTime).Should().Be(TimeSpan.FromMinutes(65));
    }

    public async ValueTask DisposeAsync()
    {
        _player.Dispose();
        await _services.DisposeDrainedAsync();
    }
}
