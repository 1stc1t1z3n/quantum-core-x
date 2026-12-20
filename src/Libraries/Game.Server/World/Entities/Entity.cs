using QuantumCore.API;
using QuantumCore.API.Core.Timekeeping;
using QuantumCore.API.Core.Utils;
using QuantumCore.API.Game.Types;
using QuantumCore.API.Game.Types.Combat;
using QuantumCore.API.Game.Types.Entities;
using QuantumCore.API.Game.World;
using QuantumCore.API.Packets;
using QuantumCore.Core.Constants;
using QuantumCore.Core.Utils;
using QuantumCore.Game.Extensions;


// the DI's Random: SecureRandom (crypto) in production, a seeded one in tests (S1-81)
#pragma warning disable CA5394
namespace QuantumCore.Game.World.Entities;

public abstract class Entity : IEntity
{
    private readonly IAnimationManager _animationManager;
    public uint Vid { get; }
    public EEmpire Empire { get; private protected set; }
    public abstract EEntityType Type { get; }
    public uint EntityClass { get; protected set; }
    public EEntityState State { get; protected set; }
    public virtual IEntity? Target { get; set; }

    public int PositionX
    {
        get => _positionX;
        set
        {
            _positionChanged = _positionChanged || _positionX != value;
            _positionX = value;
        }
    }

    public int PositionY
    {
        get => _positionY;
        set
        {
            _positionChanged = _positionChanged || _positionY != value;
            _positionY = value;
        }
    }

    public float Rotation
    {
        get => _rotation;
        set => _rotation = value;
    }

    public bool PositionChanged
    {
        get => _positionChanged;
        set => _positionChanged = value;
    }

    public long Health { get; set; }
    public long Mana { get; set; }
    public abstract byte HealthPercentage { get; }
    public bool Dead { get; protected set; }

    public IMap? Map { get; set; }

    // QuadTree cache
    public int LastPositionX { get; set; }
    public int LastPositionY { get; set; }
    public IQuadTree? LastQuadTree { get; set; }

    // Movement related
    public ServerTimestamp MovementStart { get; private set; }
    public int TargetPositionX { get; private set; }
    public int StartPositionX { get; private set; }
    public int TargetPositionY { get; private set; }
    public int StartPositionY { get; private set; }
    public uint MovementDuration { get; private set; }
    public byte MovementSpeed { get; set; }
    public byte AttackSpeed { get; set; }

    public NearbyEntityList NearbyEntities => new(_nearbyEntities);
    private readonly List<IEntity> _nearbyEntities = new();
    public List<IPlayerEntity> TargetedBy { get; } = new();
    public const int VIEW_DISTANCE = 10000;

    private int _positionX;
    private int _positionY;
    private float _rotation;
    private bool _positionChanged;
    protected PlayerEntity? LastAttacker { get; private set; }

    /// <summary>The dice of this entity's combat rolls: the DI's one for monsters and players (S1-81).</summary>
    internal Random Random { get; set; } = SecureRandom.Instance;

    protected Entity(IAnimationManager animationManager, uint vid)
    {
        _animationManager = animationManager;
        Vid = vid;
    }

    protected abstract void OnNewNearbyEntity(IEntity entity);
    protected abstract void OnRemoveNearbyEntity(IEntity entity);
    public abstract void OnDespawn();
    public abstract void ShowEntity(IConnection connection);
    public abstract void HideEntity(IConnection connection);

    public virtual void Update(TickContext ctx)
    {
        if (State == EEntityState.MOVING)
        {
            var elapsed = ctx.ElapsedSince(MovementStart);
            var rate = MovementDuration == 0 ? 1 : elapsed.TotalMilliseconds / (float)MovementDuration;
            if (rate > 1) rate = 1;

            var x = (int)((TargetPositionX - StartPositionX) * rate + StartPositionX);
            var y = (int)((TargetPositionY - StartPositionY) * rate + StartPositionY);

            PositionX = x;
            PositionY = y;

            if (rate >= 1)
            {
                State = EEntityState.IDLE;
            }
        }
    }

    public virtual void Move(int x, int y)
    {
        if (PositionX == x && PositionY == y) return;

        PositionX = x;
        PositionY = y;
        PositionChanged = true;
    }

    public void Goto(Coordinates position, ServerTimestamp startAt) =>
        Goto((int)position.X, (int)position.Y, startAt);

    public virtual void Goto(int x, int y, ServerTimestamp startAt)
    {
        if (PositionX == x && PositionY == y) return;
        if (TargetPositionX == x && TargetPositionY == y) return;

        var animation =
            _animationManager.GetAnimation(EntityClass, AnimationType.RUN, AnimationSubType.GENERAL);

        State = EEntityState.MOVING;
        TargetPositionX = x;
        TargetPositionY = y;
        StartPositionX = PositionX;
        StartPositionY = PositionY;
        MovementStart = startAt;

        var distance = MathUtils.Distance(StartPositionX, StartPositionY, TargetPositionX, TargetPositionY);
        if (animation is null)
        {
            MovementDuration = 0;
        }
        else
        {
            var animationSpeed = -animation.AccumulationY / animation.MotionDuration;
            var i = MovementDurationPercent(MovementSpeed);

            var duration = (int)((distance / animationSpeed) * 1000) * i / 100;
            MovementDuration = (uint)duration;
        }
    }

    /// <summary>
    /// Run speed at the current <see cref="MovementSpeed"/>, in map units per ms, the same speed
    /// <see cref="Goto(int,int,ServerTimestamp)"/> moves with; null without animation data (S1-05)
    /// </summary>
    internal double? GetRunSpeedPerMs()
    {
        var animation =
            _animationManager.GetAnimation(EntityClass, AnimationType.RUN, AnimationSubType.GENERAL);
        if (animation is null || animation.MotionDuration <= 0) return null;

        var animationSpeed = -animation.AccumulationY / animation.MotionDuration;
        return RunSpeedPerMs(animationSpeed, MovementSpeed);
    }

    /// <summary>Speed in map units per ms for a run animation speed (map units per s) and a movement speed</summary>
    internal static double RunSpeedPerMs(double animationSpeed, byte movementSpeed) =>
        animationSpeed / 1000 * 100 / MovementDurationPercent(movementSpeed);

    /// <summary>Movement duration in percent of the animation's for a movement speed (100 is the animation's)</summary>
    private static int MovementDurationPercent(byte movementSpeed)
    {
        var i = 100 - movementSpeed;
        if (i > 0)
        {
            return 100 + i;
        }

        if (i < 0)
        {
            return 10000 / (100 - i);
        }

        return 100;
    }

    public virtual void Wait(int x, int y)
    {
        // todo: Verify position possibility
        PositionX = x;
        PositionY = y;
    }

    public void Stop()
    {
        State = EEntityState.IDLE;
        MovementDuration = 0;
    }

    public abstract EBattleType GetBattleType();
    public abstract int GetMinDamage();
    public abstract int GetMaxDamage();
    public abstract int GetBonusDamage();
    public abstract void AddPoint(EPoint point, int value);
    public abstract void SetPoint(EPoint point, uint value);
    public abstract uint GetPoint(EPoint point);

    public void Attack(IEntity victim)
    {
        ArgumentNullException.ThrowIfNull(victim);
        // as the original battle_is_attackable: the dead neither attack nor get attacked
        if (Dead || victim.Dead)
        {
            return;
        }

        if (this.PositionIsAttr(EMapAttributes.NON_PVP))
        {
            return;
        }

        if (victim.PositionIsAttr(EMapAttributes.NON_PVP))
        {
            return;
        }

        switch (GetBattleType())
        {
            case EBattleType.MELEE:
            case EBattleType.POWER:
            case EBattleType.TANKER:
            case EBattleType.SUPER_POWER:
            case EBattleType.SUPER_TANKER:
                // melee sort attack
                MeleeAttack(victim);
                break;
            case EBattleType.RANGE:

                RangeAttack(victim);
                break;
            case EBattleType.MAGIC:
                // todo magic attack
                break;
        }
    }

    /// <summary>
    /// Hit rate of a normal hit, 0.7 to 1.0 for the attacker minus the victim's evasion. Like the original
    /// (CalcAttackRating), the victim's part uses the victim's DX with the attacker's level: the victim's own level
    /// does not count. Kept on purpose, so the balance is the original's (docs/design/game-loop-e-balanceamento.md).
    /// </summary>
    private double AttackRating(IEntity victim)
    {
        var level = GetPoint(EPoint.LEVEL);
        var attackerRating = Math.Min(90, (GetPoint(EPoint.DX) * 4 + level * 2) / 6);
        var victimRating = Math.Min(90, (victim.GetPoint(EPoint.DX) * 4 + level * 2) / 6);
        return (attackerRating + 210.0) / 300.0 - (victimRating * 2 + 5f) / (victimRating + 95) * 3.0 / 10.0;
    }

    private void MeleeAttack(IEntity victim)
    {
        // todo verify victim is in range

        var attackRating = AttackRating(victim);

        var minDamage = GetMinDamage();
        var maxDamage = GetMaxDamage();

        var damage = Random.Next(minDamage, maxDamage + 1) * 2;
        SendDebugDamage(victim, $"{this}->{victim} Base Attack value: {damage}");
        var attack = (int)(GetPoint(EPoint.ATTACK_GRADE) + damage - GetPoint(EPoint.LEVEL) * 2);
        attack = (int)Math.Floor(attack * attackRating);
        attack += (int)GetPoint(EPoint.LEVEL) * 2 + GetBonusDamage() * 2;
        attack = (int)(attack * (100 + GetPoint(EPoint.ATTACK_BONUS) + GetPoint(EPoint.MAGIC_ATTACK_BONUS)) / 100);
        attack = CalculateAttackBonus(victim, attack);
        SendDebugDamage(victim, $"{this}->{victim} With bonus and level {attack}");

        var defence = (int)(victim.GetPoint(EPoint.DEFENCE_GRADE) * (100 + victim.GetPoint(EPoint.DEFENCE_BONUS)) /
                            100);
        SendDebugDamage(victim, $"{this}->{victim} Base defence: {defence}");
        if (this is MonsterEntity thisMonster)
        {
            attack = (int)Math.Floor(attack * thisMonster.Proto.DamageMultiply);
        }

        damage = Math.Max(0, attack - defence);
        SendDebugDamage(victim, $"{this}->{victim} Melee damage: {damage}");
        if (damage < 3)
        {
            damage = Random.Next(1, 6);
        }

        // todo reduce damage by weapon type resist

        victim.Damage(this, EDamageType.NORMAL, damage);
    }

    private void RangeAttack(IEntity victim)
    {
        // todo verify victim is in range

        var attackRating = AttackRating(victim);

        var minDamage = GetMinDamage();
        var maxDamage = GetMaxDamage();

        var damage = Random.Next(minDamage, maxDamage + 1) * 2;
        var attack = (int)(GetPoint(EPoint.ATTACK_GRADE) + damage - GetPoint(EPoint.LEVEL) * 2);
        attack = (int)Math.Floor(attack * attackRating);
        attack += (int)GetPoint(EPoint.LEVEL) * 2 + GetBonusDamage() * 2;
        attack = (int)(attack * (100 + GetPoint(EPoint.ATTACK_BONUS) + GetPoint(EPoint.MAGIC_ATTACK_BONUS)) / 100);
        attack = CalculateAttackBonus(victim, attack);

        var defence = (int)(victim.GetPoint(EPoint.DEFENCE_GRADE) * (100 + victim.GetPoint(EPoint.DEFENCE_BONUS)) /
                            100);
        if (this is MonsterEntity thisMonster)
        {
            attack = (int)Math.Floor(attack * thisMonster.Proto.DamageMultiply);
        }

        damage = Math.Max(0, attack - defence);
        if (damage < 3)
        {
            damage = Random.Next(1, 6);
        }

        // todo reduce damage by weapon type resist

        var projectile = new ProjectilePacket
        {
            TargetX = victim.PositionX, TargetY = victim.PositionY, Target = victim.Vid, Shooter = Vid
        };
        foreach (var nearby in NearbyEntities)
        {
            if (nearby is IPlayerEntity player)
            {
                player.Connection.Send(projectile);
            }
        }

        // Dodge check — ranged attacks only; victim rolls against their DODGE stat
        var dodgePct = victim.GetPoint(EPoint.DODGE);
        if (dodgePct > 0 && Random.Next(1, 101) <= dodgePct)
        {
            victim.Damage(this, EDamageType.NORMAL_RANGE, 0);
            return;
        }

        victim.Damage(this, EDamageType.NORMAL_RANGE, damage);
    }

    /// <summary>
    /// Adds bonus to the attack value for race bonus etc
    /// </summary>
    /// <param name="victim">The victim of the damage</param>
    /// <param name="attack">The current attack value</param>
    /// <returns>The new attack value with the bonus</returns>
    private static int CalculateAttackBonus(IEntity victim, int attack)
    {
        // todo implement bonus attack against animals etc...
        // todo implement bonus attack against warriors etc...
        // todo implement resist again warriors etc...
        // todo implement resist against fire etc...

        return attack;
    }

    private int CalculateExperience(uint playerLevel)
    {
        var baseExp = GetPoint(EPoint.EXPERIENCE);
        var entityLevel = GetPoint(EPoint.LEVEL);

        var percentage = ExperienceConstants.GetExperiencePercentageByLevelDifference(playerLevel, entityLevel);

        return (int)(baseExp * percentage);
    }

    private void SendDebugDamage(IEntity other, string text)
    {
        if (this is PlayerEntity thisPlayer)
        {
            thisPlayer.SendChatInfo(text);
        }

        if (other is PlayerEntity otherPlayer)
        {
            otherPlayer.SendChatInfo(text);
        }
    }

    public virtual int Damage(IEntity attacker, EDamageType damageType, int damage)
    {
        ArgumentNullException.ThrowIfNull(attacker);
        // the death (drops, XP) runs once: a corpse takes no more damage until it is despawned or respawns
        if (Dead)
        {
            return -1;
        }

        if (this.PositionIsAttr(EMapAttributes.NON_PVP))
        {
            SendDebugDamage(attacker,
                $"{attacker}->{this} Ignoring damage inside NoPvP zone -> {damage} (should never happen)");
            return -1;
        }

        if (damageType is not EDamageType.NORMAL and not EDamageType.NORMAL_RANGE)
        {
            throw new NotImplementedException();
        }

        // todo block
        // todo handle berserk, fear, blessing skill
        // todo handle reflect melee

        SendDebugDamage(attacker, $"{attacker}->{this} Base Damage: {damage}");

        var isCritical = false;
        var isPenetrate = false;

        var criticalPercentage = (int)attacker.GetPoint(EPoint.CRITICAL_PERCENTAGE);
        if (criticalPercentage > 0)
        {
            // Normal hits use the raw percentage, like the original; the soft cap (5 + (x - 10) / 4) is for skills
            var resist = (int)GetPoint(EPoint.RESIST_CRITICAL);
            criticalPercentage = Math.Max(0, criticalPercentage - resist);
            if (criticalPercentage > 0 && Random.Next(1, 101) <= (uint)criticalPercentage)
            {
                isCritical = true;
                damage *= 2;
                // todo send SE_CRITICAL effect to clients
                SendDebugDamage(attacker,
                    $"{attacker}->{this} Critical hit -> {damage} (effective% was {criticalPercentage})");
            }
        }

        var penetratePercentage = attacker.GetPoint(EPoint.PENETRATE_PERCENTAGE);
        // todo add penetrate chance from passive
        if (penetratePercentage > 0)
        {
            var resist = GetPoint(EPoint.RESIST_PENETRATE);
            penetratePercentage = resist > penetratePercentage ? 0 : penetratePercentage - resist;
            if (Random.Next(1, 101) <= penetratePercentage)
            {
                isPenetrate = true;
                damage += (int)(GetPoint(EPoint.DEFENCE_GRADE) * (100 + GetPoint(EPoint.DEFENCE_BONUS)) / 100);
                SendDebugDamage(attacker,
                    $"{attacker}->{this} Penetrate hit -> {damage} (percentage was {penetratePercentage})");
            }
        }

        // todo calculate hp steal, sp steal, hp recovery, sp recovery and mana burn

        var damageFlags = EDamageFlags.NORMAL; // 1 = normal
        if (isCritical)
        {
            damageFlags |= EDamageFlags.CRITICAL;
        }

        if (isPenetrate)
        {
            damageFlags |= EDamageFlags.PIERCING;
        }

        var victimPlayer = this as PlayerEntity;
        var attackerPlayer = attacker as PlayerEntity;
        if (victimPlayer is not null || attackerPlayer is not null)
        {
            var damageInfo = new DamageInfo();
            damageInfo.Vid = Vid;
            damageInfo.Damage = damage;
            damageInfo.DamageFlags = damageFlags;

            if (victimPlayer is not null)
            {
                victimPlayer.Connection.Send(damageInfo);
            }

            if (attackerPlayer is not null)
            {
                attackerPlayer.Connection.Send(damageInfo);
                LastAttacker = attackerPlayer;
            }
        }

        Health -= damage;
        if (victimPlayer is not null)
        {
            victimPlayer.SendPoints();
        }

        foreach (var playerEntity in TargetedBy)
        {
            playerEntity.SendTarget();
        }

        if (Health <= 0)
        {
            Die();
            if (Type != EEntityType.PLAYER && attackerPlayer is not null)
            {
                var exp = CalculateExperience(attackerPlayer.GetPoint(EPoint.LEVEL));
                attackerPlayer.AddPoint(EPoint.EXPERIENCE, exp);
                attackerPlayer.SendPoints();
            }
        }

        return damage;
    }

    public virtual void Die()
    {
        Dead = true;
    }

    public void AddNearbyEntity(IEntity entity)
    {
        _nearbyEntities.Add(entity);
        OnNewNearbyEntity(entity);
    }

    public void RemoveNearbyEntity(IEntity entity)
    {
        if (_nearbyEntities.Remove(entity))
        {
            OnRemoveNearbyEntity(entity);
        }
    }

    public void ForEachNearbyEntity(Action<IEntity> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        foreach (var entity in _nearbyEntities)
        {
            action(entity);
        }
    }
}