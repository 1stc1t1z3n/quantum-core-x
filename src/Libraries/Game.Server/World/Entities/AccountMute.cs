using QuantumCore.Auth.Persistence;

namespace QuantumCore.Game.World.Entities;

/// <summary>
/// What a player entity knows of the mute of its account (S2-50): read from the sanctions once, when it first speaks,
/// and again after the message that says the mute changed.
/// </summary>
internal sealed class AccountMute
{
    private volatile bool _loaded;
    private volatile SanctionData? _mute;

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
}
