using QuantumCore.API;

namespace QuantumCore.Caching.InMemory;

/// <summary>Like Redis, each operation is atomic; the list is locked on its own, not with the store</summary>
public class InMemoryRedisListWrapper<T> : IRedisListWrapper<T>
{
    private readonly List<T> _list = [];

    public ValueTask<T> IndexAsync(int slot)
    {
        lock (_list)
        {
            return ValueTask.FromResult(_list[slot]);
        }
    }

    public ValueTask<T[]> RangeAsync(int start, int stop)
    {
        var range = stop > 0
            ? start..stop
            : new Range(start, ^0);

        lock (_list)
        {
            return ValueTask.FromResult(_list[range].ToArray());
        }
    }

    public ValueTask<long> PushAsync(params T[] arr)
    {
        ArgumentNullException.ThrowIfNull(arr);
        lock (_list)
        {
            _list.AddRange(arr);
        }

        return ValueTask.FromResult<long>(arr.Length);
    }

    public ValueTask<long> RemAsync(int count, T obj)
    {
        lock (_list)
        {
            _list.Remove(obj);
        }

        return ValueTask.FromResult<long>(count);
    }

    public ValueTask<long> LenAsync()
    {
        lock (_list)
        {
            return ValueTask.FromResult<long>(_list.Count);
        }
    }
}
