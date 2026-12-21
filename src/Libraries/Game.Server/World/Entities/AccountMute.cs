using Microsoft.Extensions.Logging;
using QuantumCore.API;

namespace QuantumCore.Game.World.Entities;

/// <summary>
/// What a player entity knows of the mute of its account (S2-50): read from the auth server when it first speaks, and
/// again after the message that says the mute changed and on every check of the open sessions (5 minutes). If the auth
/// server does not answer, the last mute known stays (none, if there was never one) and the next try waits
/// <see cref="RetryAfter"/>: the chat does not wait for the auth server more than once in that time.
/// </summary>
internal sealed class AccountMute
{
    public static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(10);

    private volatile bool _loaded;
    private volatile SanctionData? _mute;
    private long _retryAtTicks;

    public bool Loaded => _loaded;

    public void Set(SanctionData? mute)
    {
        _mute = mute;
        _loaded = true;
    }

    public void Invalidate() => _loaded = false;

    /// <summary>In force at <paramref name="nowUtc"/>; <paramref name="secondsLeft"/> is 0 when it lasts until it is lifted</summary>
    public bool IsMuted(DateTime nowUtc, out int secondsLeft)
    {
        secondsLeft = 0;
        if (_mute is not { } mute) return false;
        if (mute.EndsAt is not { } end) return true;
        if (nowUtc >= end) return false;
        secondsLeft = (int)Math.Ceiling((end - nowUtc).TotalSeconds);
        return true;
    }

    /// <summary>
    /// True (and tells the player) if the account is muted now. The chat of the normal line, the shout and the whisper all
    /// ask this, so the mute holds in every way of talking.
    /// </summary>
    public static async ValueTask<bool> BlocksAsync(PlayerEntity entity, ISanctionService? sanctions, TimeProvider time,
        ILogger logger, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        var mute = entity.Mute;
        var now = time.GetUtcNow();
        if (!mute.Loaded && sanctions is not null && entity.Connection.AccountId is { } accountId &&
            now.UtcTicks >= Interlocked.Read(ref mute._retryAtTicks))
        {
            try
            {
                mute.Set(await sanctions.GetMuteAsync(accountId, token));
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                Interlocked.Exchange(ref mute._retryAtTicks, (now + RetryAfter).UtcTicks);
                logger.LogWarning(e, "The mute of the account could not be read: keeping the last one known");
            }
        }

        if (!mute.IsMuted(now.UtcDateTime, out var secondsLeft)) return false;
        entity.SendChatInfo(PlayerEntity.ChatBlockMessage(secondsLeft));
        return true;
    }
}
