using QuantumCore.API;
using StackExchange.Redis;

namespace QuantumCore.Caching;

/// <summary>A Redis list of JSON values; push is LPUSH, like the BeetleX.Redis list it replaced</summary>
public class RedisListWrapper<T> : IRedisListWrapper<T>
{
    private readonly IDatabase _db;
    private readonly RedisKey _key;

    public RedisListWrapper(IDatabase db, string key)
    {
        _db = db;
        _key = key;
    }

    public async ValueTask<T> IndexAsync(int slot) => RedisStore.Deserialize<T>(await _db.ListGetByIndexAsync(_key, slot));

    public async ValueTask<T[]> RangeAsync(int start, int stop) =>
        Array.ConvertAll(await _db.ListRangeAsync(_key, start, stop), RedisStore.Deserialize<T>);

    public async ValueTask<long> PushAsync(params T[] arr)
    {
        ArgumentNullException.ThrowIfNull(arr);
        return await _db.ListLeftPushAsync(_key, Array.ConvertAll(arr, x => RedisStore.Serialize(x)));
    }

    public async ValueTask<long> RemAsync(int count, T obj) => await _db.ListRemoveAsync(_key, RedisStore.Serialize(obj), count);
    public async ValueTask<long> LenAsync() => await _db.ListLengthAsync(_key);
}
