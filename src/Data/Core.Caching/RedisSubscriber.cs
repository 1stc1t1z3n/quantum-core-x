using QuantumCore.API;
using StackExchange.Redis;

namespace QuantumCore.Caching;

internal sealed class RedisSubscriber : IRedisSubscriber
{
    private readonly ISubscriber _subscriber;

    public RedisSubscriber(ISubscriber subscriber)
    {
        _subscriber = subscriber;
    }

    public void Register<T>(string channel, Action<T> action) =>
        _subscriber.Subscribe(RedisChannel.Literal(channel), (_, message) => action(RedisStore.Deserialize<T>(message)));

    /// <summary>Nothing to do: <see cref="Register{T}"/> already subscribes</summary>
    public void Listen()
    {
    }
}
