using System.Numerics;
using EnumsNET;
using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Core.Timekeeping;
using QuantumCore.API.Game.Types;
using QuantumCore.API.Game.Types.Combat;
using QuantumCore.API.Game.Types.Entities;
using QuantumCore.API.Game.Types.Monsters;
using QuantumCore.API.Game.Types.Players;
using QuantumCore.API.Game.World;
using QuantumCore.API.Game.World.AI;
using QuantumCore.API.Packets;
using QuantumCore.Core.Utils;
using QuantumCore.Game.Extensions;
using QuantumCore.Game.World.Entities;


// the DI's Random: SecureRandom (crypto) in production, a seeded one in tests (S1-81)
#pragma warning disable CA5394
namespace QuantumCore.Game.World.AI;

public class SimpleBehaviour : IBehaviour
{
    private readonly IMonsterManager _monsterManager;
    private readonly Random _random;
    private MonsterData? _proto;
    private IEntity? _entity;
    private TimeSpan _nextMovementIn;
    private ServerTimestamp? _asleepSince;

    private int _spawnX;
    private int _spawnY;

    private TimeSpan _attackCooldown;
    private int _lastAttackX;
    private int _lastAttackY;
    private ServerTimestamp? _lastAttackTime;
    private ServerTimestamp? _lastChangeAttackPositionTime;

    public IEntity? Target
    {
        get => _target;
        set
        {
            _target = value;
            (_entity as MonsterEntity)?.Wake();
        }
    }

    private IEntity? _target;

    // walking home after giving up a target that was too long without a hit or too far from where it started: whoever
    // is in sight is not a target until it gets there or is hit, or the same player brings it back at once and the
    // two rules (the time and the distance from the last hit) start over
    private bool _returning;
    private readonly Dictionary<uint, uint> _damageMap = new();

    public bool IsAggressive { get; set; }
    public bool IsCoward { get; set; }

    private IEntity? _fleeTarget;
    private ServerTimestamp? _fleeUntil;
    private const long FLEE_DURATION_MS = 5000;
    private const int FLEE_DISTANCE = 1500;

    // mob idle wander
    private const int MOVE_MIN_DISTANCE = 300;
    private const int MOVE_MAX_DISTANCE = 700;

    private const int MAX_POSITION_ATTEMPTS = 16;

    private const long RETURN_TIMEOUT_MS = 15000;
    private const double RETURN_DISTANCE = 5000; // return to spawn if last attack >50m away
    private const double GIVE_UP_DISTANCE = 4000; // stop chase if target >40m away
    // the sight used when the mob_proto AggressiveSight is 0
    private const int DEFAULT_AGGRESSIVE_SIGHT = 2000;

    private const long CHANGE_ATTACK_POSITION_TIME_NEAR_MS = 10000;
    private const long CHANGE_ATTACK_POSITION_TIME_FAR_MS = 1000;
    private const double CHANGE_ATTACK_POSITION_DISTANCE = 100;

    private const double PREFERRED_ATTACK_RANGE_PERCENTAGE_RANGED = 0.8;
    private const double PREFERRED_ATTACK_RANGE_PERCENTAGE = 0.9;

    public SimpleBehaviour(IMonsterManager monsterManager, Random? random = null)
    {
        _monsterManager = monsterManager;
        _random = random ?? SecureRandom.Instance;
        CalculateNextMovement();
    }

    public void Init(IEntity entity)
    {
        ArgumentNullException.ThrowIfNull(entity);
        _entity = entity;

        _proto = _monsterManager.GetMonster(_entity.EntityClass);

        _spawnX = entity.PositionX;
        _spawnY = entity.PositionY;
        IsAggressive = entity is MonsterEntity mob && mob.Proto.AiFlag.HasAnyFlags(EAiFlags.AGGRESSIVE);
        IsCoward = entity is MonsterEntity cowardMob && cowardMob.Proto.AiFlag.HasAnyFlags(EAiFlags.COWARD);
        _lastAttackTime = null;
        _lastChangeAttackPositionTime = null;
    }

    private void CalculateNextMovement()
    {
        var delayMs = _random.Next(10000, 20000);
        _nextMovementIn = TimeSpan.FromMilliseconds(delayMs);
    }

    private void MoveToRandomLocation(ServerTimestamp startAt)
    {
        if (_entity is null) return;

        for (var attempt = 0; attempt < MAX_POSITION_ATTEMPTS; attempt++)
        {
            var distance = _random.Next(MOVE_MIN_DISTANCE, MOVE_MAX_DISTANCE + 1);
            var (angleDx, angleDy) = MathUtils.GetDeltaByDegree(_random.Next(0, 360));

            var delta = new Vector2((float)(distance * angleDx), (float)(distance * angleDy));

            if (TryGoto(_entity.Position() + delta, startAt))
            {
                return;
            }
        }
    }

    /// <summary>
    /// Moves the monster in attack range to the given target
    /// </summary>
    /// <param name="target"></param>
    /// <param name="ctx"></param>
    private void MoveTo(IEntity target, TickContext ctx)
    {
        if (_entity is null || _proto is null) return;

        // We're moving to a distance of half of our attack range so we do not have to directly move again
        // TODO: predict target movement (speed/heading) before selecting the approach point
        double directionX = target.PositionX - _entity.PositionX;
        double directionY = target.PositionY - _entity.PositionY;
        var directionLength = Math.Sqrt(directionX * directionX + directionY * directionY);

        var minDistance = GetPreferredApproachDistance();
        if (directionLength <= minDistance) return;

        directionX /= directionLength;
        directionY /= directionLength;

        if (_entity is MonsterEntity { Rank: < EMonsterLevel.BOSS } &&
            ShouldChangeAttackPosition(directionLength, ctx))
        {
            if (TryChangeAttackPosition(target, directionLength, minDistance, ctx.Timestamp))
            {
                return;
            }
        }

        var baseRange = Math.Max(_proto.AttackRange * 0.75, 50);

        var targetDelta = new Vector2((float)(directionX * baseRange), (float)(directionY * baseRange));
        if (TryGoto(target.Position() + targetDelta, ctx.Timestamp))
        {
            return;
        }

        var stepDelta = new Vector2((float)(directionX * (directionLength - minDistance)),
            (float)(directionY * (directionLength - minDistance)));
        TryGoto(target.Position() + stepDelta, ctx.Timestamp);
    }

    private void FleeFrom(IEntity threat, TickContext ctx)
    {
        if (_entity is null) return;

        double dx = _entity.PositionX - threat.PositionX;
        double dy = _entity.PositionY - threat.PositionY;
        var dist = Math.Sqrt(dx * dx + dy * dy);
        if (dist < 1) { dx = 1; dist = 1; }

        dx /= dist;
        dy /= dist;

        TryGoto(_entity.Position() + new Vector2((float)(dx * FLEE_DISTANCE), (float)(dy * FLEE_DISTANCE)),
            ctx.Timestamp);
    }

    /// <summary>
    /// S2-02: when an idle monster has something to do again, if nothing happens to it before: its next random step.
    /// Null while it is in a fight, runs away or still remembers who hit it. The next <see cref="Update"/> counts the
    /// time in between, so the step comes when it would have come with an update on every tick.
    /// </summary>
    internal ServerTimestamp? SleepUntil(TickContext ctx)
    {
        if (_entity?.State != EEntityState.MOVING) _returning = false; // it got there
        if (Target is not null || _fleeTarget is not null || _damageMap.Count > 0) return null;
        if (IsAggressive && FindAggroTarget() is not null) return null; // the next Update takes it
        _asleepSince = ctx.Timestamp;
        return ctx.Advance(_nextMovementIn);
    }

    public void Update(TickContext ctx)
    {
        if (_entity is null || _proto is null)
        {
            return;
        }

        if (_asleepSince is { } since)
        {
            _nextMovementIn -= ctx.ElapsedSince(since) - ctx.Delta; // this tick's own is counted below, as always
            _asleepSince = null;
        }

        if (_returning && _entity.State != EEntityState.MOVING) _returning = false; // it got there

        // Coward flee takes priority over normal combat
        if (_fleeTarget is not null)
        {
            var fleeDone = _fleeUntil.HasValue && ctx.ElapsedSince(_fleeUntil.Value) > TimeSpan.FromMilliseconds(FLEE_DURATION_MS);
            var threatGone = _fleeTarget.Dead || _fleeTarget.Map != _entity.Map;
            if (fleeDone || threatGone)
            {
                _fleeTarget = null;
                _fleeUntil = null;
                TryGoto(new Vector2(_spawnX, _spawnY), ctx.Timestamp);
            }
            else if (_entity.State == EEntityState.IDLE)
            {
                FleeFrom(_fleeTarget, ctx);
            }
            return;
        }

        if (Target is not null)
        {
            var targetLost = Target.Dead || Target.Map != _entity.Map;
            var tooLong = false;

            if (!targetLost && GIVE_UP_DISTANCE <= MathUtils.Distance(_entity.PositionX, _entity.PositionY,
                    Target.PositionX, Target.PositionY))
            {
                targetLost = true;
            }

            if (!targetLost && _lastAttackTime.HasValue)
            {
                if (ctx.ElapsedSince(_lastAttackTime.Value) > TimeSpan.FromMilliseconds(RETURN_TIMEOUT_MS))
                {
                    if (_proto.AttackRange < _entity.DistanceTo(Target))
                    {
                        targetLost = true;
                        tooLong = true;
                    }

                    if (!targetLost)
                    {
                        if (RETURN_DISTANCE <= MathUtils.Distance(_entity.PositionX, _entity.PositionY,
                                _lastAttackX, _lastAttackY))
                        {
                            targetLost = true;
                            tooLong = true;
                        }
                    }
                }
            }

            if (targetLost)
            {
                // TODO: (but not here) restore aggro if mob is from metin stone and stone is attacked again
                // Switch to next target if available
                _damageMap.Remove(Target.Vid);
                Target = NextTarget();

                if (Target is null)
                {
                    _lastAttackTime = null;
                    ResetChangeAttackPositionTimer(ctx);
                    // not for a target that died or left, or one out of the sight: the next one in it is a target
                    _returning = TryGoto(new Vector2(_spawnX, _spawnY), ctx.Timestamp) && tooLong &&
                                 _entity.State == EEntityState.MOVING;
                }
            }

            if (Target is not null)
            {
                if (_entity.State == EEntityState.MOVING)
                {
                    // Check if current movement goal is in attack range of our target
                    var movementDistance = MathUtils.Distance(_entity.TargetPositionX, _entity.TargetPositionY,
                        Target.PositionX, Target.PositionY);
                    if (movementDistance > _proto.AttackRange)
                    {
                        MoveTo(Target, ctx);
                    }
                }
                else
                {
                    // Check if we can potentially attack or not
                    if (_proto.AttackRange < _entity.DistanceTo(Target))
                    {
                        MoveTo(Target, ctx);
                    }
                    else
                    {
                        _attackCooldown -= ctx.Delta;
                        if (_attackCooldown <= TimeSpan.Zero)
                        {
                            Attack(Target, ctx);
                            _attackCooldown += TimeSpan.FromSeconds(2); // todo use attack speed
                        }
                    }
                }
            }
        }

        // the random step only with no target, as the original's StateIdle: in a fight it walked off from the one
        // hitting it every 10-20 s, out of the reach of the hits
        if (Target is null && _entity.State == EEntityState.IDLE)
        {
            _nextMovementIn -= ctx.Delta;

            if (_nextMovementIn <= TimeSpan.Zero)
            {
                // Move to random location
                MoveToRandomLocation(ctx.Timestamp);
                CalculateNextMovement();
            }
        }

        // the end of every update that runs, as a monster that is not asleep (Map.UpdateView does it for the ones
        // that are): the player that came near, or the monster that walked to it. One it just gave up on is not
        // taken again at once: it is out of the sight, or the monster is going home (_returning)
        if (Target is null && IsAggressive)
        {
            var seen = FindAggroTarget();
            if (seen is not null) Aggro(seen);
        }
    }

    /// <summary>
    /// A target taken by sight, with no hit before: the time and the place the two rules of Update (15 s without a
    /// hit with the target out of reach, 5000 from where the last one was) count from
    /// </summary>
    private void Aggro(IEntity player)
    {
        if (_entity?.Map is not Map map) return;
        _lastAttackTime = map.Clock.Now;
        _lastAttackX = _entity.PositionX;
        _lastAttackY = _entity.PositionY;
        Target = player;
    }

    /// <summary>
    /// Sends the entity to <paramref name="destination"/> when it is a place it can walk to. A destination off the
    /// map (negative included) is refused like a blocked one, as the original's IsMovablePosition does.
    /// </summary>
    private bool TryGoto(Vector2 destination, ServerTimestamp startAt)
    {
        if (_entity is null)
        {
            return false;
        }

        // checked before any uint conversion: Coordinates throws on a negative value
        if (!(destination.X >= 0 && destination.Y >= 0 && destination.X <= int.MaxValue && destination.Y <= int.MaxValue))
        {
            return false;
        }

        var target = new Coordinates((uint)destination.X, (uint)destination.Y);

        if (_entity.Map is { } map && !map.IsPositionInside((int)target.X, (int)target.Y))
        {
            return false;
        }

        if (_entity.Map is not Map localMap)
        {
            _entity.Goto((int)target.X, (int)target.Y, startAt);
            return true;
        }

        if (localMap.IsAttr(target, EMapAttributes.BLOCK | EMapAttributes.OBJECT))
        {
            return false;
        }

        if (_entity.IsAttrOnStraightPathTo(target, EMapAttributes.BLOCK | EMapAttributes.OBJECT))
        {
            return false;
        }

        _entity.Goto((int)target.X, (int)target.Y, startAt);
        return true;
    }

    private bool TryChangeAttackPosition(IEntity target, double currentDistance, double approachDistance,
        ServerTimestamp now)
    {
        if (_entity is null)
        {
            return false;
        }

        _lastChangeAttackPositionTime = now;

        var rotationFromTarget = MathUtils.Rotation(_entity.PositionX - target.PositionX,
            _entity.PositionY - target.PositionY);

        for (var attempt = 0; attempt < MAX_POSITION_ATTEMPTS; attempt++)
        {
            double angle;
            if (currentDistance < 500.0)
            {
                // apply a slight rotation by summing two random numbers (statistically they should be close)
                angle = rotationFromTarget + _random.Next(-90, 91) +
                        _random.Next(-90, 91);
            }
            else
            {
                angle = _random.Next(0, 360);
            }

            var (angleDx, angleDy) = MathUtils.GetDeltaByDegree(angle);
            var delta = new Vector2((float)(approachDistance * angleDx), (float)(approachDistance * angleDy));

            if (TryGoto(target.Position() + delta, now))
            {
                return true;
            }
        }

        return false;
    }

    private bool ShouldChangeAttackPosition(double currentDistance, TickContext ctx)
    {
        if (_entity is not MonsterEntity mob)
        {
            return true;
        }

        TimeSpan changeInterval;
        if (currentDistance > CHANGE_ATTACK_POSITION_DISTANCE + mob.Proto.AttackRange)
        {
            changeInterval = TimeSpan.FromMilliseconds(CHANGE_ATTACK_POSITION_TIME_FAR_MS);
        }
        else
        {
            changeInterval = TimeSpan.FromMilliseconds(CHANGE_ATTACK_POSITION_TIME_NEAR_MS);
        }

        return ctx.ElapsedSince(_lastChangeAttackPositionTime) > changeInterval;
    }

    private double GetPreferredApproachDistance()
    {
        if (_proto is null)
        {
            return 0;
        }

        var multiplier = _proto.BattleType switch
        {
            EBattleType.RANGE
                or EBattleType.MAGIC =>
                PREFERRED_ATTACK_RANGE_PERCENTAGE_RANGED, // archers and wizards attack from 80% of their range
            _ => PREFERRED_ATTACK_RANGE_PERCENTAGE
        };
        return _proto.AttackRange * multiplier;
    }

    private void ResetChangeAttackPositionTimer(TickContext ctx)
    {
        _lastChangeAttackPositionTime =
            ctx.Rewind(TimeSpan.FromMilliseconds(CHANGE_ATTACK_POSITION_TIME_NEAR_MS));
    }

    private void Attack(IEntity victim, TickContext ctx)
    {
        if (_entity is not MonsterEntity monster)
        {
            return;
        }

        monster.Rotation =
            (float)MathUtils.Rotation(victim.PositionX - monster.PositionX, victim.PositionY - monster.PositionY);

        monster.Attack(victim);

        // Send attack packet
        var packet = new CharacterMoveOut
        {
            MovementType = CharacterMovementType.ATTACK,
            Rotation = (byte)(monster.Rotation / 5),
            Vid = monster.Vid,
            PositionX = monster.PositionX,
            PositionY = monster.PositionY,
            Time = (uint)ctx.TotalElapsed.TotalMilliseconds
        };
        foreach (var entity in monster.NearbyEntities)
        {
            if (entity is PlayerEntity player)
            {
                player.Connection.Send(packet);
            }
        }
    }

    private IEntity? NextTarget()
    {
        if (_entity is null) return null;

        IEntity? target = null;
        uint maxDamage = 0;
        foreach (var (vid, damage) in _damageMap)
        {
            if (damage > maxDamage)
            {
                var attacker = _entity.Map?.GetEntity(vid);
                if (attacker is not null)
                {
                    target = attacker;
                    maxDamage = damage;
                }
            }
        }

        return target;
    }

    public void TookDamage(IEntity attacker, uint damage)
    {
        ArgumentNullException.ThrowIfNull(attacker);
        if (_entity is null) return;

        if (IsCoward)
        {
            _fleeTarget = attacker;
            _fleeUntil = (_entity.Map as Map)!.Clock.Now;
            Target = null; // which also wakes it, to run
            return;
        }

        _returning = false;
        _lastAttackTime = (_entity.Map as Map)!.Clock.Now;
        _lastAttackX = _entity.PositionX;
        _lastAttackY = _entity.PositionY;

        if (!_damageMap.TryAdd(attacker.Vid, damage))
        {
            _damageMap[attacker.Vid] += damage;
        }

        // Check if target has to be changed
        // TODO: track aggro separately, apply attack-type multipliers, delay swaps
        if (Target?.Map != _entity.Map)
        {
            Target = attacker;
            return;
        }

        if (Target is null) return;
        if (Target.Vid == attacker.Vid)
        {
            return;
        }

        if (_damageMap[Target.Vid] < _damageMap[attacker.Vid])
        {
            Target = attacker;
        }
    }

    /// <summary>
    /// The first living player of its view inside the aggressive sight of the mob_proto, when it has nobody to fight.
    /// The sight stays under the distance a chase is given up at, or it would take the target back and give it up
    /// again on every tick.
    /// </summary>
    private IEntity? FindAggroTarget()
    {
        if (_entity is null || _proto is null || Target is not null || _fleeTarget is not null || _returning)
        {
            return null;
        }

        foreach (var candidate in _entity.NearbyEntities)
        {
            if (IsInAggressiveSight(candidate)) return candidate;
        }

        return null;
    }

    private bool IsInAggressiveSight(IEntity entity)
    {
        if (_entity is null || _proto is null || entity is not IPlayerEntity || entity.Dead) return false;

        // TODO: respect stealth/invisibility affects
        var sight = Math.Min(_proto.AggressiveSight == 0 ? DEFAULT_AGGRESSIVE_SIGHT : _proto.AggressiveSight,
            GIVE_UP_DISTANCE - 1);
        long dx = entity.PositionX - _entity.PositionX, dy = entity.PositionY - _entity.PositionY;
        return dx * dx + dy * dy <= sight * sight;
    }

    public void OnNewNearbyEntity(IEntity entity) => LookAt(entity);

    /// <summary>A player appeared or moved in its view</summary>
    internal void LookAt(IEntity player)
    {
        if (IsAggressive && Target is null && _fleeTarget is null && !_returning && IsInAggressiveSight(player))
        {
            Aggro(player);
        }
    }
}
