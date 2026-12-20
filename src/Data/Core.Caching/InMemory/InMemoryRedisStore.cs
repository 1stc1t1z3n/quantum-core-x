using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using QuantumCore.API;

namespace QuantumCore.Caching.InMemory;

/// <summary>
/// Basic implementation of a in-memory equivalent of redis. Safe to use from many threads: like Redis, each
/// operation is atomic.
/// </summary>
public class InMemoryRedisStore : IRedisStore
{
    // ponytail: one lock for the whole store, like the single thread of Redis. A ConcurrentDictionary alone
    // would not make INCR or "delete only if not expired" atomic. Per-key locks if this store ever runs in production.
    private readonly Lock _lock = new();
    private readonly Dictionary<string, (object Value, DateTime? Expiry)> _dict = new();
    private readonly List<InMemoryRedisSubscriber> _subscribers = [];

    /// <summary>Caller holds <see cref="_lock"/>. Drops the entry if it has expired.</summary>
    private bool TryGetLive(string key, out (object Value, DateTime? Expiry) value)
    {
        if (!_dict.TryGetValue(key, out value))
        {
            return false;
        }

        if (value.Expiry is not null && value.Expiry < DateTime.UtcNow)
        {
            _dict.Remove(key);
            return false;
        }

        return true;
    }

    private static bool IsLive((object Value, DateTime? Expiry) value) => value.Expiry is null || value.Expiry >= DateTime.UtcNow;

    public IRedisListWrapper<T> CreateList<T>(string name)
    {
        lock (_lock)
        {
            if (TryGetLive(name, out var value))
            {
                Debug.Assert(value.Value.GetType().IsAssignableTo(typeof(IRedisListWrapper<T>)), "type mismatch");
                return (IRedisListWrapper<T>)value.Value;
            }

            var list = new InMemoryRedisListWrapper<T>();
            _dict.Add(name, (list, null));
            return list;
        }
    }

    public ValueTask<long> DelAsync(string key)
    {
        lock (_lock)
        {
            // Like Redis: 0 when there was nothing (or only an expired entry) to delete
            var deleted = _dict.Remove(key, out var value) && IsLive(value);
            return ValueTask.FromResult(deleted ? 1L : 0L);
        }
    }

    public ValueTask<string> SetAsync(string key, object item)
    {
        // A copy, as Redis keeps: a caller that changes the object afterwards does not change the cache
        var copy = JsonSerializer.SerializeToUtf8Bytes(item);
        lock (_lock)
        {
            _dict[key] = (copy, null);
        }

        return ValueTask.FromResult(key);
    }

    public ValueTask<string> SetAsync(string key, object item, TimeSpan expiry)
    {
        var copy = JsonSerializer.SerializeToUtf8Bytes(item);
        lock (_lock)
        {
            _dict[key] = (copy, DateTime.UtcNow + expiry);
        }

        return ValueTask.FromResult(key);
    }

    public ValueTask<T> GetAsync<T>(string key)
    {
        lock (_lock)
        {
            if (!TryGetLive(key, out var value))
            {
                return default;
            }

            // INCR keeps a number, SET a JSON copy
            return ValueTask.FromResult(value.Value is byte[] json ? JsonSerializer.Deserialize<T>(json)! : (T)value.Value);
        }
    }

    public async ValueTask<long> ExistsAsync(string key)
    {
        object found;
        lock (_lock)
        {
            if (!TryGetLive(key, out var value))
            {
                return 0;
            }

            found = value.Value;
        }

        // empty list equals no result (the list has its own lock)
        return found is IRedisListWrapper list && await list.LenAsync() == 0 ? 0 : 1;
    }

    public ValueTask<long> ExpireAsync(string key, TimeSpan seconds)
    {
        lock (_lock)
        {
            // Like Redis: 0 when the key does not exist
            if (!TryGetLive(key, out var tuple))
            {
                return ValueTask.FromResult(0L);
            }

            _dict[key] = (tuple.Value, DateTime.UtcNow + seconds);
            return ValueTask.FromResult(1L);
        }
    }

    public ValueTask<bool> PingAsync()
    {
        return ValueTask.FromResult(true);
    }

    public ValueTask<long> PublishAsync(string key, object obj)
    {
        ArgumentNullException.ThrowIfNull(obj);
        InMemoryRedisSubscriber[] subscribers;
        lock (_lock)
        {
            subscribers = [.. _subscribers];
        }

        // Callbacks run outside every lock, so they can use the store
        var callbacks = subscribers.Select(x => x.GetCallbacks(key)).Where(x => x is not null).ToArray();
        var actionType = typeof(Action<>).MakeGenericType(obj.GetType());
        var methodInfo = actionType.GetMethod(nameof(Action<>.Invoke))!;
        foreach (var action in callbacks.SelectMany(x => x!))
        {
            methodInfo.Invoke(action, [obj]);
        }

        return ValueTask.FromResult((long)callbacks.Length);
    }

    public IRedisSubscriber Subscribe()
    {
        var sub = new InMemoryRedisSubscriber();
        lock (_lock)
        {
            _subscribers.Add(sub);
        }

        return sub;
    }

    public ValueTask<string[]> KeysAsync(string key)
    {
        var regex = RedisPatternToRegex(key);
        lock (_lock)
        {
            var matchedKeys = _dict.Where(x => IsLive(x.Value) && regex.IsMatch(x.Key)).Select(x => x.Key).ToArray();
            return ValueTask.FromResult(matchedKeys);
        }
    }

    public ValueTask<long> PersistAsync(string key)
    {
        // TODO implement persistence
        return ValueTask.FromResult(1L);
    }

    public ValueTask<string> FlushAllAsync()
    {
        lock (_lock)
        {
            _dict.Clear();
        }

        return ValueTask.FromResult("");
    }

    public ValueTask DelAllAsync(string pattern)
    {
        var regex = RedisPatternToRegex(pattern);
        lock (_lock)
        {
            var keys = _dict.Keys.Where(x => regex.IsMatch(x)).ToArray();
            foreach (var key in keys)
            {
                _dict.Remove(key);
            }
        }

        return ValueTask.CompletedTask;
    }

    public ValueTask<long> ExpireIfEqualsAsync(string key, object value, TimeSpan expiry)
    {
        var expected = JsonSerializer.SerializeToUtf8Bytes(value);
        lock (_lock)
        {
            if (!TryGetLive(key, out var entry) || entry.Value is not byte[] json || !json.AsSpan().SequenceEqual(expected))
            {
                return ValueTask.FromResult(0L);
            }

            _dict[key] = (entry.Value, DateTime.UtcNow + expiry);
            return ValueTask.FromResult(1L);
        }
    }

    public ValueTask<long> DelIfEqualsAsync(string key, object value)
    {
        var expected = JsonSerializer.SerializeToUtf8Bytes(value);
        lock (_lock)
        {
            if (!Holds(key, expected))
            {
                return ValueTask.FromResult(0L);
            }

            _dict.Remove(key);
            return ValueTask.FromResult(1L);
        }
    }

    public ValueTask<long> DelIfEqualsAsync(string key, object value, string dependentKey, object dependentValue)
    {
        var expected = JsonSerializer.SerializeToUtf8Bytes(value);
        var dependent = JsonSerializer.SerializeToUtf8Bytes(dependentValue);
        lock (_lock)
        {
            if (!Holds(key, expected))
            {
                return ValueTask.FromResult(0L);
            }

            _dict.Remove(key);
            if (!Holds(dependentKey, dependent))
            {
                return ValueTask.FromResult(1L);
            }

            _dict.Remove(dependentKey);
            return ValueTask.FromResult(2L);
        }
    }

    /// <summary>Caller holds <see cref="_lock"/>. The key is live and holds these JSON bytes.</summary>
    private bool Holds(string key, byte[] expected) =>
        TryGetLive(key, out var entry) && entry.Value is byte[] json && json.AsSpan().SequenceEqual(expected);

    public ValueTask<long> IncrAsync(string key) => ValueTask.FromResult(Incr(key, null));

    public ValueTask<long> IncrAsync(string key, TimeSpan expiry) => ValueTask.FromResult(Incr(key, expiry));

    private long Incr(string key, TimeSpan? expiry)
    {
        lock (_lock)
        {
            if (!TryGetLive(key, out var tuple))
            {
                // according to redis docs the value is set to 0 if it does not exist before incrementing
                tuple = (0, null);
            }

            var incremented = (tuple.Value is byte[] json ? JsonSerializer.Deserialize<int>(json) : (int)tuple.Value) + 1;
            _dict[key] = (incremented, expiry is { } ttl ? DateTime.UtcNow + ttl : tuple.Expiry);
            return incremented;
        }
    }

    /// <summary>
    /// replace * (redis match all) with regex .*
    /// </summary>
    public static Regex RedisPatternToRegex(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        var regexPattern = new StringBuilder();
        var currentIndex = 0;
        int asterixIndex;
        while ((asterixIndex = key.IndexOf('*', currentIndex)) >= 0)
        {
            regexPattern.Append(Regex.Escape($"{key[currentIndex..asterixIndex]}"));
            regexPattern.Append(".*");
            currentIndex = asterixIndex + 1;
        }

        if (currentIndex < key.Length)
        {
            regexPattern.Append(Regex.Escape($"{key[currentIndex..]}"));
        }

        return new Regex(regexPattern.ToString());
    }
}