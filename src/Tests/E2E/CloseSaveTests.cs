using System.Reflection;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using QuantumCore.API;
using QuantumCore.Core.Networking;
using QuantumCore.Game;
using QuantumCore.Game.Persistence;
using Xunit;

namespace E2E;

/// <summary>Every way a game connection ends saves the player once</summary>
public sealed class CloseSaveTests
{
    private const int X = TestServer.StartX + 1300, Y = TestServer.StartY - 900;

    [Fact]
    public async Task ServerShutdown_WithAPlayerInGame_SavesItAsync()
    {
        // The read loop's Close ran OnCloseAsync without anybody waiting for it, so the host went on stopping (the
        // write-behind queue, the services) under the logout save
        var ct = TestContext.Current.CancellationToken;
        await using var server = new TestServer();
        await server.InitializeAsync();
        var (bot, character) = await server.EnterGameAsync("desligar", "Desligar", ct);
        await using var _ = bot;
        await MoveAsync(server, bot, "Desligar", ct);

        await server.StopHostAsync();

        (await SavedPositionAsync(server, character.Id)).Should().Be((X, Y));
    }

    [Fact]
    public async Task HandlerClose_WithAPlayerInGame_SavesItAndTakesItOutAsync()
    {
        // the Close() of a handler (anti-cheat, bad phase) only took the player out of the world; the save came from
        // the second Close of the read loop
        var ct = TestContext.Current.CancellationToken;
        await using var server = new TestServer();
        await server.InitializeAsync();
        var (bot, character) = await server.EnterGameAsync("expulso", "Expulso", ct);
        await using var _ = bot;
        await MoveAsync(server, bot, "Expulso", ct);

        server.Player("Expulso").Connection.Close();

        await TestServer.WaitUntilAsync(async () => server.World.GetPlayer("Expulso") is null &&
                                                    await SavedPositionAsync(server, character.Id) == (X, Y),
            "Expulso was taken out of the world and saved", ct);
    }

    [Fact]
    public async Task CacheFailsAtTheClose_ThePlayerIsSavedAndLeavesTheWorldAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var down = false;
        await using var server = new TestServer
        {
            ReplaceServices = services => Decorate<IRedisStore>(services, _ =>
                Volatile.Read(ref down) ? throw new IOException("the cache is down") : Task.CompletedTask)
        };
        await server.InitializeAsync();
        var (bot, character) = await server.EnterGameAsync("semcache", "SemCache", ct);
        await using var _ = bot;
        await MoveAsync(server, bot, "SemCache", ct);
        var connection = (Connection)server.Player("SemCache").Connection;

        Volatile.Write(ref down, true);
        connection.Close();
        await connection.Closing.WaitAsync(TestServer.ConditionTimeout, ct);
        Volatile.Write(ref down, false);

        server.World.GetPlayer("SemCache").Should().BeNull();
        server.Services.GetRequiredService<IGameServer>().Connections.Should().BeEmpty();
        using var scope = server.Services.CreateScope();
        var saved = await scope.ServiceProvider.GetRequiredService<IDbPlayerRepository>().GetPlayerAsync(character.Id);
        (saved!.PositionX, saved.PositionY).Should().Be((X, Y));
    }

    [Theory]
    [InlineData("quit")]
    [InlineData("logout")]
    [InlineData("phase_select")]
    public async Task CloseDuringTheSaveOfACommand_WaitsForThatSaveAsync(string command)
    {
        var ct = TestContext.Current.CancellationToken;
        var saving = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var saves = 0;
        await using var server = new TestServer
        {
            ReplaceServices = services => Decorate<IPlayerManager>(services, method =>
            {
                if (method != nameof(IPlayerManager.SetPlayerAsync)) return Task.CompletedTask;
                Interlocked.Increment(ref saves);
                saving.TrySetResult();
#pragma warning disable VSTHRD003 // the test completes it below
                return release.Task;
#pragma warning restore VSTHRD003
            })
        };
        await server.InitializeAsync();
        var (bot, character) = await server.EnterGameAsync("lento", "Lento", ct);
        await using var _ = bot;
        await MoveAsync(server, bot, "Lento", ct);
        var connection = (Connection)server.Player("Lento").Connection;

        await bot.ChatAsync("/" + command, ct);
        await saving.Task.WaitAsync(TestServer.ConditionTimeout, ct);
        connection.Close();
#pragma warning disable VSTHRD003 // completed by the connection, never by this test
        await Task.WhenAny(connection.Closing, Task.Delay(200, ct));
#pragma warning restore VSTHRD003
        var closedBeforeTheSave = connection.Closing.IsCompleted;
        release.SetResult();
        await connection.Closing.WaitAsync(TestServer.ConditionTimeout, ct);

        closedBeforeTheSave.Should().BeFalse("the close waits for the save the command began");
        (await SavedPositionAsync(server, character.Id)).Should().Be((X, Y));
        saves.Should().Be(1, "one save for the command and the close");
    }

    [Fact]
    public async Task Logout_OfASessionWithoutTheAccountKey_LeavesTheKeyAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = new TestServer();
        await server.InitializeAsync();
        var (bot, _) = await server.EnterGameAsync("chave", "Chave", ct);
        await using var __ = bot;
        var connection = (GameConnection)server.Player("Chave").Connection;
        var shared = server.Services.GetRequiredService<ICacheManager>().Shared;
        var key = $"account:token:{connection.AccountId}";
        var newer = connection.SessionKey + 1;
        await shared.SetAsync(key, newer, TimeSpan.FromMinutes(5));

        await bot.ChatAsync("/logout", ct);
        await connection.Closing.WaitAsync(TestServer.ConditionTimeout, ct);

        (await shared.GetAsync<uint>(key)).Should().Be(newer, "the key is another session's now");
    }

    /// <summary>Puts <paramref name="before"/> in front of every call to the registered services of this type: it gets
    /// the method's name, and can throw, or return an open task for a method returning Task to wait for</summary>
    internal static void Decorate<T>(IServiceCollection services, Func<string, Task> before) where T : class
    {
        foreach (var d in services.Where(x => x.ServiceType == typeof(T)).ToArray())
        {
            services.Remove(d);
            services.Add(d.IsKeyedService
                ? new ServiceDescriptor(typeof(T), d.ServiceKey, (p, key) => Wrap(d.KeyedImplementationInstance ??
                    d.KeyedImplementationFactory?.Invoke(p, key) ??
                    ActivatorUtilities.CreateInstance(p, d.KeyedImplementationType!)), d.Lifetime)
                : new ServiceDescriptor(typeof(T), p => Wrap(d.ImplementationInstance ??
                    d.ImplementationFactory?.Invoke(p) ??
                    ActivatorUtilities.CreateInstance(p, d.ImplementationType!)), d.Lifetime));
        }

        T Wrap(object target)
        {
            var proxy = DispatchProxy.Create<T, Decorator>();
            ((Decorator)(object)proxy).Init(target, before);
            return proxy;
        }
    }

    public class Decorator : DispatchProxy
    {
        private object _target = null!;
        private Func<string, Task> _before = null!;

        public void Init(object target, Func<string, Task> before) => (_target, _before) = (target, before);

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            ArgumentNullException.ThrowIfNull(targetMethod);
            var wait = _before(targetMethod.Name);
            if (wait.IsCompletedSuccessfully) return Call();
            return targetMethod.ReturnType is { IsGenericType: true } type && type.GetGenericTypeDefinition() == typeof(Task<>)
                ? typeof(Decorator).GetMethod(nameof(AfterOfAsync), BindingFlags.Static | BindingFlags.NonPublic)!
                    .MakeGenericMethod(type.GetGenericArguments()[0]).Invoke(null, [wait, (Func<object?>)Call])
                : AfterAsync(wait);

            object? Call() => targetMethod.Invoke(_target, BindingFlags.DoNotWrapExceptions, null, args, null);

#pragma warning disable VSTHRD003 // the test's own completion
            async Task AfterAsync(Task gate)
            {
                await gate;
                await (Task)Call()!;
            }
#pragma warning restore VSTHRD003
        }

#pragma warning disable VSTHRD003 // the test's own completion
        private static async Task<TResult> AfterOfAsync<TResult>(Task gate, Func<object?> call)
        {
            await gate;
            return await (Task<TResult>)call()!;
        }
#pragma warning restore VSTHRD003
    }

    private static async Task MoveAsync(TestServer server, QuantumCore.HeadlessClient.HeadlessClient bot,
        string name, CancellationToken ct)
    {
        var player = server.Player(name);
        await bot.MoveToAsync(X, Y, ct);
        await TestServer.WaitUntilAsync(() => Task.FromResult(player.PositionX == X && player.PositionY == Y),
            $"the server moved {name}", ct);
    }

    private static async Task<(int, int)?> SavedPositionAsync(TestServer server, uint id)
    {
        using var scope = server.Services.CreateScope();
        var saved = await scope.ServiceProvider.GetRequiredService<IPlayerManager>().GetPlayerAsync(id);
        return saved is null ? null : (saved.PositionX, saved.PositionY);
    }
}
