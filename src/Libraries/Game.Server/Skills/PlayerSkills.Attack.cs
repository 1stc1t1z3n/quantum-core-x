using System.Buffers.Binary;
using Microsoft.Extensions.Logging;
using QuantumCore.API.Packets;
using QuantumCore.Game.World;
using QuantumCore.API.Core.Models;
using QuantumCore.Game.Persistence;
using QuantumCore.API.Extensions;
using QuantumCore.API;
using QuantumCore.API.Game.Types;
using QuantumCore.API.Game.Types.Combat;
using QuantumCore.API.Game.Types.Entities;
using QuantumCore.API.Game.Types.Items;
using QuantumCore.API.Game.Types.Monsters;
using QuantumCore.API.Game.Types.Skills;
using QuantumCore.API.Game.World;
using QuantumCore.Core.Utils;
using QuantumCore.Game.Extensions;
using QuantumCore.Game.World.Entities;

#pragma warning disable CA5394 // the DI's Random: SecureRandom (crypto) in production, a fixed one in tests (S1-81)

namespace QuantumCore.Game.Skills;

/// <summary>
/// The damage of the attack skills. The server decides everything: a skill hits only after it was used (the cast pays,
/// waits and says how many hits it allows), only the victims it can reach, and every number comes from the table's
/// formulas, parsed once (<see cref="SkillProgram"/>), and from the points of the two sides.
/// </summary>
public partial class PlayerSkills
{
    private const ESkillFlags DamageFlags = ESkillFlags.ATTACK | ESkillFlags.USE_MELEE_DAMAGE | ESkillFlags.USE_MAGIC_DAMAGE;

    /// <summary>
    /// A running wait is saved as a row of the affects (this plus the skill's number, the seconds left), which the
    /// client never sees: <see cref="PlayerEntity.RestoreAffects"/> hands it back here
    /// </summary>
    internal const uint CooldownRowBase = 0x10000;

    /// <summary>Adds a row for each wait still over <see cref="SkillsOptions.CooldownSaveSeconds"/> seconds</summary>
    internal void AppendCooldowns(List<AffectData> rows)
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var (skill, expiry) in _cooldownExpiry)
        {
            var left = (int)Math.Ceiling((expiry - now).TotalSeconds);
            if (left > _skillsOptions.CooldownSaveSeconds) rows.Add(new AffectData(CooldownRowBase + (uint)skill, 0, 0, 0, left, 0));
        }
    }

    /// <summary>A wait saved at the last logout goes on from what was left; one for a skill that does not exist is dropped</summary>
    internal void RestoreCooldown(uint skill, int seconds)
    {
        if (skill is 0 or > byte.MaxValue || seconds <= 0) return;
        _cooldownExpiry[(ESkill)skill] = DateTimeOffset.UtcNow.AddSeconds(Math.Min(seconds, 3600));
    }

    private readonly Dictionary<ESkill, SkillCast> _casts = new();
    private readonly List<Entity> _victims = new(16);
    private double _lastSkillMs = double.NegativeInfinity;

    /// <summary>The last use of an attack skill: what its hits may still do</summary>
    internal sealed class SkillCast
    {
        private readonly List<(uint Vid, int Count)> _targets = new(8);

        public SkillData Proto { get; private set; } = null!;
        public double K { get; private set; }
        public bool GrandMaster { get; private set; }

        /// <summary>The server clock (ms) after which the cast's hits do not count; 0: they never end</summary>
        public double ExpiresMs { get; private set; }

        /// <summary>Hits it may still land, over every victim</summary>
        public int HitsLeft { get; set; }

        /// <summary>The victim the skill was aimed at: the others take the table's lower share</summary>
        public uint MainVid { get; set; }

        public bool Used { get; private set; }

        /// <summary>The victims of the chain lightning struck so far, and how many it may still strike</summary>
        public int Chain { get; set; }

        public int ChainMax { get; set; }

        /// <summary>Which use of the skill this is: what a use left for later ends when the skill is used again</summary>
        public int Use { get; private set; }

        public bool Has(uint vid)
        {
            foreach (var (target, _) in _targets)
            {
                if (target == vid) return true;
            }

            return false;
        }

        /// <summary>The most different victims; a hit on one more is refused</summary>
        private int _maxTargets = int.MaxValue;

        public void Start(SkillData proto, double k, bool grandMaster, double expiresMs, uint mainVid, int hits,
            int maxTargets)
        {
            _maxTargets = maxTargets;
            Proto = proto;
            K = k;
            GrandMaster = grandMaster;
            ExpiresMs = expiresMs;
            HitsLeft = proto.MaxHit > 0 ? proto.MaxHit : hits; // never unlimited
            MainVid = mainVid;
            Used = true;
            Chain = 0;
            ChainMax = 0;
            Use++;
            _targets.Clear();
        }

        /// <summary>A use that comes before the cooldown ended allows no more hits (the original's anti-abuse)</summary>
        public void Stop() => HitsLeft = 0;

        /// <summary>Counts an attack packet on <paramref name="vid"/>; false past <paramref name="max"/> of them</summary>
        public bool CountTarget(uint vid, int max)
        {
            for (var i = 0; i < _targets.Count; i++)
            {
                if (_targets[i].Vid != vid) continue;
                if (_targets[i].Count >= max) return false;
                _targets[i] = (vid, _targets[i].Count + 1);
                return true;
            }

            if (_targets.Count >= _maxTargets) return false;
            _targets.Add((vid, 1));
            return true;
        }
    }

    /// <summary>
    /// The skills the client fires with a shot (the Shoot packet) and not with an attack packet, as the original
    /// tells them: the archer's (each also spends an arrow) and the magic ones that fly
    /// </summary>
    private static bool IsShotSkill(ESkill skill) => skill is ESkill.REPETITIVE_SHOT or ESkill.ARROW_SHOWER
        or ESkill.FIRE_ARROW or ESkill.POISON_ARROW or ESkill.HORSE_WILD_ATTACK_RANGE or ESkill.DARK_STRIKE
        or ESkill.SPIRIT_STRIKE or ESkill.FLYING_TALISMAN or ESkill.LIGHTNING_THROW or ESkill.SWORD_STRIKE
        or ESkill.POISONOUS_CLOUD or ESkill.DARK_ORB or ESkill.DISPEL or ESkill.LIGHTNING_CLAW;

    private static bool UsesArrow(ESkill skill) => skill is ESkill.REPETITIVE_SHOT or ESkill.ARROW_SHOWER
        or ESkill.FIRE_ARROW or ESkill.POISON_ARROW or ESkill.HORSE_WILD_ATTACK_RANGE;

    /// <summary>The skills that hit around the one who uses them, with no packet of their own: they never use an attack packet</summary>
    private static bool HitsAtOnce(SkillData proto) =>
        (proto.Flags & ESkillFlags.SELF_ONLY) != 0 && (proto.Flags & DamageFlags) != 0;

    /// <summary>
    /// The skill was just used (paid, cooldown running): opens its cast, so its hits can follow. A skill that hits
    /// around the one who used it hits now.
    /// </summary>
    internal void OpenCast(ESkill skillId, SkillData proto, int level, bool grandMaster, int cooldownMs, uint target)
    {
        if ((proto.Flags & DamageFlags) == 0) return;

        if (!_casts.TryGetValue(skillId, out var cast)) _casts[skillId] = cast = new SkillCast();
        var now = _player.ClockMs;
        _lastSkillMs = now;
        cast.Start(proto, SkillFormula.ClassSkillK(level, proto.MaxLevel), grandMaster,
            cooldownMs > 0 ? now + cooldownMs : 0, (proto.Flags & ESkillFlags.SELF_ONLY) != 0 ? _player.Vid : target,
            Math.Max(1, _skillsOptions.DefaultMaxHit), Math.Max(1, _skillsOptions.MaxTargetsPerCast));
        if (skillId == ESkill.LIGHTNING_CLAW) cast.ChainMax = ChainCount(level);

        if (HitsAtOnce(proto)) HitAround(cast, _player, _player);
    }

    /// <summary>How many victims the chain lightning of this skill level strikes: the count of the highest step reached</summary>
    private int ChainCount(int level)
    {
        var best = -1;
        var count = 0;
        foreach (var (from, victims) in _skillsOptions.ChainLightningSteps)
        {
            if (from <= level && from > best)
            {
                best = from;
                count = victims;
            }
        }

        return count;
    }

    private long _muyeongEvent = -1;

    /// <summary>
    /// The Muyeong is on: from now on, after a first short wait and then every few seconds, it hits one victim of the
    /// ones around its user (chosen at random among those it may hurt), with no attack packet and no wait of its own.
    /// It ends with its affect: used again, out of SP or time, or its user gone.
    /// </summary>
    private void StartMuyeong(SkillData proto, int level, bool grandMaster)
    {
        if (_muyeongEvent >= 0) _player.Events.CancelEvent(_muyeongEvent);
        var interval = TimeSpan.FromMilliseconds(Math.Max(100, _skillsOptions.MuyeongPulseMs));
        _muyeongEvent = _player.Events.EnqueueEvent(() =>
        {
            if (_player.Map is null || _player.Dead || !_player.HasAffect((uint)ESkill.FLAME_SPIRIT))
            {
                _muyeongEvent = -1;
                return TimeSpan.Zero;
            }

            StrikeOnItsOwn(proto, level, grandMaster);
            return interval;
        }, TimeSpan.FromMilliseconds(Math.Max(100, _skillsOptions.MuyeongFirstPulseMs)));
    }

    private void StrikeOnItsOwn(SkillData proto, int level, bool grandMaster)
    {
        var range = (long)_skillsOptions.MuyeongRange;
        _victims.Clear();
        foreach (var other in _player.NearbyEntities)
        {
            if (other is Entity entity && entity != _player && _player.CanHurt(entity) &&
                MathUtils.DistanceApprox(entity.PositionX - _player.PositionX, entity.PositionY - _player.PositionY) <= range)
            {
                _victims.Add(entity);
            }
        }

        var victim = _victims.Count == 0 ? null : _victims[_player.Random.Next(_victims.Count)];
        _victims.Clear();
        if (victim is null) return;

        // each strike has the budget of a new cast: it is the skill's own, not the user's attack
        var lastSkill = _lastSkillMs;
        OpenCast(ESkill.FLAME_SPIRIT, proto, level, grandMaster, 0, victim.Vid);
        _lastSkillMs = lastSkill; // nobody pressed a key: the time for the packets of another skill does not start again
        HitAround(_casts[ESkill.FLAME_SPIRIT], victim, victim);
    }

    /// <summary>
    /// A hit of <paramref name="skillId"/> on <paramref name="victim"/>, from an attack packet or a shot: false if
    /// nothing was done. Refused, with nothing counted, when the skill was not used, its cast ended or has no hits
    /// left, the packet is of the wrong kind for the skill, the victim is out of the skill's reach or may not be hurt.
    /// Past those checks every victim hit, the one of the packet or shot and the ones around it, takes a hit of the
    /// cast's budget and one of <see cref="SkillsOptions.HitsPerTarget"/> (1 by default) on that victim, and a cast
    /// reaches <see cref="SkillsOptions.MaxTargetsPerCast"/> victims at most.
    /// </summary>
    internal bool HitWithSkill(ESkill skillId, IEntity victim, bool byShot)
    {
        ArgumentNullException.ThrowIfNull(victim);
        if (_skillManager.GetSkill(skillId) is not { } proto || (proto.Flags & DamageFlags) == 0 ||
            proto.Type == ESkillCategoryType.PASSIVE_SKILLS)
        {
            return false;
        }

        if (_player.CannotUseSkills || (int)GetSkillLevel(skillId) == 0 ||
            !_casts.TryGetValue(skillId, out var cast) || !cast.Used || cast.HitsLeft == 0 ||
            IsShotSkill(skillId) != byShot || HitsAtOnce(proto) || IsChargeSkill(skillId) ||
            skillId == ESkill.FLAME_SPIRIT)
        {
            return false;
        }

        var now = _player.ClockMs;
        if (_skillsOptions.CastWindowMs > 0 && now - _lastSkillMs > _skillsOptions.CastWindowMs) return false;
        if (cast.ExpiresMs > 0 && now > cast.ExpiresMs) return false;

        // each target of a shot is the one the skill was used on, for the share of the victims around it
        if (byShot) cast.MainVid = victim.Vid;

        if (!_player.CanHurt(victim) || !_player.AcceptSkillTarget(proto, victim)) return false;

        ItemInstance? arrows = null;
        if (byShot && UsesArrow(skillId) && !_player.TryGetBowAndArrows(out _, out _, out arrows)) return false;

        var hit = HitAround(cast, (Entity)victim, victim);
        if (hit && arrows is not null) _player.SpendArrow(arrows);
        return hit;
    }

    /// <summary>
    /// The skill's damage on <paramref name="center"/>, and on everyone of its splash range around it for a skill that
    /// splashes. Each victim takes one of the cast's hits; none left, no more victims.
    /// </summary>
    private bool HitAround(SkillCast cast, Entity center, IEntity mainTarget)
    {
        var proto = cast.Proto;
        if (SkillProgram.For(proto).Point is null)
        {
            if (_logger.IsEnabled(LogLevel.Warning)) _logger.LogWarning("Skill {Skill} has a formula that does not parse", proto.Id);
            return false;
        }

        var any = false;
        if ((proto.Flags & ESkillFlags.SPLASH) == 0)
        {
            return center != _player && HitOne(cast, center, mainTarget.Vid == cast.MainVid);
        }

        // the victims first: a hit that kills changes the lists the loop would read
        _victims.Clear();
        if (center != _player) _victims.Add(center);
        var range = (long)proto.SplashRange;
        foreach (var other in _player.NearbyEntities) // the ones the user sees: a monster has no list of its own
        {
            if (other is not Entity entity || entity == _player || entity == center) continue;
            if (MathUtils.DistanceApprox(entity.PositionX - center.PositionX, entity.PositionY - center.PositionY) <= range)
            {
                _victims.Add(entity);
            }
        }

        for (var i = 0; i < _victims.Count && cast.HitsLeft > 0; i++)
        {
            var victim = _victims[i];
            if (victim != center && !_player.CanHurt(victim)) continue;
            any |= HitOne(cast, victim, victim.Vid == cast.MainVid);
        }

        _victims.Clear();
        return any;
    }

    /// <summary>
    /// The chain lightning leaps on: shortly after a victim was struck, one more is looked for around it (the ones the
    /// user sees, close to it, that it may hurt and that were not struck yet; one of them at random) and takes the next,
    /// weaker hit. The leaps are the cast's own: they count its budget, but need no packet.
    /// </summary>
    private void ChainFrom(SkillCast cast, Entity from)
    {
        cast.Chain++;
        var use = cast.Use;
        var delay = TimeSpan.FromMilliseconds(Math.Max(1, _skillsOptions.ChainLightningDelayMs));
        _player.Events.EnqueueEvent(() =>
        {
            if (cast.Use != use || cast.HitsLeft <= 0 || _player.Map is null || _player.Dead || from.Map != _player.Map)
            {
                return TimeSpan.Zero;
            }

            var range = (long)_skillsOptions.ChainLightningRange;
            _victims.Clear();
            foreach (var other in _player.NearbyEntities)
            {
                if (other is Entity entity && entity != _player && !cast.Has(entity.Vid) && _player.CanHurt(entity) &&
                    MathUtils.DistanceApprox(entity.PositionX - from.PositionX, entity.PositionY - from.PositionY) <= range)
                {
                    _victims.Add(entity);
                }
            }

            var next = _victims.Count == 0 ? null : _victims[_player.Random.Next(_victims.Count)];
            _victims.Clear();
            if (next is not null) HitOne(cast, next, false);
            return TimeSpan.Zero;
        }, delay);
    }

    /// <summary>One victim: takes a hit of the cast, the damage, and what the skill leaves on it</summary>
    private bool HitOne(SkillCast cast, Entity victim, bool main)
    {
        var proto = cast.Proto;
        var program = SkillProgram.For(proto);
        var flags = proto.Flags;
        var player = _player;
        var random = player.Random;
        if (victim.Dead || program.Point is null) return false;

        // the budget over all, and the packets on this victim and the victims of the cast: also the ones around the
        // victim of a packet (the cast's count, not the packet's)
        if (cast.HitsLeft <= 0 ||
            !cast.CountTarget(victim.Vid, _skillsOptions.HitsPerTarget.GetValueOrDefault((byte)proto.Id, 1)))
        {
            return false;
        }

        cast.HitsLeft--;

        var variables = BuildVariables(cast.K) with
        {
            MaxHp = victim.GetPoint(EPoint.MAX_HP), MaxSp = victim.GetPoint(EPoint.MAX_SP), Atk = 0, Chain = cast.Chain
        };

        // the table says by how much the hit pierces the defence or the victim's evasion
        var ignoreDefence = (flags & ESkillFlags.PENETRATE) != 0 && RollsWithin(program.Point2, variables, 100);
        var ignoreRating = (flags & ESkillFlags.IGNORE_TARGET_RATING) != 0 && RollsWithin(program.Point2, variables, 100);

        var weapon = player.WornWeapon();
        double wep = 0, magicWep = 0;
        if (weapon is not null && weapon.IsType(EItemType.WEAPON))
        {
            wep = Between(random, weapon.Values[3], weapon.Values[4]) + weapon.Values[5];
            magicWep = Between(random, weapon.Values[1], weapon.Values[2]) + weapon.Values[5];
        }

        variables = variables with { Ar = player.AttackRating(victim, ignoreRating), Wep = wep, Mwep = magicWep };
        if ((flags & ESkillFlags.USE_MELEE_DAMAGE) != 0)
        {
            variables = variables with { Atk = CanHitInMelee(weapon) ? player.MeleeSkillBase(victim, ignoreRating) : 0 };
        }
        else if ((flags & ESkillFlags.USE_ARROW_DAMAGE) != 0)
        {
            variables = variables with
            {
                Atk = player.TryGetBowAndArrows(out var bow, out var arrow, out _)
                    ? player.SkillArrowDamage(victim, bow, arrow)
                    : 0
            };
        }

        var formula = cast.GrandMaster ? program.Master : program.Point;
        if (formula is null || !formula.TryEvaluate(variables, random, out var amount)) return false;

        var damage = -(int)amount;
        damage = ProfessionAdjust(proto, damage, victim, weapon);
        damage = SkillDamage.BattleDamage(damage, random);
        if (program.SplashAdjust is { } adjust && adjust.TryEvaluate(variables, random, out var share))
        {
            damage = SkillDamage.Around(damage, main, share);
        }

        damage = Mitigate(proto, damage, victim, weapon, ignoreDefence);
        damage = Entity.SkillElementResist(damage, flags, victim);

        var type = proto.SkillType switch
        {
            ESkillType.MELEE => EDamageType.MELEE,
            ESkillType.RANGE => EDamageType.RANGE,
            ESkillType.MAGIC => EDamageType.MAGIC,
            _ => EDamageType.NONE
        };
        if ((flags & ESkillFlags.COMPUTE_MAGIC_DAMAGE) != 0) type = EDamageType.MAGIC;

        var dealt = victim.Damage(player, type, damage);
        if (dealt < 0) return true; // refused (a zone, a duel): the hit was spent

        Absorb(flags, program, variables, dealt);
        if (!victim.Dead) Afflict(cast, program, variables, victim, main);
        if (proto.Id == ESkill.LIGHTNING_CLAW && cast.Chain < cast.ChainMax) ChainFrom(cast, victim);
        return true;
    }

    /// <summary>Whether a melee skill's attack has anything to hit with: bare hands or a weapon that fights close</summary>
    private static bool CanHitInMelee(ItemData? weapon) =>
        weapon is null || weapon.IsType(EItemType.WEAPON) && (EWeaponType)weapon.Subtype is EWeaponType.SWORD
            or EWeaponType.DAGGER or EWeaponType.TWO_HANDED or EWeaponType.BELL or EWeaponType.FAN
            or EWeaponType.MOUNT_SPEAR;

    private static int Between(Random random, int a, int b) => random.Next(Math.Min(a, b), Math.Max(a, b) + 1);

    /// <summary>Rolls 1 to <paramref name="die"/> and checks it against the formula's value (a percentage)</summary>
    private bool RollsWithin(CompiledFormula? formula, in SkillFormulaVariables variables, int die) =>
        formula is not null && formula.TryEvaluate(variables, _player.Random, out var chance) &&
        _player.Random.Next(1, die + 1) <= (int)chance;

    /// <summary>The ambush hurts more from behind, and a dagger's fast attack more than other weapons'</summary>
    private int ProfessionAdjust(SkillData proto, int damage, Entity victim, ItemData? weapon)
    {
        var dagger = weapon is not null && weapon.IsType(EItemType.WEAPON) && weapon.Subtype == (byte)EWeaponType.DAGGER;
        switch (proto.Id)
        {
            case ESkill.AMBUSH:
                return (int)(damage * SkillDamage.AmbushAdjust(
                    SkillDamage.AngleBetween(_player.Rotation, victim.Rotation), dagger,
                    _skillsOptions.AmbushBehindAngle, _skillsOptions.AmbushBehindAdjust, _skillsOptions.AmbushOtherAdjust,
                    _skillsOptions.AmbushDaggerAddition));
            case ESkill.FAST_ATTACK when dagger:
                return (int)(damage * _skillsOptions.FastAttackDaggerAdjust);
            default:
                return damage;
        }
    }

    /// <summary>The victim's resistance and defence against the kind of skill (see <see cref="SkillDamage.Mitigate"/>)</summary>
    private int Mitigate(SkillData proto, int damage, Entity victim, ItemData? weapon, bool ignoreDefence)
    {
        switch (proto.SkillType)
        {
            case ESkillType.MELEE:
                var resist = weapon is not null && weapon.IsType(EItemType.WEAPON)
                    ? (EWeaponType)weapon.Subtype switch
                    {
                        EWeaponType.SWORD => EPoint.RESIST_SWORD,
                        EWeaponType.TWO_HANDED => EPoint.RESIST_TWO_HANDED,
                        EWeaponType.DAGGER => EPoint.RESIST_DAGGER,
                        EWeaponType.BELL => EPoint.RESIST_BELL,
                        EWeaponType.FAN => EPoint.RESIST_FAN,
                        _ => (EPoint?)null
                    }
                    : null;
                return SkillDamage.Mitigate(damage, ESkillType.MELEE, resist is { } point ? (int)victim.GetPoint(point) : 0,
                    (int)victim.GetPoint(EPoint.DEFENCE_GRADE), ignoreDefence);
            case ESkillType.RANGE:
                return SkillDamage.Mitigate(damage, ESkillType.RANGE, (int)victim.GetPoint(EPoint.RESIST_BOW), 0, true);
            case ESkillType.MAGIC:
                return SkillDamage.Mitigate(_player.CalculateAttackBonus(victim, damage), ESkillType.MAGIC,
                    (int)victim.GetPoint(EPoint.RESIST_MAGIC), 0, true);
            default:
                return damage;
        }
    }

    /// <summary>A skill that absorbs gives its user a share of the damage as HP or SP</summary>
    private void Absorb(ESkillFlags flags, SkillProgram program, in SkillFormulaVariables variables, int dealt)
    {
        if ((flags & (ESkillFlags.HP_ABSORB | ESkillFlags.SP_ABSORB)) == 0 ||
            program.Point2 is not { } formula || !formula.TryEvaluate(variables, _player.Random, out var percent))
        {
            return;
        }

        var share = SkillDamage.AbsorbShare(dealt, (int)percent);
        if ((flags & ESkillFlags.HP_ABSORB) != 0)
        {
            _player.Health = Math.Min(_player.GetPoint(EPoint.MAX_HP), _player.Health + share);
        }

        if ((flags & ESkillFlags.SP_ABSORB) != 0)
        {
            _player.Mana = Math.Min(_player.GetPoint(EPoint.MAX_SP), _player.Mana + share);
        }

        _player.SendPoints();
    }

    /// <summary>What the skill leaves on a victim that survived: stun, slow, fire, poison, the stun of a blow that throws</summary>
    private void Afflict(SkillCast cast, SkillProgram program, in SkillFormulaVariables variables, Entity victim, bool main)
    {
        var flags = cast.Proto.Flags;
        var random = _player.Random;
        var options = _skillsOptions;
        var interval = TimeSpan.FromSeconds(options.StatusIntervalSeconds);

        if ((flags & (ESkillFlags.ATTACK_SLOW | ESkillFlags.ATTACK_STUN | ESkillFlags.ATTACK_FIRE_COUNT |
                      ESkillFlags.ATTACK_POISON)) != 0 && program.Point2 is { } point2)
        {
            var amount = point2.Evaluate(variables, random);
            var duration = program.Duration2?.Evaluate(variables, random) ?? 0;

            if ((flags & ESkillFlags.ATTACK_STUN) != 0)
            {
                if (!victim.IsStunned && SkillDamage.Lands(amount, random.Next(1, 1001)) && !victim.IsImmune(Entity.ImmuneStun))
                {
                    victim.StartStun(TimeSpan.FromSeconds(duration));
                }
            }
            else if ((flags & ESkillFlags.ATTACK_SLOW) != 0)
            {
                if (!victim.IsSlowed && SkillDamage.Lands(amount, random.Next(1, 1001)) && !victim.IsImmune(Entity.ImmuneSlow))
                {
                    victim.StartSlow(TimeSpan.FromSeconds(duration), options.SlowPoints);
                }
            }
            else if ((flags & ESkillFlags.ATTACK_FIRE_COUNT) != 0)
            {
                // here the second formula is the damage of each burn, and the duration's is the chance (percent)
                if (random.Next(1, 101) <= duration)
                {
                    victim.StartDamageOverTime(EDamageType.FIRE, _player, amount, options.FireTicks, interval);
                }
            }
            else if (random.Next(1, 101) <= amount && PoisonTakes(victim))
            {
                victim.StartDamageOverTime(EDamageType.POISON, _player, PoisonDamage(victim), options.PoisonTicks, interval);
            }
        }

        // a dispel: the buffs of the victim go
        if ((flags & ESkillFlags.REMOVE_GOOD_AFFECT) != 0 && program.Point2 is { } dispel &&
            dispel.TryEvaluate(variables, random, out var dispelPercent) && random.Next(1, 101) <= dispelPercent)
        {
            victim.RemoveGoodAffects();
        }

        // a blow that throws its victim sideways: each victim slides, the one it was aimed at is stunned too (one
        // that cannot move is not thrown)
        if ((flags & (ESkillFlags.CRUSH | ESkillFlags.CRUSH_LONG)) == 0 ||
            victim is MonsterEntity { Proto.AiFlag: var ai } && (ai & EAiFlags.NO_MOVE) != 0)
        {
            return;
        }

        Slide(victim, (flags & ESkillFlags.CRUSH_LONG) != 0);
        if (main && !victim.IsStunned && !victim.IsImmune(Entity.ImmuneStun))
        {
            victim.StartStun(TimeSpan.FromSeconds(options.CrushStunSeconds));
        }
    }

    /// <summary>
    /// Throws <paramref name="victim"/> away from the user, <see cref="SkillsOptions.CrushSlideLength"/> units (twice
    /// as far for a long one) or as far as the ground allows, and tells everyone who sees it. The slide is the server's,
    /// not the client's: a victim never ends up inside a wall or off the map.
    /// </summary>
    private void Slide(Entity victim, bool longOne)
    {
        if (victim.Map is not Map map) return;
        double dx = victim.PositionX - _player.PositionX, dy = victim.PositionY - _player.PositionY;
        var length = Math.Sqrt(dx * dx + dy * dy);
        if (length < 1)
        {
            dx = 1;
            dy = 0;
            length = 1;
        }

        // walk outward in the steps the movement check samples a path with, and stop before the first point that is
        // a wall, off the map or a cell without PvP (a victim is never thrown across a thin wall or into a safe zone)
        var slide = _skillsOptions.CrushSlideLength * (longOne ? _skillsOptions.CrushLongMultiplier : 1);
        var terrain = (IMovementTerrain)map;
        int x = victim.PositionX, y = victim.PositionY;
        var steps = (int)(slide / MovementValidator.PathSampleDistance);
        for (var i = 1; i <= steps; i++)
        {
            var reach = i * MovementValidator.PathSampleDistance;
            var nextX = victim.PositionX + (int)Math.Round(dx / length * reach);
            var nextY = victim.PositionY + (int)Math.Round(dy / length * reach);
            if (!terrain.IsWalkable(nextX, nextY) || map.IsAttr(new Coordinates((uint)nextX, (uint)nextY), EMapAttributes.NON_PVP))
            {
                break;
            }

            (x, y) = (nextX, nextY);
        }

        if (x == victim.PositionX && y == victim.PositionY) return;

        victim.Sync(x, y);
        var data = new byte[12];
        BinaryPrimitives.WriteUInt32LittleEndian(data, victim.Vid);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(4), x);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(8), y);
        var packet = new SyncPositionOut { Data = data };
        foreach (var viewer in victim.NearbyEntities) // the ones who see the victim, not the ones who see the user
        {
            if (viewer is PlayerEntity player) player.Connection.Send(packet);
        }

        if (victim is PlayerEntity thrown) thrown.Connection.Send(packet);
        if (victim != _player) _player.Connection.Send(packet);
    }

    private bool PoisonTakes(Entity victim) =>
        !victim.IsPoisoned && !victim.PoisonedBefore &&
        SkillDamage.PoisonTakes((int)_player.GetPoint(EPoint.LEVEL), (int)victim.GetPoint(EPoint.LEVEL),
            _skillsOptions.PoisonLevelChance, _player.Random.Next(1, 101));

    private int PoisonDamage(Entity victim)
    {
        var rate = victim is MonsterEntity monster
            ? _skillsOptions.PoisonRateByRank.ElementAtOrDefault(monster.Proto.Rank)
            : _skillsOptions.PoisonRatePlayer - ((victim as PlayerEntity)?.GetBonus(EApplyType.POISON_REDUCE) ?? 0);
        return SkillDamage.PoisonPerTick(victim.GetPoint(EPoint.MAX_HP), rate);
    }
}
