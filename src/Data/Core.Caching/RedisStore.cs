using System.Text.Json;
using EnumsNET;
using Microsoft.Extensions.Logging;
using QuantumCore.API;
using StackExchange.Redis;

namespace QuantumCore.Caching;

/// <summary>
/// Redis/Valkey store on StackExchange.Redis. Values are JSON with the System.Text.Json defaults and lists use LPUSH,
/// exactly what the BeetleX.Redis client this replaced wrote, so servers on the old and the new client can share
/// one cache during a rolling update. The stores of a process share one multiplexer (<see cref="Connect"/>), as
/// StackExchange.Redis recommends: each multiplexer opens two connections (commands and pub/sub).
/// </summary>
public sealed class RedisStore : IRedisStore
{
    private readonly IConnectionMultiplexer _connection;
    private readonly IDatabase _db;

    /// <param name="connection">Shared, owned by the caller (the DI container disposes it)</param>
    public RedisStore(CacheStoreType db, ILogger logger, IConnectionMultiplexer connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        logger.LogInformation("Initialize {Store} Cache Store", db.AsString(EnumFormat.EnumMemberValue));
        _connection = connection;
        _db = connection.GetDatabase((int)db);
    }

    public static ConnectionMultiplexer Connect(CacheOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return ConnectionMultiplexer.Connect(new ConfigurationOptions
        {
            EndPoints = { { options.Host, options.Port } },
            Password = options.Password,
            AbortOnConnectFail = false, // like before: start without the cache and connect once it is up
            AllowAdmin = true, // FLUSHALL
        });
    }

    internal static RedisValue Serialize<T>(T value) => JsonSerializer.SerializeToUtf8Bytes(value);

    internal static T Deserialize<T>(RedisValue value) =>
        value.IsNull ? default! : JsonSerializer.Deserialize<T>(((ReadOnlyMemory<byte>)value).Span)!;

    public IRedisListWrapper<T> CreateList<T>(string name) => new RedisListWrapper<T>(_db, name);
    public async ValueTask<long> DelAsync(string key) => await _db.KeyDeleteAsync(key) ? 1 : 0;

    public async ValueTask<string> SetAsync(string key, object item)
    {
        await _db.StringSetAsync(key, Serialize(item));
        return "OK";
    }

    public async ValueTask<T> GetAsync<T>(string key) => Deserialize<T>(await _db.StringGetAsync(key));
    public async ValueTask<long> ExistsAsync(string key) => await _db.KeyExistsAsync(key) ? 1 : 0;
    public async ValueTask<long> ExpireAsync(string key, TimeSpan seconds) => await _db.KeyExpireAsync(key, seconds) ? 1 : 0;

    public async ValueTask<bool> PingAsync()
    {
        try
        {
            await _db.PingAsync();
            return true;
        }
        catch (Exception e) when (e is RedisException or TimeoutException)
        {
            return false;
        }
    }

    public async ValueTask<long> PublishAsync(string key, object obj) =>
        await _connection.GetSubscriber().PublishAsync(RedisChannel.Literal(key), Serialize(obj));

    public IRedisSubscriber Subscribe() => new RedisSubscriber(_connection.GetSubscriber());
    /// <summary>
    /// SCAN with a cursor (<see cref="IServer.KeysAsync"/>), page by page: KEYS walks the whole keyspace in one
    /// command and blocks Valkey for every core meanwhile. SCAN may return a key twice, so the result is distinct.
    /// </summary>
    public async ValueTask<string[]> KeysAsync(string key)
    {
        var servers = _connection.GetServers();
        // the primaries; connected to replicas only, one of them, as KEYS through IDatabase did (skipping them all
        // returned nothing, without an error). A server that is down throws on the scan.
        IServer[] scanned = [.. servers.Where(x => !x.IsReplica)];
        if (scanned.Length == 0) scanned = [.. servers.Where(x => x.IsConnected).Take(1)];
        if (scanned.Length == 0) scanned = [.. servers.Take(1)];

        var keys = new HashSet<string>();
        foreach (var server in scanned)
        {
            await foreach (var k in server.KeysAsync(_db.Database, key)) keys.Add(k!);
        }

        return [.. keys];
    }
    public async ValueTask<long> PersistAsync(string key) => await _db.KeyPersistAsync(key) ? 1 : 0;

    public async ValueTask<string> FlushAllAsync() => (await _db.ExecuteAsync("FLUSHALL")).ToString();

    public async ValueTask DelAllAsync(string pattern)
    {
        var keys = await KeysAsync(pattern);
        if (keys.Length > 0)
        {
            await _db.KeyDeleteAsync(Array.ConvertAll(keys, x => (RedisKey)x));
        }
    }

    public async ValueTask<long> IncrAsync(string key) => await _db.StringIncrementAsync(key);

    private const string INCR_EXPIRE =
        "local n = redis.call('INCR', KEYS[1]) redis.call('PEXPIRE', KEYS[1], ARGV[1]) return n";

    public async ValueTask<long> IncrAsync(string key, TimeSpan expiry) =>
        (long)await _db.ScriptEvaluateAsync(INCR_EXPIRE, [key], [(long)expiry.TotalMilliseconds]);

    private const string EXPIRE_IF_EQUALS =
        "if redis.call('GET', KEYS[1]) == ARGV[1] then return redis.call('PEXPIRE', KEYS[1], ARGV[2]) end return 0";

    private const string DEL_IF_EQUALS =
        "if redis.call('GET', KEYS[1]) == ARGV[1] then return redis.call('DEL', KEYS[1]) end return 0";

    public async ValueTask<long> ExpireIfEqualsAsync(string key, object value, TimeSpan expiry) =>
        (long)await _db.ScriptEvaluateAsync(EXPIRE_IF_EQUALS, [key],
            [Serialize(value), (long)expiry.TotalMilliseconds]);

    public async ValueTask<long> DelIfEqualsAsync(string key, object value) =>
        (long)await _db.ScriptEvaluateAsync(DEL_IF_EQUALS, [key], [Serialize(value)]);

    private const string DEL_IF_EQUALS_WITH =
        "if redis.call('GET', KEYS[1]) ~= ARGV[1] then return 0 end " +
        "redis.call('DEL', KEYS[1]) " +
        "if redis.call('GET', KEYS[2]) == ARGV[2] then redis.call('DEL', KEYS[2]) return 2 end " +
        "return 1";

    public async ValueTask<long> DelIfEqualsAsync(string key, object value, string dependentKey, object dependentValue) =>
        (long)await _db.ScriptEvaluateAsync(DEL_IF_EQUALS_WITH, [key, dependentKey],
            [Serialize(value), Serialize(dependentValue)]);

    public async ValueTask<string> SetAsync(string key, object item, TimeSpan expiry)
    {
        await _db.StringSetAsync(key, Serialize(item), expiry);
        return "OK";
    }
}
