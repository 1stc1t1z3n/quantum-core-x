using Microsoft.Extensions.DependencyInjection;
using QuantumCore.API;
using QuantumCore.API.PluginTypes;
using QuantumCore.Networking;

namespace QuantumCore.Core.Networking;

/// <summary>
/// Hands one kind of packet to its handler, closed over the packet type: built once at startup (the reflection stays
/// there), so a packet costs no lookup, no <c>MakeGenericType</c> and no <c>Invoke</c>. Per packet it still opens a scope
/// and builds a new handler in it (handlers keep state and use scoped services), then awaits it on the caller's context.
/// </summary>
internal abstract class PacketDispatcher
{
    public abstract Task DispatchAsync(IServiceProvider services, IConnection connection, IPacketSerializable packet);

    /// <summary>
    /// <paramref name="mode"/> is game or auth. Never throws: what does not fit (a handler of the other mode, a
    /// constructor nothing can satisfy) is thrown when a packet arrives, where it was always logged as a handler error
    /// and the connection kept
    /// </summary>
    public static PacketDispatcher Create(string mode, Type packetType, Type handlerType)
    {
        try
        {
            var open = mode == HostingOptions.MODE_GAME ? typeof(GameDispatcher<>) : typeof(AuthDispatcher<>);
            var factory = ActivatorUtilities.CreateFactory(handlerType, Type.EmptyTypes);
            return (PacketDispatcher)Activator.CreateInstance(open.MakeGenericType(packetType), factory)!;
        }
        catch (Exception e)
        {
            return new Failing(handlerType, e);
        }
    }

    private sealed class Failing(Type handlerType, Exception error) : PacketDispatcher
    {
        // a new one per packet: the same instance thrown again and again adds to its stack trace every time
        public override Task DispatchAsync(IServiceProvider services, IConnection connection,
            IPacketSerializable packet) =>
            Task.FromException(new InvalidOperationException($"{handlerType} cannot be created", error));
    }

    private sealed class GameDispatcher<TPacket>(ObjectFactory factory) : PacketDispatcher
    {
        public override async Task DispatchAsync(IServiceProvider services, IConnection connection,
            IPacketSerializable packet)
        {
            var context = new GamePacketContext<TPacket>((TPacket)(object)packet, (IGameConnection)connection);
            await using var scope = services.CreateAsyncScope();
            var handler = (IGamePacketHandler<TPacket>)factory(scope.ServiceProvider, null);
            await handler.ExecuteAsync(context, default);
        }
    }

    private sealed class AuthDispatcher<TPacket>(ObjectFactory factory) : PacketDispatcher
    {
        public override async Task DispatchAsync(IServiceProvider services, IConnection connection,
            IPacketSerializable packet)
        {
            var context = new AuthPacketContext<TPacket>((TPacket)(object)packet, (IAuthConnection)connection);
            await using var scope = services.CreateAsyncScope();
            var handler = (IAuthPacketHandler<TPacket>)factory(scope.ServiceProvider, null);
            await handler.ExecuteAsync(context, default);
        }
    }
}
