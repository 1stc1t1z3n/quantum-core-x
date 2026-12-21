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
    /// <paramref name="mode"/> is game or auth. A handler that does not fit (of the other mode, a constructor nothing can
    /// satisfy) does not stop the start: it fails when a packet arrives, logged as a handler error, the connection kept
    /// </summary>
    public static PacketDispatcher Create(string mode, Type packetType, Type handlerType)
    {
        ObjectFactory factory;
        try
        {
            factory = ActivatorUtilities.CreateFactory(handlerType, Type.EmptyTypes);
        }
        catch (Exception)
        {
            // several constructors: which one fits depends on the services, that only CreateInstance looks at. Or a
            // handler nothing can create (an open generic class): CreateInstance then fails for each packet
            factory = (services, _) => ActivatorUtilities.CreateInstance(services, handlerType);
        }

        var open = mode == HostingOptions.MODE_GAME ? typeof(GameDispatcher<>) : typeof(AuthDispatcher<>);
        return (PacketDispatcher)Activator.CreateInstance(open.MakeGenericType(packetType), factory)!;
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
