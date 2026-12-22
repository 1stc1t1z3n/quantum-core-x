using QuantumCore.API.Core.Timekeeping;

#pragma warning disable CA5394 // the DI's Random: SecureRandom (crypto) in production, a fixed one in tests
using QuantumCore.API.Game.Types.Combat;
using QuantumCore.API.Game.World;

namespace QuantumCore.Game.World.Entities;

/// <summary>
/// What a hit leaves on its victim: poison and fire that hurt every few seconds, a stun that stops it, a slow that
/// makes it walk less. Only the tick changes them (the same rule as the rest of the world's state): the countdown is
/// the tick's own time, so nothing here reads a clock or queues an event.
/// </summary>
public abstract partial class Entity
{
    private struct DamageOverTime
    {
        public int Left;
        public int Amount;
        public TimeSpan Wait;
        public TimeSpan Interval;
        public IEntity? Source;
    }

    /// <summary>What a victim is immune to (the original's immune flags of its prototype or its points)</summary>
    internal const uint ImmuneStun = 1 << 0, ImmuneSlow = 1 << 1;

    internal virtual uint ImmuneFlags => 0;

    /// <summary>The original's IsImmune: with the flag, 9 times in 10</summary>
    internal bool IsImmune(uint flag) => (ImmuneFlags & flag) != 0 && Random.Next(1, 101) <= 90;

    /// <summary>A monster is poisoned once in its life; a player as often as it is hit</summary>
    internal bool PoisonedBefore { get; private set; }

    private DamageOverTime _poison, _fire;
    private TimeSpan _stunLeft, _slowLeft;
    private int _slowedBy;

    /// <summary>Stunned: no moving, attacking or casting until it ends</summary>
    internal bool IsStunned => _stunLeft > TimeSpan.Zero;

    internal bool IsPoisoned => _poison.Left > 0;

    internal bool IsBurning => _fire.Left > 0;

    internal bool IsSlowed => _slowLeft > TimeSpan.Zero;

    /// <summary>Any status running: the one flag the many entities with none are asked each tick</summary>
    internal bool StatusActive { get; private set; }

    /// <summary>On the list of the map's entities with a status (kept by <see cref="Map"/>)</summary>
    internal bool StatusListed { get; set; }

    private void StatusStarted()
    {
        StatusActive = true;
        (Map as QuantumCore.Game.World.Map)?.WatchStatus(this);
    }

    private bool HasStatus => _poison.Left > 0 || _fire.Left > 0 || _stunLeft > TimeSpan.Zero ||
                              _slowLeft > TimeSpan.Zero;

    /// <summary>
    /// Starts poison or fire that deals <paramref name="amount"/> to this entity <paramref name="ticks"/> times, a
    /// first one now and then one every <paramref name="interval"/>. False if it already burns or is poisoned: it does
    /// not start over (the original's event of the same kind is left running).
    /// </summary>
    internal bool StartDamageOverTime(EDamageType type, IEntity source, int amount, int ticks, TimeSpan interval)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (type is not (EDamageType.POISON or EDamageType.FIRE)) throw new ArgumentOutOfRangeException(nameof(type));
        ref var dot = ref (type == EDamageType.POISON ? ref _poison : ref _fire);
        if (dot.Left > 0 || ticks <= 0 || Dead) return false;

        StatusStarted();
        dot = new DamageOverTime { Left = ticks, Amount = amount, Wait = TimeSpan.Zero, Interval = interval, Source = source };
        if (type == EDamageType.POISON && this is not PlayerEntity) PoisonedBefore = true;
        OnStatusStarted(type, (int)Math.Ceiling((ticks - 1) * interval.TotalSeconds) + 1);
        return true;
    }

    /// <summary>Stuns for <paramref name="duration"/>; a longer stun already on is kept</summary>
    internal void StartStun(TimeSpan duration)
    {
        if (duration <= _stunLeft || Dead) return;
        StatusStarted();
        _stunLeft = duration;
        Stop();
        OnStatusStarted(null, (int)Math.Ceiling(duration.TotalSeconds), stun: true);
    }

    /// <summary>Slows by <paramref name="percent"/> points of the movement speed; one slow at a time</summary>
    internal void StartSlow(TimeSpan duration, int percent)
    {
        if (IsSlowed || Dead) return;
        StatusStarted();
        _slowLeft = duration;
        if (SlowsTheSpeed)
        {
            _slowedBy = Math.Min(percent, MovementSpeed - 1);
            MovementSpeed = (byte)(MovementSpeed - _slowedBy);
        }

        OnStatusStarted(null, (int)Math.Ceiling(duration.TotalSeconds), slow: true, slowPercent: percent);
    }

    /// <summary>For the players: the client shows the status as an affect</summary>
    private protected virtual void OnStatusStarted(EDamageType? dot, int seconds, bool stun = false, bool slow = false,
        int slowPercent = 0)
    {
    }

    /// <summary>The countdown of the status, once per tick; nothing to do for the many that have none</summary>
    internal void UpdateStatus(TickContext ctx)
    {
        if (Dead)
        {
            ClearStatus();
            return;
        }

        Tick(ref _poison, EDamageType.POISON, ctx.Delta);
        Tick(ref _fire, EDamageType.FIRE, ctx.Delta);

        if (_stunLeft > TimeSpan.Zero) _stunLeft -= ctx.Delta;
        if (_slowLeft > TimeSpan.Zero && (_slowLeft -= ctx.Delta) <= TimeSpan.Zero) EndSlow();
        StatusActive = HasStatus;
    }

    private void Tick(ref DamageOverTime dot, EDamageType type, TimeSpan delta)
    {
        if (dot.Left <= 0) return;

        // whoever put it on has left (the game, or this map): it ends, with no credit for a gone entity
        if (dot.Source is { } origin && origin != this && (origin.Map is null || origin.Map != Map))
        {
            dot = default;
            return;
        }

        dot.Wait -= delta;
        // a long tick may owe more than one: they all come, in order
        while (dot.Left > 0 && dot.Wait <= TimeSpan.Zero && !Dead)
        {
            dot.Wait += dot.Interval;
            dot.Left--;
            var source = dot.Source ?? this;
            if (dot.Left == 0) dot.Source = null;
            Damage(source, type, dot.Amount);
        }
    }

    /// <summary>False for a player: the slow is an affect there, and its points make the speed</summary>
    private protected virtual bool SlowsTheSpeed => true;

    private void EndSlow()
    {
        MovementSpeed = (byte)Math.Min(byte.MaxValue, MovementSpeed + _slowedBy);
        _slowedBy = 0;
        _slowLeft = TimeSpan.Zero;
    }

    /// <summary>The cure: poison, fire, stun and slow go, and the client is told (for a player)</summary>
    internal void RemoveBadStatus()
    {
        _poison = default;
        _fire = default;
        _stunLeft = TimeSpan.Zero;
        if (IsSlowed) EndSlow();
        StatusActive = HasStatus;
        OnBadStatusRemoved();
    }

    private protected virtual void OnBadStatusRemoved()
    {
    }

    /// <summary>What a dispel does: the buffs of a player go; a monster has none</summary>
    internal virtual void RemoveGoodAffects()
    {
    }

    /// <summary>Nothing is left on a dead entity (a respawned one starts clean)</summary>
    internal void ClearStatus()
    {
        _poison = default;
        _fire = default;
        _stunLeft = TimeSpan.Zero;
        if (IsSlowed) EndSlow();
        StatusActive = false;
    }
}
