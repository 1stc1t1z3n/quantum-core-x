namespace QuantumCore.API;

public interface IRedisStore
{
    IRedisListWrapper<T> CreateList<T>(string name);
    ValueTask<long> DelAsync(string key);
    ValueTask<string> SetAsync(string key, object item);

    /// <summary>SET with its TTL in one command: a key never outlives a crash between the SET and the EXPIRE</summary>
    ValueTask<string> SetAsync(string key, object item, TimeSpan expiry);
    ValueTask<T> GetAsync<T>(string key);
    ValueTask<long> ExistsAsync(string key);
    ValueTask<long> ExpireAsync(string key, TimeSpan seconds);
    ValueTask<bool> PingAsync();
    ValueTask<long> PublishAsync(string key, object obj);
    IRedisSubscriber Subscribe();
    ValueTask<string[]> KeysAsync(string key);
    ValueTask<long> PersistAsync(string key);
    ValueTask<string> FlushAllAsync();
    ValueTask DelAllAsync(string pattern);
    ValueTask<long> IncrAsync(string key);

    /// <summary>INCR, and the TTL set to <paramref name="expiry"/> again, in one step: a counter never outlives a
    /// crash between the INCR and the EXPIRE. The new value</summary>
    ValueTask<long> IncrAsync(string key, TimeSpan expiry);

    /// <summary>EXPIRE only while the key holds <paramref name="value"/> (compared as SetAsync stores it), in one
    /// step: 1 if it was set</summary>
    ValueTask<long> ExpireIfEqualsAsync(string key, object value, TimeSpan expiry);

    /// <summary>DEL only while the key holds <paramref name="value"/> (compared as SetAsync stores it), in one
    /// step: 1 if it was deleted</summary>
    ValueTask<long> DelIfEqualsAsync(string key, object value);

    /// <summary>In one step, only while <paramref name="key"/> holds <paramref name="value"/>: deletes it, and
    /// <paramref name="dependentKey"/> too if it holds <paramref name="dependentValue"/>. 0 if the first did not
    /// match, 1 if only it was deleted, 2 if both were</summary>
    ValueTask<long> DelIfEqualsAsync(string key, object value, string dependentKey, object dependentValue);
}