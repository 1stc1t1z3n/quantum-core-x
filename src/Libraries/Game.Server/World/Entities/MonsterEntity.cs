using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Core.Timekeeping;
using QuantumCore.API.Game.Types.Combat;
using QuantumCore.API.Game.Types.Entities;
using QuantumCore.API.Game.Types.Monsters;
using QuantumCore.API.Game.Types.Players;
using QuantumCore.API.Game.World;
using QuantumCore.API.Game.World.AI;
using QuantumCore.API.Packets;
using QuantumCore.Core.Utils;
using QuantumCore.Game.Extensions;
using QuantumCore.Game.Services;
using QuantumCore.Game.World.AI;

namespace QuantumCore.Game.World.Entities;

public sealed class MonsterEntity : Entity
{
    private readonly IDropProvider _dropProvider;
    private readonly ILogger _logger;
    private readonly BattleSettings? _battle;
    public override EEntityType Type => EEntityType.MONSTER;
    internal override uint ImmuneFlags => Proto.ImmuneFlag;
    public override bool IsStone => Proto.Type == EEntityType.STONE;
    public override bool IsBoss => Rank >= EMonsterLevel.BOSS;
    public override ERaceFlags? MonsterRace => (ERaceFlags)Proto.RaceFlag;
    public override int GetMobDamageRate() => _battle?.MobDamageRate ?? 100;
    public EMonsterLevel Rank => (EMonsterLevel)Proto.Rank;

    public override IEntity? Target
    {
        get { return (_behaviour as SimpleBehaviour)?.Target; }
        set
        {
            if (_behaviour is SimpleBehaviour sb)
            {
                sb.Target = value;
            }
        }
    }

    public IBehaviour? Behaviour
    {
        get { return _behaviour; }
        set
        {
            _behaviour = value;
            _behaviourInitialized = false;
            Wake();
        }
    }

    public override byte HealthPercentage
    {
        get { return (byte)(Math.Min(Math.Max(Health / (double)Proto.Hp, 0), 1) * 100); }
    }

    public MonsterData Proto { get; private set; }

    public MonsterGroup? Group { get; set; }

    private IBehaviour? _behaviour;
    private bool _behaviourInitialized;
    private ServerTimestamp? _diedAt;
    private ServerTimestamp _asleepUntil; // default: awake
    private readonly IMap _map;
    private readonly INpcTranslationManager? _npcTranslations;

    public MonsterEntity(IMonsterManager monsterManager, IDropProvider dropProvider,
        IAnimationManager animationManager,
        IServiceProvider serviceProvider,
        IMap map, ILogger logger, uint id, int x, int y, float rotation = 0)
#pragma warning disable CA1062 // validate parameters - impossible here
        : base(animationManager, map.World.GenerateVid())
#pragma warning restore CA1062
    {
        ArgumentNullException.ThrowIfNull(monsterManager);
        Random = serviceProvider.GetService<Random>() ?? SecureRandom.Instance;
        _battle = serviceProvider.GetService<BattleSettings>();
        Proto = monsterManager.GetMonster(id)
                ?? throw new InvalidOperationException(
                    $"Could not find mob proto for ID {id}. Cannot create mob entity");
        _map = map;
        _dropProvider = dropProvider;
        _logger = logger;
        PositionX = x;
        PositionY = y;
        Rotation = rotation;

        MovementSpeed = LimitPoint(Proto.MoveSpeed, MONSTER_SPEED_LIMIT);

        Health = Proto.Hp;
        EntityClass = id;

        if (Proto.Type == (byte)EEntityType.MONSTER)
        {
            // it's a monster
            _behaviour = new SimpleBehaviour(monsterManager, Random);
        }
        else if (Proto.Type == EEntityType.NPC)
        {
            _npcTranslations = serviceProvider.GetRequiredService<INpcTranslationManager>();
        }
        else if (Proto.Type == EEntityType.STONE)
        {
            _behaviour = ActivatorUtilities.CreateInstance<StoneBehaviour>(serviceProvider);
        }
    }

    /// <summary>S2-02: asleep, until something happens to it or its next random step is due</summary>
    internal bool Asleep => _asleepUntil != default;

    /// <summary>
    /// Whatever gives <see cref="Update"/> something to do before the next random step calls this: a new target, a hit,
    /// a move, the death
    /// </summary>
    internal void Wake() => _asleepUntil = default;

    public override void Update(TickContext ctx)
    {
        if (StatusActive) UpdateStatus(ctx); // poison and fire hurt a monster that is asleep too

        // most monsters of a map: standing idle, nobody to fight. All they do is wait for their next random step
        if (ctx.Timestamp < _asleepUntil) return;
        Wake();

        if (Map is null) return;
        if (Dead)
        {
            if (!_diedAt.HasValue)
            {
                _diedAt = ctx.Timestamp;
            }
            else if (ctx.ElapsedSince(_diedAt.Value) >= TimeSpan.FromSeconds(5))
            {
                Map.DespawnEntity(this);
            }
        }

        if (!_behaviourInitialized)
        {
            _behaviour?.Init(this);
            _behaviourInitialized = true;
        }

        if (!Dead && !IsStunned)
        {
            _behaviour?.Update(ctx);
        }

        base.Update(ctx);

        if (!Dead && State == EEntityState.IDLE && _behaviour is SimpleBehaviour ai)
        {
            _asleepUntil = ai.SleepUntil(ctx) ?? default;
        }
    }

    public override void Goto(int x, int y, ServerTimestamp startAt)
    {
        Rotation = (float)MathUtils.Rotation(x - PositionX, y - PositionY);

        Wake();
        base.Goto(x, y, startAt);
        if (NearbyEntities.Count == 0) return; // nobody to tell: most random steps are out of everyone's view

        // Send movement to nearby players
        var startTime = (Map as Map)!.Clock.ElapsedAt(startAt);
        var movement = new CharacterMoveOut
        {
            Vid = Vid,
            Rotation = (byte)(Rotation / 5),
            Argument = (byte)CharacterMovementType.WAIT,
            PositionX = TargetPositionX,
            PositionY = TargetPositionY,
            Time = (uint)startTime.TotalMilliseconds,
            Duration = MovementDuration
        };

        foreach (var entity in NearbyEntities)
        {
            if (entity is PlayerEntity player)
            {
                player.Connection.Send(movement);
            }
        }
    }

    public override EBattleType GetBattleType()
    {
        return Proto.BattleType;
    }

    public override int GetMinDamage()
    {
        return (int)Proto.DamageRange[0];
    }

    public override int GetMaxDamage()
    {
        return (int)Proto.DamageRange[1];
    }

    public override int GetBonusDamage()
    {
        return 0; // monster don't have bonus damage as players have from their weapon
    }

    public override int Damage(IEntity attacker, EDamageType damageType, int damage)
    {
        damage = base.Damage(attacker, damageType, damage);

        if (damage >= 0)
        {
            Behaviour?.TookDamage(attacker, (uint)damage);
            Group?.TriggerAll(attacker, this);
        }

        return damage;
    }

    public void Trigger(IEntity attacker)
    {
        Behaviour?.TookDamage(attacker, 0);
    }

    public override void AddPoint(EPoint point, int value)
    {
    }

    public override void SetPoint(EPoint point, uint value)
    {
    }

    public override uint GetPoint(EPoint point)
    {
        switch (point)
        {
            case EPoint.LEVEL:
                return Proto.Level;
            case EPoint.DX:
                return Proto.Dx;
            case EPoint.ATTACK_GRADE:
                return (uint)(Proto.Level * 2 + Proto.St * 2);
            case EPoint.DEFENCE_GRADE:
                return (uint)(Proto.Level + Proto.Ht + Proto.Defence);
            case EPoint.DEFENCE_BONUS:
            // what a skill asks of its victim: a monster has no SP and no bonus against skills
            case EPoint.MAX_SP:
            case EPoint.SKILL_DEFEND_BONUS:
                return 0;
            case EPoint.EXPERIENCE:
                return Proto.Experience;
            case EPoint.MAX_HP:
                return Proto.Hp;
            // the mob_proto resistances, in the order of both: sword, two-handed, dagger, bell, fan, bow, fire,
            // lightning, magic, wind (the 11th, poison, has no point). Signed, as the original's char cResists: a
            // negative one (more damage) comes back as its two's complement, read with (int)GetPoint
            case >= EPoint.RESIST_SWORD and <= EPoint.RESIST_WIND:
                return unchecked((uint)(sbyte)Proto.Resists.ElementAtOrDefault(point - EPoint.RESIST_SWORD));
            // what the attack bonus (CalcAttBonus) asks of a monster: it has none of them (no items, no affects)
            case >= EPoint.ATTACK_BONUS_HUMAN and <= EPoint.RESIST_SHAMAN:
            case >= EPoint.RESIST_ICE and <= EPoint.RESIST_DARK:
            case >= EPoint.ATTACK_BONUS_STONE and <= EPoint.ATTACK_BONUS_DARK:
                return 0;
        }

        // once per point: a hit reads DODGE, RESIST_CRITICAL and others of its victim, and this logged every time
        if ((uint)point < (uint)_unimplementedLogged.Length && !_unimplementedLogged[(int)point])
        {
            _unimplementedLogged[(int)point] = true;
            _logger.LogWarning("Point {Point} is not implemented on monster (logged once)", point);
        }

        return 0;
    }

    private static readonly bool[] _unimplementedLogged = new bool[256];

    public override void Die()
    {
        if (Dead)
        {
            return;
        }

        try
        {
            CalculateDrops();
        }
        catch (Exception e)
        {
            // a bad drop entry must not leave the death half done: the monster dies and the killer is rewarded anyway
            _logger.LogError(e, "Drops of monster {Monster} failed", Proto.Id);
        }

        Wake();
        base.Die();

        var dead = new CharacterDead { Vid = Vid };
        foreach (var entity in NearbyEntities)
        {
            if (entity is PlayerEntity player)
            {
                player.Connection.Send(dead);
            }
        }
    }

    private void CalculateDrops()
    {
        // no drops if no killer
        if (LastAttacker is null) return;

        var drops = new List<ItemInstance>();

        var (delta, range) = _dropProvider.CalculateDropPercentages(LastAttacker, this);

        // Common drops (common_drop_item.txt)
        drops.AddRange(_dropProvider.CalculateCommonDropItems(LastAttacker, this, delta, range));

        // Drop Item Group (mob_drop_item.txt)
        drops.AddRange(_dropProvider.CalculateDropItemGroupItems(this, delta, range));

        // Mob Drop Item Group (mob_drop_item.txt)
        drops.AddRange(_dropProvider.CalculateMobDropItemGroupItems(LastAttacker, this, delta, range));

        // Level drops (mob_drop_item.txt)
        drops.AddRange(_dropProvider.CalculateLevelDropItems(LastAttacker, this, delta, range));

        // Etc item drops (etc_drop_item.txt)
        drops.AddRange(_dropProvider.CalculateEtcDropItems(this, delta, range));

        if (IsStone)
        {
            // Spirit stone drops
            drops.AddRange(_dropProvider.CalculateMetinDropItems(this, delta, range));
        }

        // todo:
        // - horse riding skill drops
        // - quest item drops
        // - event item drops

        // Finally, drop the items
        foreach (var drop in drops)
        {
            // todo: if drop is yang, adjust the amount in function below instead of '1'
            // Like the original: the killer owns item drops for a while; monster gold has no owner.
            _map.AddGroundItem(drop, PositionX, PositionY, 1, drop.ItemId == 1 ? null : LastAttacker.Name);
        }

        // Gold (the original's RewardGold): piles around the monster without an owner, like the original
        var gold = _dropProvider.CalculateGoldDrops(LastAttacker, this);
        foreach (var pile in gold.IsDefault ? [] : gold)
        {
            _map.AddGroundItem(pile.Item, PositionX + pile.OffsetX, PositionY + pile.OffsetY, pile.Amount);
        }
    }

    /// <summary>A player moved or came back to life in its view: a monster standing still would not notice</summary>
    internal void LookAt(IEntity player) => (_behaviour as SimpleBehaviour)?.LookAt(player);

    protected override void OnNewNearbyEntity(IEntity entity)
    {
        _behaviour?.OnNewNearbyEntity(entity);
    }

    protected override void OnRemoveNearbyEntity(IEntity entity)
    {
    }

    public override void OnDespawn()
    {
        if (Group is not null)
        {
            Group.Monsters.Remove(this);
            if (Group.Monsters.Count == 0)
            {
                (Map as Map)?.EnqueueGroupRespawn(Group);
            }
        }
    }

    public override void ShowEntity(IConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (Dead)
        {
            return; // no need to send dead entities to new players
        }

        connection.Send(new SpawnCharacter
        {
            Vid = Vid,
            Level = Proto.Level,
            AiFlag = (uint)Proto.AiFlag,
            CharacterType = (EEntityType)Proto.Type,
            Angle = Rotation,
            PositionX = PositionX,
            PositionY = PositionY,
            Class = (ushort)Proto.Id,
            MoveSpeed = LimitPoint(Proto.MoveSpeed, MONSTER_SPEED_LIMIT),
            AttackSpeed = LimitPoint(Proto.AttackSpeed, MONSTER_SPEED_LIMIT)
        });

        if (Proto.Type == EEntityType.NPC)
        {
            var locale = (connection as IGameConnection)?.Locale ?? "en";
            var name = _npcTranslations?.GetName(Proto.Id, locale) ?? Proto.TranslatedName;

            connection.Send(new CharacterInfo
            {
                Vid = Vid, Empire = Proto.Empire, Level = 0, Name = name
            });
        }
    }

    public override void HideEntity(IConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        connection.Send(new RemoveCharacter { Vid = Vid });
    }


    public override string ToString()
    {
        return $"{Proto.TranslatedName.Trim((char)0x00)} ({Proto.Id})";
    }
}