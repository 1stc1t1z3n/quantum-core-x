using System.Collections;
using QuantumCore.API;

namespace QuantumCore.Caching.InMemory;

public class InMemoryRedisSubscriber : IRedisSubscriber
{
    private readonly Dictionary<string, IList> _callbacks = new();

    public bool IsEnabled { get; private set; }

    public void Register<T>(string channel, Action<T> action)
    {
        lock (_callbacks)
        {
            if (!_callbacks.TryGetValue(channel, out var list))
            {
                list = new List<Action<T>>();
                _callbacks.Add(channel, list);
            }

            list.Add(action);
        }
    }

    /// <summary>A copy of the actions registered on <paramref name="channel"/>, or null if there are none</summary>
    internal object[]? GetCallbacks(string channel)
    {
        lock (_callbacks)
        {
            return _callbacks.TryGetValue(channel, out var list) ? [.. list.Cast<object>()] : null;
        }
    }

    public void Listen()
    {
        IsEnabled = true;
    }
}
