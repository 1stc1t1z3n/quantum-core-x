using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Core.Timekeeping;
using QuantumCore.API.Extensions;
using QuantumCore.API.Game.Guild;
using QuantumCore.API.Game.Party;
using QuantumCore.API.Game.Skills;
using QuantumCore.API.Game.Types;
using QuantumCore.API.Game.Types.Combat;
using QuantumCore.API.Game.Types.Entities;
using QuantumCore.API.Game.Types.Items;
using QuantumCore.API.Game.Types.Monsters;
using QuantumCore.API.Game.Types.Players;
using QuantumCore.API.Game.Types.Skills;
using QuantumCore.API.Game.World;
using QuantumCore.Core.Event;
using QuantumCore.Core.Utils;
using QuantumCore.API.Packets;
using QuantumCore.API.Packets.Guild;
using QuantumCore.Extensions;
using QuantumCore.Game.Extensions;
using QuantumCore.Game.Persistence;
using QuantumCore.Game.PlayerUtils;
using QuantumCore.Game.Skills;
using QuantumCore.Game.PacketHandlers.Game;

namespace QuantumCore.Game.World.Entities;

public partial class PlayerEntity : Entity, IPlayerEntity, IDisposable
{
    public override EEntityType Type => EEntityType.PLAYER;
    public override EPlayerClass? Job => Player.PlayerClass.GetClass();

    public string Name => Player.Name;
    public IGameConnection Connection { get; }
    public PlayerData Player { get; private set; }
    public GuildData? Guild { get; private set; }
    public PartyData? Party { get; private set; }
    public IInventory Inventory { get; private set; }
    public IList<Guid> Groups { get; private set; }
    public IShop? Shop { get; set; }

    /// <summary>NPC the open <see cref="Shop"/> was opened at; buy and sell are checked against it.</summary>
    internal IEntity? ShopKeeper { get; set; }

    /// <summary>The sash combination or absorption window an NPC opened (F2-04)</summary>
    internal SashWindow SashWindow { get; }

    /// <summary>The trade this player is in, with the other one (docs/design/trocas.md). On the tick</summary>
    internal Trade? Trade { get; set; }
    public IQuickSlotBar QuickSlotBar { get; }
    public IPlayerSkills Skills { get; private set; }
    public IQuest? CurrentQuest { get; set; }
    public Dictionary<string, IQuest> Quests { get; } = new();

    public override byte HealthPercentage
    {
        get
        {
            return 100; // todo
        }
    }

    public EAntiFlags AntiFlagClass
    {
        get
        {
            switch (Player.PlayerClass.GetClass())
            {
                case EPlayerClass.WARRIOR:
                    return EAntiFlags.WARRIOR;
                case EPlayerClass.NINJA:
                    return EAntiFlags.ASSASSIN;
                case EPlayerClass.SURA:
                    return EAntiFlags.SURA;
                case EPlayerClass.SHAMAN:
                    return EAntiFlags.SHAMAN;
                default:
                    return 0;
            }
        }
    }

    public EAntiFlags AntiFlagGender
    {
        get
        {
            switch (Player.PlayerClass.GetGender())
            {
                case EPlayerGender.MALE:
                    return EAntiFlags.MALE;
                case EPlayerGender.FEMALE:
                    return EAntiFlags.FEMALE;
                default:
                    return 0;
            }
        }
    }

    private uint _defence;

    // All active affects (passive skills with IsPassive=true + timed buffs/debuffs)
    private readonly List<ActiveAffect> _activeAffects = new();

    /// <summary>Sum of the values of <see cref="_activeAffects"/> per apply type, kept with the list: GetBonus reads it
    /// on every tick (the regeneration's max HP/SP), and walking the affects there took a tick of 100 players with 20
    /// affects each from 3.2 to 9.0 µs (RegenGetPointBenchmark)</summary>
    private readonly int[] _affectBonus = new int[byte.MaxValue + 1];

    // EPoint → EApplyType mapping for stats driven by affects
    private static readonly bool[] _unimplementedLogged = new bool[256];

    private static readonly Dictionary<EPoint, EApplyType> _pointToApply = new()
    {
        [EPoint.CRITICAL_PERCENTAGE]      = EApplyType.CRITICAL_PCT,
        [EPoint.PENETRATE_PERCENTAGE]     = EApplyType.PENETRATE_PCT,
        [EPoint.DODGE]                    = EApplyType.DODGE,
        [EPoint.BLOCK]                    = EApplyType.BLOCK,
        [EPoint.RESIST_CRITICAL]          = EApplyType.ANTI_CRITICAL_PCT,
        [EPoint.RESIST_PENETRATE]         = EApplyType.ANTI_PENETRATE_PCT,
        [EPoint.RESIST_SWORD]             = EApplyType.RESIST_SWORD,
        [EPoint.RESIST_TWO_HANDED]        = EApplyType.RESIST_TWO_HAND,
        [EPoint.RESIST_DAGGER]            = EApplyType.RESIST_DAGGER,
        [EPoint.RESIST_BELL]              = EApplyType.RESIST_BELL,
        [EPoint.RESIST_FAN]               = EApplyType.RESIST_FAN,
        [EPoint.RESIST_BOW]               = EApplyType.RESIST_BOW,
        [EPoint.RESIST_FIRE]              = EApplyType.RESIST_FIRE,
        [EPoint.RESIST_ELECTRIC]          = EApplyType.RESIST_ELEC,
        [EPoint.RESIST_MAGIC]             = EApplyType.RESIST_MAGIC,
        [EPoint.RESIST_WIND]              = EApplyType.RESIST_WIND,
        [EPoint.RESIST_ICE]               = EApplyType.RESIST_ICE,
        [EPoint.RESIST_EARTH]             = EApplyType.RESIST_EARTH,
        [EPoint.RESIST_DARK]              = EApplyType.RESIST_DARK,
        [EPoint.GOLD_DOUBLE_BONUS]        = EApplyType.GOLD_DOUBLE_BONUS,
        [EPoint.ITEM_DROP_BONUS]          = EApplyType.ITEM_DROP_BONUS,
        [EPoint.MAGIC_ATTACK_BONUS]       = EApplyType.MAGIC_ATTACK_BONUS_PER,
        [EPoint.SKILL_DAMAGE_BONUS]       = EApplyType.SKILL_DAMAGE_BONUS,
        [EPoint.NORMAL_HIT_DAMAGE_BONUS]  = EApplyType.NORMAL_HIT_DAMAGE_BONUS,
        [EPoint.SKILL_DEFEND_BONUS]       = EApplyType.SKILL_DEFEND_BONUS,
        [EPoint.NORMAL_HIT_DEFEND_BONUS]  = EApplyType.NORMAL_HIT_DEFEND_BONUS,
        [EPoint.ATTACK_BONUS_HUMAN]       = EApplyType.ATTACK_BONUS_HUMAN,
        [EPoint.ATTACK_BONUS_ANIMAL]      = EApplyType.ATTACK_BONUS_ANIMAL,
        [EPoint.ATTACK_BONUS_ORC]         = EApplyType.ATTACK_BONUS_ORC,
        [EPoint.ATTACK_BONUS_ESOTERICS]   = EApplyType.ATTACK_BONUS_MILGYO,
        [EPoint.ATTACK_BONUS_UNDEAD]      = EApplyType.ATTACK_BONUS_UNDEAD,
        [EPoint.ATTACK_BONUS_DEVIL]       = EApplyType.ATTACK_BONUS_DEVIL,
        [EPoint.ATTACK_BONUS_WARRIOR]     = EApplyType.ATTACK_BONUS_WARRIOR,
        [EPoint.ATTACK_BONUS_ASSASSIN]    = EApplyType.ATTACK_BONUS_ASSASSIN,
        [EPoint.ATTACK_BONUS_SURA]        = EApplyType.ATTACK_BONUS_SURA,
        [EPoint.ATTACK_BONUS_SHAMAN]      = EApplyType.ATTACK_BONUS_SHAMAN,
        [EPoint.ATTACK_BONUS_MONSTER]     = EApplyType.ATTACK_BONUS_MONSTER,
        [EPoint.ATTACK_BONUS_STONE]       = EApplyType.ATTACK_BONUS_STONE,
        [EPoint.ATTACK_BONUS_BOSS]        = EApplyType.ATTACK_BONUS_BOSS,
        [EPoint.ATTACK_BONUS_ELEC]        = EApplyType.ATTACK_BONUS_ELEC,
        [EPoint.ATTACK_BONUS_FIRE]        = EApplyType.ATTACK_BONUS_FIRE, // the old race point 50 (as the original)
        [EPoint.ATTACK_BONUS_ICE]         = EApplyType.ATTACK_BONUS_ICE, // the old race point 51 (as the original)
        [EPoint.ATTACK_BONUS_WIND]        = EApplyType.ATTACK_BONUS_WIND,
        [EPoint.ATTACK_BONUS_EARTH]       = EApplyType.ATTACK_BONUS_EARTH,
        [EPoint.ATTACK_BONUS_DARK]        = EApplyType.ATTACK_BONUS_DARK,
        [EPoint.RESIST_WARRIOR]           = EApplyType.RESIST_WARRIOR,
        [EPoint.RESIST_ASSASSIN]          = EApplyType.RESIST_ASSASSIN,
        [EPoint.RESIST_SURA]              = EApplyType.RESIST_SURA,
        [EPoint.RESIST_SHAMAN]            = EApplyType.RESIST_SHAMAN,
        [EPoint.MALL_ATT_BONUS]           = EApplyType.MALL_ATTACK_BONUS,
        [EPoint.MALL_DEF_BONUS]           = EApplyType.MALL_DEF_BONUS,
        [EPoint.MALL_EXP_BONUS]           = EApplyType.MALL_EXP_BONUS,
        [EPoint.MALL_ITEM_BONUS]          = EApplyType.MALL_ITEM_BONUS,
        [EPoint.MALL_GOLD_BONUS]          = EApplyType.MALL_GOLD_BONUS,
    };

    // Bonuses of the worn items (proto applies + the item's own bonuses), by EApplyType. Rebuilt from the
    // equipment window on every slot change (OnSlotChanged), never summed and subtracted: an undone move
    // (UndoMoves) undoes its bonuses too, and nothing is recalculated in the tick.
    private readonly int[] _equipmentBonus = new int[byte.MaxValue + 1];

    // Client slot model: 4 inventory pages (4 * 45 = 180), then equipment slots.
    private const ushort CLIENT_INVENTORY_PAGE_COUNT = 4;
    private const ushort CLIENT_INVENTORY_PAGE_SIZE = InventoryConstants.DEFAULT_INVENTORY_WIDTH * InventoryConstants.DEFAULT_INVENTORY_HEIGHT;
    private const ushort CLIENT_EQUIPMENT_START = CLIENT_INVENTORY_PAGE_COUNT * CLIENT_INVENTORY_PAGE_SIZE;

    // Held by PersistAsync while it uses _scope. Never disposed: SemaphoreSlim only needs it for AvailableWaitHandle,
    // and a save that starts after Dispose must still be able to take it and see the scope is gone.
#pragma warning disable CA2213 // see above: never disposed on purpose
    private readonly SemaphoreSlim _dbLock = new(1, 1);

#pragma warning restore CA2213
    private volatile bool _disposeRequested;
    private int _scopeDisposed;
    private static readonly TimeSpan HealthRegenInterval = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan ManaRegenInterval = TimeSpan.FromSeconds(3);
    private const long COMBAT_REGEN_PAUSE_MS = 10_000; // no HP regen for 10s after taking damage
    private const int PICKUP_MAX_DISTANCE = 300; // same as the original (CItem::DistanceValid)

    // ponytail: our limit, a fixed 1 s window. The original has none for items (gold only if the quest flag
    // gold_drop_limit_time is set); the Ulthar source allows 4 item drops a second and disconnects after that.
    // Items and gold count together, and a refused drop changes nothing. Per-item cooldowns if this ever bites.
    private const int MAX_DROPS_PER_SECOND = 4;
    private readonly TimeProvider _time;
    private long _dropWindowStart;
    private int _dropsInWindow;
    private ServerTimestamp? _lastHealthRegenTime;
    private ServerTimestamp? _lastManaRegenTime;
    private ServerTimestamp? _lastRecovery;

    /// <summary>What the potions drunk still have to heal, a second at a time</summary>
    internal long HpRecovery { get; private set; }

    internal long SpRecovery { get; private set; }

    /// <summary>Puts a normal potion's heal in the pools (negative: takes it out again). Tick only.</summary>
    internal void AddRecovery(long hp, long sp)
    {
        HpRecovery = Math.Max(0, HpRecovery + hp);
        SpRecovery = Math.Max(0, SpRecovery + sp);
    }

    private readonly TimeSpan _snapshotInterval;
    private readonly double _refusedAttackScore;
    private readonly int _attackAbuseMargin;
    private readonly double _fastAttackScore; // 0: only logged (Game:Battle:FastAttacksToKick = 0)
    private int _fastAttacks;
    private readonly int _speedHackBonus;
    private readonly ComboSpeeds? _comboSpeeds;

    // the original's m_dwFlyTargetID: the target of the next arrow (FlyTargeting, then Shoot)
    private uint _flyTarget;

    // S2-04, the original's m_kAttackLog: the last target hit and when (ms of the server clock)
    private uint _attackLogVid;
    private double _attackLogMs = double.NegativeInfinity;
    private ServerTimestamp? _lastSnapshot;
    private ServerTimestamp? _alignmentMinuteStart; // the minute of play the alignment has not counted yet

    // S2-10: on the tick only (since #160 the chat and whisper handlers run there, one packet after the other)
    private readonly ChatOptions _chat;
    private readonly double _droppedChatScore;
    private double _chatWindowStartMs = double.NegativeInfinity;
    private int _chatInWindow;
    private double _commandWindowStartMs = double.NegativeInfinity;
    private int _commandsInWindow;
    private double _lastShoutMs = double.NegativeInfinity;
    private double _lastWhisperMs = double.NegativeInfinity;
    private int _whispersInBurst;

    // Items with a duration (F2-05), checked once a second like the original's real_time_expire_event
    private static readonly TimeSpan ExpiryCheckInterval = TimeSpan.FromSeconds(1);
    private static readonly EquipmentSlot[] WornSlots = Enum.GetValues<EquipmentSlot>();
    private const int DEFAULT_ITEM_DURATION = 60 * 60 * 24 * 7; // a limit without a value: 7 days, as the original
    private ServerTimestamp? _lastExpiryCheck;
    private readonly List<ItemInstance> _expiring = []; // tick only: deletes in flight, never started twice
    private readonly ConcurrentQueue<ItemInstance> _expireFailed = new(); // its delete was refused: released on the tick
    private readonly ConcurrentQueue<ItemInstance> _expired = new(); // deleted in the database, out of memory next tick
    [SuppressMessage("Usage", "CA2213:Disposable fields should be disposed", Justification = "DI singleton")]
    private readonly WriteBehindQueue? _writeBehind;
    private volatile bool _exiting; // the logout save began: see PersistAsync
    private volatile bool _deadLettered; // set by the write-behind consumer (OnDeadLettered, OnSuperseded)
    [SuppressMessage("Usage", "CA2213:Disposable fields should be disposed", Justification = "Owned by _scope, which disposes it")]
    private readonly PlayerSession? _session; // the number of this selection: every change of this entity carries it

    /// <summary>The number of the selection that made this entity (0: not from character select, as in tests)</summary>
    internal long SessionNumber => _session?.Number ?? 0;
    // read at login, put on at EnterGame (RestoreAffects); until then nothing saves the affects over them
    private AffectData[]? _loadedAffects;
    private long _lastDamagedTick; // Environment.TickCount64 snapshot, 0 = never damaged
    private readonly IItemManager _itemManager;
    private readonly IJobManager _jobManager;
    private readonly IExperienceManager _experienceManager;
    private readonly IQuestManager _questManager;
    private readonly PvpManager _pvp;
    private readonly ICacheManager _cacheManager;
    private readonly IWorld _world;
    private readonly EventSystem _events;

    /// <summary>The timer of this player's events, for the skills that act on their own</summary>
    internal EventSystem Events => _events;
    private readonly ILogger<PlayerEntity> _logger;
    private readonly IServiceScope _scope;
    private readonly IItemRepository _itemRepository;
    private readonly MovementValidator _movement;

    /// <summary>
    /// Run animation speed (map units per s) for the movement check when the server has no animation data
    /// (S1-05). Generous on purpose: without data the real speed is unknown.
    /// </summary>
    internal const double FALLBACK_RUN_ANIMATION_SPEED = 600;
    private bool _isDisposed;

    /// <summary>Sends this player the trace of every hit it deals or takes (<c>/debug_damage</c> toggles it)</summary>
    internal bool DebugDamage { get; set; }

    /// <summary>
    /// The connection closed or the logout (World.DespawnPlayerAsync) began. This entity never enters the world again
    /// (a new login makes a new one), so an EnterGame that runs after it does not spawn a player with no
    /// connection. Written by the connection's close and by the tick, read by both and by WarpAsync: volatile.
    /// </summary>
    internal bool LeftTheGame { get => _leftTheGame; set => _leftTheGame = value; }
    private volatile bool _leftTheGame;

    /// <summary>The one logout of this entity, set by the first World.DespawnPlayerAsync and given to the others</summary>
    internal Task? Leaving;

    /// <summary>The map World.SpawnEntity put this player on: <see cref="Entity.Map"/> is only set by that map's next update</summary>
    internal IMap? SpawnedOn { get; set; }

    /// <summary>Where a warp that began takes this player, else null: what the saves write as its position. On the tick</summary>
    internal (int X, int Y)? WarpTo { get; private set; }

    /// <summary>The warp, from leaving the world until the Warp is sent or given up. Never fails</summary>
    internal Task? Warping { get; private set; }

    /// <summary>The last packet handler of this player run on the tick (GameConnection.OnReceiveAsync)</summary>
    internal Task? Handling { get; set; }

    /// <summary>
    /// The logout save committed the player. The quick slots are apart: when only they fail, the way out goes on
    /// </summary>
    private bool _saved;

    /// <summary>Saved for the destination of a warp: this entity queues no row of it any more</summary>
    private bool _handedOver;

    private readonly SimulationThread? _simulation;

    /// <summary>What this player's connection hands to the tick (S1-60)</summary>
    internal PlayerInbox Inbox { get; } = new();

    /// <summary>The tick runs: moves and placements of this player go through <see cref="Inbox"/></summary>
    internal bool QueuesForTheTick => _simulation?.IsRunning == true;

    public PlayerEntity(PlayerData player, IGameConnection connection, IItemManager itemManager,
        IJobManager jobManager,
        IExperienceManager experienceManager, IAnimationManager animationManager,
        IQuestManager questManager, ICacheManager cacheManager, IWorld world, ILogger<PlayerEntity> logger,
        IServiceProvider serviceProvider, EventSystem events, TimeProvider time, PvpManager pvp,
        long sessionNumber = 0)
#pragma warning disable CA1062 // validate parameter before use - impossible here
        : base(animationManager, world.GenerateVid())
#pragma warning restore CA1062
    {
        ArgumentNullException.ThrowIfNull(player);
        Random = serviceProvider.GetService<Random>() ?? SecureRandom.Instance;
#pragma warning disable CA5394 // the DI's Random: SecureRandom (crypto) in production, a fixed one in tests (S1-81)
        RollInclusive = (min, max) => Random.Next(min, max + 1);
#pragma warning restore CA5394
        Connection = connection;
        _itemManager = itemManager;
        SashWindow = new SashWindow(itemManager);
        _jobManager = jobManager;
        _experienceManager = experienceManager;
        _questManager = questManager;
        _cacheManager = cacheManager;
        _world = world;
        _events = events;
        _logger = logger;
        _time = time;
        _pvp = pvp;
        _scope = serviceProvider.CreateScope();
        _session = _scope.ServiceProvider.GetService<PlayerSession>();
        _session?.Bind(player.Id, sessionNumber); // before anything of this scope can write
        _itemRepository = _scope.ServiceProvider.GetRequiredService<IItemRepository>();
        _writeBehind = _scope.ServiceProvider.GetService<WriteBehindQueue>();
        _snapshotInterval = TimeSpan.FromSeconds(Math.Max(1,
            _scope.ServiceProvider.GetService<IOptions<GameOptions>>()?.Value.PlayerSnapshotSeconds ?? 30));
        var battle = _scope.ServiceProvider.GetService<IOptions<GameOptions>>()?.Value.Battle;
        _refusedAttackScore = MovementValidator.DisconnectScore / (battle?.RefusedAttacksToKick ?? 10);
        _attackAbuseMargin = battle?.AttackAbuseMargin ?? 500;
        var fastToKick = battle?.FastAttacksToKick ?? 50;
        _fastAttackScore = fastToKick > 0 ? MovementValidator.DisconnectScore / fastToKick : 0;
        _speedHackBonus = 3 * (battle?.SpeedHackLimitBonus ?? 80);
        _comboSpeeds = _scope.ServiceProvider.GetService<ComboSpeeds>();
        _chat = _scope.ServiceProvider.GetService<IOptions<GameOptions>>()?.Value.Chat ?? new ChatOptions();
        _droppedChatScore = MovementValidator.DisconnectScore / Math.Max(1, _chat.DroppedMessagesToKick);
        Inventory = new Inventory(itemManager, _cacheManager, _itemRepository, player.Id,
            WindowType.INVENTORY, InventoryConstants.DEFAULT_INVENTORY_WIDTH,
            InventoryConstants.DEFAULT_INVENTORY_HEIGHT, InventoryConstants.DEFAULT_INVENTORY_PAGES);
        Inventory.OnSlotChanged += Inventory_OnSlotChanged;
        Player = player;
        if (_writeBehind is not null)
        {
            _writeBehind.PlayerDeadLettered += OnDeadLettered;
            _writeBehind.SessionSuperseded += OnSuperseded;
        }
        Empire = player.Empire;
        PositionX = player.PositionX;
        PositionY = player.PositionY;
        _movement = new MovementValidator(PositionX, PositionY);
        _simulation = serviceProvider.GetService<SimulationThread>();
        QuickSlotBar = ActivatorUtilities.CreateInstance<QuickSlotBar>(_scope.ServiceProvider, this);
        Skills = ActivatorUtilities.CreateInstance<PlayerSkills>(_scope.ServiceProvider, this);

        MovementSpeed = PlayerConstants.DEFAULT_MOVEMENT_SPEED;
        AttackSpeed = PlayerConstants.DEFAULT_ATTACK_SPEED;
        EntityClass = (uint)player.PlayerClass;

        Groups = new List<Guid>();
    }

    /// <summary>Random integer between min and max, both inclusive. Tests replace it to make draws fixed.</summary>
    internal Func<int, int, int> RollInclusive { get; set; } // the entity's Random by default; a test may replace it

    /// <summary>
    /// Max HP/SP as the original: start value + the per-level draws kept on the character + HT (IQ) times the
    /// job's HP per HT (SP per IQ). Nothing is drawn here, so recalculating never changes the result.
    /// </summary>
    public void RecalculateMaxHpSp()
    {
        var job = _jobManager.Get(Player.PlayerClass);
        if (job is null) return;

        Player.MaxHp = job.StartHp + Player.RandomHp + job.HpPerHt * Player.Ht;
        Player.MaxSp = job.StartSp + Player.RandomSp + job.SpPerIq * Player.Iq;

        ClampHpSp();
    }

    private void ClampHpSp()
    {
        if (Health > GetPoint(EPoint.MAX_HP)) Health = GetPoint(EPoint.MAX_HP);
        if (Mana > GetPoint(EPoint.MAX_SP)) Mana = GetPoint(EPoint.MAX_SP);
    }

    /// <summary>
    /// Max HP/SP as the original (CHARACTER::PointChange POINT_MAX_HP/SP): the real value, plus its percentage
    /// bonus (at most 3500 HP / 800 SP), plus the flat bonus.
    /// </summary>
    private uint MaxWithBonus(uint real, EApplyType flat, EApplyType percent, long percentCap)
    {
        var add = Math.Min(percentCap, real * (long)GetBonus(percent) / 100) + GetBonus(flat);
        return (uint)Math.Max(0, real + add);
    }

    /// <summary>Equipment bonus plus affect bonus for one apply type</summary>
    internal int GetBonus(EApplyType applyOn) => _equipmentBonus[(byte)applyOn] + GetAffectBonus(applyOn);

    /// <summary>
    /// Full recalculation of <see cref="_equipmentBonus"/> from what is worn now (CItem::ModifyPoints), then of the
    /// points that read the equipment (defence, speeds)
    /// </summary>
    private void RecalculateEquipmentBonus()
    {
        Array.Clear(_equipmentBonus);
        foreach (var slot in Enum.GetValues<EquipmentSlot>())
        {
            var item = Inventory.EquipmentWindow.GetItem(slot);
            if (item is null) continue;
            var proto = _itemManager.GetItem(item.ItemId);
            if (Sash.IsSash(proto))
            {
                Sash.AddBonuses(_itemManager, item, proto!, _equipmentBonus); // its own applies and bonuses differ
                continue;
            }

            AddApplies(proto);
            if (MetinStones.TakesStones(proto))
            {
                foreach (var socket in item.Sockets)
                {
                    if (MetinStones.Stone(_itemManager, socket) is { } stone) AddApplies(stone);
                }
            }

            foreach (var bonus in item.Attributes)
            {
                _equipmentBonus[bonus.Type] += bonus.Value;
            }
        }

        AddCostumeAttrBonus(_equipmentBonus[(byte)EApplyType.COSTUME_ATTR_BONUS]);

        // APPLY_SKILL packs a skill vnum and a value (not a sum), and APPLY_NONE is nothing: neither is a bonus here
        _equipmentBonus[(byte)EApplyType.NONE] = 0;
        _equipmentBonus[(byte)EApplyType.SKILL] = 0;
        CalculateDefence();
        CalculateMovement();
        CalculateAttackSpeed();
        ClampHpSp();

        // the look kept for the character select (and the hair one for the others, PlayerExtensions.Parts): the
        // body costume over the armour, the hair costume's shape in VALUE3 of its proto (item.cpp ModifyPoints) and
        // the sash's look (F2-04)
        var equipment = Inventory.EquipmentWindow;
        Player.BodyPart = (equipment.Costume ?? equipment.Body)?.ItemId ?? 0;
        Player.HairPart = equipment.Hair is { } hair ? (uint)(_itemManager.GetItem(hair.ItemId)?.Values.ElementAtOrDefault(3) ?? 0) : 0;
        Player.SashPart = PlayerExtensions.SashPart(equipment.Sash);
    }

    /// <summary>
    /// APPLY_COSTUME_ATTR_BONUS (84) as the original (CBuffOnAttributes): per bonus type, the sum of that type over
    /// the worn costumes' bonuses, and <paramref name="percent"/> % of it on top (rounded down per type)
    /// </summary>
    private void AddCostumeAttrBonus(int percent)
    {
        if (percent == 0) return;
        var equipment = Inventory.EquipmentWindow;
        Span<int> sums = stackalloc int[_equipmentBonus.Length];
        foreach (var costume in (ReadOnlySpan<ItemInstance?>)[equipment.Costume, equipment.Hair, equipment.CostumeWeapon])
        {
            foreach (var bonus in costume?.Attributes ?? [])
            {
                sums[bonus.Type] += bonus.Value;
            }
        }

        for (var type = 0; type < sums.Length; type++)
        {
            _equipmentBonus[type] += sums[type] * percent / 100;
        }
    }

    private void AddApplies(ItemData? proto)
    {
        foreach (var apply in proto?.Applies ?? [])
        {
            _equipmentBonus[apply.Type] += (int)apply.Value;
        }
    }

    /// <summary>
    /// Puts <paramref name="stone"/> in socket <paramref name="socket"/> of <paramref name="target"/> (checked by
    /// <see cref="MetinStones.FreeSocket"/>): 30 % it holds the stone, else a broken stone; one stone is used either
    /// way (<see cref="UseOneOnAsync"/>).
    /// </summary>
    internal async Task<bool> InsertStoneAsync(ItemInstance stone, ItemInstance target, int socket)
    {
        ArgumentNullException.ThrowIfNull(stone);
        ArgumentNullException.ThrowIfNull(target);
        var success = RollInclusive(1, 100) <= MetinStones.SUCCESS_PERCENT;
        var sockets = (int[])target.Sockets.Clone();
        sockets[socket] = success ? (int)stone.ItemId : (int)MetinStones.BROKEN_STONE;
        await UseOneOnAsync(stone, target, sockets, target.Attributes);
        return success;
    }

    /// <summary>
    /// One of <paramref name="used"/> (a stone, a bonus item, a sash) used up on <paramref name="target"/>, which gets
    /// <paramref name="sockets"/> and <paramref name="attributes"/> (new arrays, or its own when nothing changes) and,
    /// if not 0, the vnum <paramref name="vnum"/>; <paramref name="gold"/> is paid for it. Rows and gold go in one
    /// write unit, queued before anything else can throw, so the database gets all or nothing; client and cache
    /// follow only after the commit. A refusal puts items and gold back as they were and throws
    /// <see cref="DeadLetterException"/>.
    /// </summary>
    internal async Task UseOneOnAsync(ItemInstance used, ItemInstance target, int[] sockets,
        ItemAttribute[] attributes, uint vnum = 0, uint gold = 0)
    {
        ArgumentNullException.ThrowIfNull(used);
        ArgumentNullException.ThrowIfNull(target);
        using var move = MoveScope.Begin(MoveReason.UpgradeSuccess);
        Bag.Mark(used);
        Bag.Mark(target);
        try
        {
            await UseOneOnMarkedAsync(used, target, sockets, attributes, vnum, gold);
        }
        finally
        {
            Bag.Unmark(target);
            Bag.Unmark(used);
        }
    }

    private async Task UseOneOnMarkedAsync(ItemInstance used, ItemInstance target, int[] sockets,
        ItemAttribute[] attributes, uint vnum, uint gold)
    {
        var (oldSockets, oldAttributes, count) = (target.Sockets, target.Attributes, used.Count);
        var oldVnum = target.ItemId;
        uint charged = 0;
        try
        {
            using var unit = BeginWriteUnit();
            (target.Sockets, target.Attributes) = (sockets, attributes);
            if (vnum != 0) target.ItemId = vnum;
            await _itemRepository.SaveItemToDatabaseAsync(target);
            if (count == 1)
            {
                await _itemRepository.DeleteItemAsync(used);
            }
            else
            {
                used.Count--;
                await _itemRepository.SaveItemToDatabaseAsync(used);
            }

            if (gold != 0)
            {
                var before = Player.Gold;
                AddPoint(EPoint.GOLD, -(int)gold);
                charged = before - Player.Gold;
            }

            await unit.CommitAsync();
        }
        catch
        {
            (target.Sockets, target.Attributes, used.Count, target.ItemId) = (oldSockets, oldAttributes, count, oldVnum);
            // Gives back only what was charged (like the refused gold pickup, S1-62): the gold may have changed while
            // the commit was awaited, and that change stays
            Player.Gold += charged;
            throw;
        }

        if (gold != 0) this.SendPoints();
        this.SendItem(target);
        if (count == 1)
        {
            RemoveItem(used);
            this.SendRemoveItem(used.Window, (ushort)used.Position);
            await used.DestroyAsync(_cacheManager);
        }
        else
        {
            this.SendItem(used);
        }
    }

    /// <summary>
    /// One of <paramref name="used"/> (a skill book) used up: the row is deleted, or saved with one less, and committed
    /// before the client and the cache follow. A refusal leaves the item as it was and throws
    /// <see cref="DeadLetterException"/>, so the caller does nothing either.
    /// </summary>
    /// <param name="affects">the affects as they will be once the item did its work (an affect added or used up),
    /// written in the same unit: a crash never keeps the item's use without its affect, nor the other way</param>
    /// <param name="effect">what the item does to the player (a skill read, a stat reset), in memory: run inside the
    /// unit, and the player row goes in it too, so the database gets the use and its effect together or neither. It
    /// must not throw: the unit's Dispose would still queue what is in it while the counts are put back</param>
    /// <param name="undo">puts back what <paramref name="effect"/> changed, when the unit is refused</param>
    internal Task UseOneAsync(ItemInstance used, AffectData[]? affects = null, Action? effect = null,
        Action? undo = null) => UseAsync([(used, 1)], affects, effect, undo);

    private bool HasTrailOfItsOwn(ItemInstance item) =>
        item.Sockets.Any(s => s != 0) || item.Attributes.Any(a => a.Type != 0) ||
        (EItemType?)_itemManager.GetItem(item.ItemId)?.Type is EItemType.METIN or EItemType.SKILLBOOK or EItemType.POLYMORPH
            or EItemType.COSTUME or EItemType.WEAPON or EItemType.ARMOR;

    /// <summary>
    /// <see cref="UseOneAsync"/> for several uses of several stacks (prisms for chat links): every row in one write
    /// unit, so the database gets all or nothing; a refusal puts every count back and throws
    /// <see cref="DeadLetterException"/>. Client and cache follow only after the commit.
    /// </summary>
    /// <param name="affects">as in <see cref="UseOneAsync"/>: written in the same unit</param>
    /// <param name="effect">as in <see cref="UseOneAsync"/></param>
    /// <param name="undo">as in <see cref="UseOneAsync"/></param>
    internal async Task UseAsync(IReadOnlyList<(ItemInstance Item, byte Uses)> uses, AffectData[]? affects = null,
        Action? effect = null, Action? undo = null)
    {
        ArgumentNullException.ThrowIfNull(uses);
        // Plain consumables are a total per player; stones, books and items with bonuses or sockets keep a line with their id
        using var move = uses.Any(u => HasTrailOfItsOwn(u.Item)) ? MoveScope.BeginWithLines(MoveReason.Used) : MoveScope.Begin(MoveReason.Used);
        foreach (var (item, _) in uses) Bag.Mark(item);
        try
        {
            await UseMarkedAsync(uses, affects, effect, undo);
        }
        finally
        {
            foreach (var (item, _) in uses) Bag.Unmark(item);
        }
    }

    private async Task UseMarkedAsync(IReadOnlyList<(ItemInstance Item, byte Uses)> uses, AffectData[]? affects,
        Action? effect, Action? undo)
    {
        var counts = new byte[uses.Count];
        for (var i = 0; i < uses.Count; i++)
        {
            ArgumentOutOfRangeException.ThrowIfZero(uses[i].Uses);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(uses[i].Uses, uses[i].Item.Count);
            counts[i] = uses[i].Item.Count;
        }

        var effected = false;
        try
        {
            using var unit = BeginWriteUnit();
            foreach (var (item, use) in uses)
            {
                if (item.Count == use)
                {
                    await _itemRepository.DeleteItemAsync(item); // in the unit: queued, committed with it below
                }
                else
                {
                    item.Count -= use;
                    await _itemRepository.SaveItemToDatabaseAsync(item);
                }
            }

            if (effect is not null)
            {
                effected = true;
                effect();
                SavePlayerSnapshot(); // the player row with the effect, in the unit
            }

            if (affects is not null) QueueAffects(affects);
            await unit.CommitAsync();
        }
        catch
        {
            for (var i = 0; i < uses.Count; i++) uses[i].Item.Count = counts[i];
            if (effected) undo?.Invoke();
            throw;
        }

        for (var i = 0; i < uses.Count; i++)
        {
            var used = uses[i].Item;
            if (counts[i] == uses[i].Uses)
            {
                RemoveItem(used);
                this.SendRemoveItem(used.Window, (ushort)used.Position);
                await used.DestroyAsync(_cacheManager);
            }
            else
            {
                this.SendItem(used);
            }
        }
    }

    /// <summary>One per-level HP/SP draw from the job's range.</summary>
    private (uint Hp, uint Sp) RollLevelGain()
    {
        var job = _jobManager.Get(Player.PlayerClass);
        if (job is null) return (0, 0);

        return ((uint)RollInclusive((int)job.HpPerLevelMin, (int)job.HpPerLevelMax),
            (uint)RollInclusive((int)job.SpPerLevelMin, (int)job.SpPerLevelMax));
    }

    public async Task LoadAsync()
    {
        _loadedAffects = []; // until the read below: nothing saves the affects over what the database has
        if (_writeBehind is not null)
        {
            // Loaded from the database again, so saved again; first what an old dead-lettered session still had
            // queued is discarded (it would be written on top of this load otherwise)
            await _writeBehind.FlushAsync();
            _writeBehind.ForgetDeadLetter(Player.Id, SessionNumber);
        }

        await Inventory.LoadAsync();
        RecalculateEquipmentBonus(); // the load puts the equipment on without OnSlotChanged
        await QuickSlotBar.LoadAsync();
        RecalculateMaxHpSp();
        Health = (int)GetPoint(EPoint.MAX_HP); // todo: cache hp of player
        Mana = (int)GetPoint(EPoint.MAX_SP);
        await LoadPermGroupsAsync();
        await Skills.LoadAsync();
        // after the flush above: what the last session saved (the logout or the warp) is committed
        var players = _scope.ServiceProvider.GetService<IDbPlayerRepository>();
        _loadedAffects = players is null ? [] : await players.GetAffectsAsync(Player.Id) ?? [];
        var guildManager = _scope.ServiceProvider.GetRequiredService<IGuildManager>();
        Guild = await guildManager.GetGuildForPlayerAsync(Player.Id);
        Player.GuildId = Guild?.Id;
        // the states the last session saved (after the flush above); a quest starts from the one under its id
        var questStates = _scope.ServiceProvider.GetService<IQuestStateRepository>();
        _questManager.InitializePlayer(this, questStates is null ? null : await questStates.GetAsync(Player.Id));
    }

    internal static readonly TimeSpan SafeZoneNoticeInterval = TimeSpan.FromSeconds(3);
    private TimeSpan? _lastSafeZoneNotice;

    /// <summary>Tells this player that hitting another is not allowed here, once per <see cref="SafeZoneNoticeInterval"/></summary>
    internal void NoticeSafeZone()
    {
        var now = HitClock;
        if (_lastSafeZoneNotice is { } last && now - last < SafeZoneNoticeInterval) return;
        _lastSafeZoneNotice = now;
        this.SendChatInfo("Zona segura: aqui não podes atacar outros jogadores.");
    }

    public override int Damage(IEntity attacker, EDamageType damageType, int damage)
    {
        // every hit on a player ends here (melee, range, and later skills and area), so the duel check lives here
        // the zone first: a refused hit must not keep a duel alive
        if (attacker is IPlayerEntity hitter && (InSafeZone(attacker, this) || !_pvp.CanAttack(hitter, this)))
        {
            return -1;
        }

        _lastDamagedTick = Environment.TickCount64;
        var wasDead = Dead;
        var dealt = base.Damage(attacker, damageType, damage);
        if (!wasDead && Dead && attacker is IPlayerEntity killer)
        {
            PunishMurder(killer, duel: _pvp.Died(this, killer));
        }

        return dealt;
    }

    /// <summary>
    /// The original's CHARACTER::Dead for a player killed by a player: killing one of the same empire outside a
    /// duel, who has no negative alignment, costs 20000, unless the roll spares it (32 %, or 19 % for a killer
    /// with a negative alignment). In a party, the members near the killer (him included) share it.
    /// </summary>
    // ponytail: no guild war, arena, three-way war nor killer mode yet; each of them makes a death no murder
    internal void PunishMurder(IPlayerEntity killer, bool duel)
    {
        if (!AlignmentRules.IsMurder(killer.Empire == Empire, duel, Alignment)) return;
        if (AlignmentRules.Spared(RollInclusive(1, 100), killer.Alignment))
        {
            killer.SendChatInfo("Tiveste sorte: a tua graduação não desceu.");
            return;
        }

        var near = new List<IPlayerEntity>();
        foreach (var member in killer.Party?.Members ?? [])
        {
            var online = _world.GetPlayerByPid(member.Id);
            if (online is null || online.Map != killer.Map) continue;
            if (MathUtils.DistanceApprox(online.PositionX - killer.PositionX, online.PositionY - killer.PositionY)
                >= AlignmentRules.PartyRange) continue;
            near.Add(online);
        }

        if (near.Count == 0)
        {
            killer.AddAlignment(AlignmentRules.MurderPenalty);
            return;
        }

        var share = AlignmentRules.PartyShare(near.Count);
        foreach (var member in near) member.AddAlignment(share);
    }

    public async Task ReloadPermissionsAsync()
    {
        Groups.Clear();
        await LoadPermGroupsAsync();
    }

    private async Task LoadPermGroupsAsync()
    {
        var commandPermissionRepository = _scope.ServiceProvider.GetRequiredService<ICommandPermissionRepository>();
        var playerId = Player.Id;

        var groups = await commandPermissionRepository.GetGroupsForPlayerAsync(playerId);

        foreach (var group in groups)
        {
            Groups.Add(group);
        }
    }

    public T? GetQuestInstance<T>() where T : class, IQuest
    {
        var id = typeof(T).FullName;
        if (id is null)
        {
            return default;
        }

        return Quests.TryGetValue(id, out var quest) ? (T)quest : default; // none if the quests were not loaded
    }

    private void Warp(Coordinates position) => Warp((int)position.X, (int)position.Y);

    private void Warp(int x, int y)
    {
        // S1-60: the position is the tick's, and the tick never waits for the session key nor the database
        if (QueuesForTheTick && !_simulation!.IsCurrent)
        {
            _simulation.Posted.Enqueue(() => Warp(x, y));
            return;
        }

        if (LeftTheGame)
        {
            // S1-135: the close ran first (this was posted to the tick): the player was saved and left the world
            LogWarpDropped();
            return;
        }

        if (WarpTo is not null) return; // one warp at a time: this one is on its way out already

        var host = _world.GetMapHost(x, y);
        if (host.Port == 0)
        {
            // no core has a map there: it does not exist, or the core of that map has not registered yet. Either way
            // there is nowhere to send the player: it stays where it is, and nothing of it changes
            _logger.LogWarning("Warp of {Name} to {X}|{Y} refused: no core has a map there (yet)", Name, x, y);
            this.SendChatInfo("Não é possível viajar para esse local neste momento.");
            return;
        }

        _logger.LogInformation("Warp!");
        var packet = new Warp
        {
            PositionX = x,
            PositionY = y,
            ServerAddress = BitConverter.ToInt32(host.Ip.GetAddressBytes()),
            ServerPort = host.Port
        };

        // The position stays where the player is seen until it leaves (it may still be walking); every save from now
        // on writes the destination (SyncPosition)
        WarpTo = (x, y);

        // Never waited for here (S1-02): the caller goes on and the rest runs on the tick, between its awaits
        _ = RunOnTheTickAsync(() => WarpAsync(packet));
    }

    private async Task WarpAsync(Warp packet)
    {
        CancelTrade(TradeEnd.Left); // the trade ends before the first await: the warp saves the character a moment later
        // A warp called inside a write unit (BeginWriteUnit) must not take that unit along: it is closed when the
        // logout save runs, and what the save queued into it would never reach the queue
        _writeBehind?.DetachUnit();
        await Task.Yield(); // lets the caller end: it can be the handler waited for below
        // What a handler of this player began is saved with it. No other starts: GameConnection drops the packets.
        // A packet handler; a quest it started is not waited for
#pragma warning disable VSTHRD003 // never throws here; its connection logs it
        if (Handling is { } handling) await Task.WhenAny(handling);
#pragma warning restore VSTHRD003
        Warping = LeaveAndWarpAsync(packet);
    }

    /// <summary>
    /// Leaves the world as every other way out does, and only when everything of the player is committed issues the
    /// session key and sends the Warp: the client reconnects with that key right away and the destination core reads
    /// the player from the database, while this core writes nothing of it any more. A save that fails ends the session
    /// without a Warp; the client that is gone meanwhile gets no key. Never throws.
    /// </summary>
    private async Task LeaveAndWarpAsync(Warp packet)
    {
        await Task.Yield(); // Warping is set before anything else: a close waits for it
        if (LeftTheGame)
        {
            // another way out began first (S1-135): as in the original, a character without its connection cannot warp
            WarpTo = null;
            LogWarpDropped();
            return;
        }

        try
        {
            await _world.DespawnPlayerAsync(this);
            if (!_saved && SpawnedOn is null)
            {
                await SavePlayerCommittedAsync(); // never placed in the world: only the destination is new
                _saved = true;
            }

            _handedOver = true;
            if (_writeBehind is not null) await _writeBehind.FlushAsync(); // what the tick queued during the save
            if (!_saved || _deadLettered) throw new InvalidOperationException("The player was not saved");

            if (!ConnectionClosed)
            {
                await _cacheManager.ReissueSessionKeyForWarpAsync(Connection);
                if (!ConnectionClosed)
                {
                    Connection.Send(packet);
                    return;
                }

                // the client never gets the Warp, so nobody may log in with that key
                Connection.WarpPending = false;
                await _cacheManager.Server.DelAsync($"token:{Connection.SessionKey}");
            }

            LogWarpDropped();
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Warp of {Name} failed", Name);
            Connection.WarpPending = false; // no Warp was sent: the close frees the account
            CloseConnection();
        }
    }

    private bool ConnectionClosed => Connection is Core.Networking.Connection { IsClosed: true };

    private void LogWarpDropped() =>
        _logger.LogInformation("Warp of {Name} dropped: the player already left the world", Name);

    public void Move(Coordinates position) => Move((int)position.X, (int)position.Y);

    public void Teleport(int x, int y) => Warp(x, y);

    public override void Move(int x, int y)
    {
        if (Map is null) return;
        if (PositionX == x && PositionY == y) return;

        if (!Map.IsPositionInside(x, y))
        {
            Warp(x, y);
            return;
        }

        if (Map is Map localMap &&
            localMap.IsAttr(new Coordinates((uint)x, (uint)y), EMapAttributes.BLOCK | EMapAttributes.OBJECT))
        {
            _logger.LogDebug(
                "Not allowed to move character {Name} to map position ({X}, {Y}) with attributes Block or Object", Name,
                x, y);
            return;
        }

        // S1-60: the position is the tick's. Off the tick (a command, the restart) the placement waits for it,
        // and the tick shows the character again there (the caller already showed it where it was)
        if (QueuesForTheTick && !_simulation!.IsCurrent)
        {
            if (!QueueForTheTick(new PlayerInbox.Item(null, x, y)))
            {
                _logger.LogWarning("Placement of {Name} at ({X}, {Y}) dropped: its queue for the tick is full", Name,
                    x, y);
            }

            return;
        }

        Place(x, y);
    }

    /// <summary>
    /// Runs an action on the tick (S1-60): now if this is the tick or none runs, else posted to it. For rare work from
    /// any thread (commands); a packet of this player's own goes through <see cref="QueueForTheTick"/>.
    /// </summary>
    internal void RunOnTheTick(Action action)
    {
        if (QueuesForTheTick && !_simulation!.IsCurrent) _simulation.Posted.Enqueue(action);
        else action();
    }

    private bool _closedForDroppedPackets;

    /// <summary>
    /// S2-35: a packet of this player was dropped over the packet limits (on its read loop): worth
    /// <paramref name="points"/> on the abuse counter, which is the tick's. Allocates, but only for a dropped packet.
    /// </summary>
    internal void AddDroppedPacketAbuse(double points) => RunOnTheTick(() =>
    {
        // the drops queued before the close still come: one close, one log
        if (_closedForDroppedPackets) return;
        if (_movement.AddAbuse(Connection.Server.Clock.Elapsed.TotalMilliseconds, points))
        {
            _closedForDroppedPackets = true;
            _logger.LogWarning("Closing the connection of {Name}: packets over the limit too often", Name);
            CloseConnection();
        }
    });

    /// <summary>
    /// The rest of the connection's packets (items, chat and the commands, the entry into the game): on the tick
    /// (S1-60 step 3), see <see cref="SimulationThread.RunAsync"/>
    /// </summary>
    internal Task RunOnTheTickAsync(Func<Task> work) => _simulation is null ? work() : _simulation.RunAsync(work);

    /// <summary>The player's connection only (one producer): false if its queue is full</summary>
    internal bool QueueForTheTick(in PlayerInbox.Item item)
    {
        if (!Inbox.TryEnqueue(item)) return false;
        if (Inbox.TrySchedule()) _simulation!.Pending.Enqueue(this);
        return true;
    }

    /// <summary>
    /// Closes the connection, but not on the tick: Close runs the start of OnCloseAsync (ping, Redis, despawn) on
    /// the calling thread (rule 2)
    /// </summary>
    internal void CloseConnection()
    {
        if (_simulation?.IsCurrent == true)
        {
            ThreadPool.UnsafeQueueUserWorkItem(static c => c.Close(), Connection, preferLocal: false);
        }
        else
        {
            Connection.Close();
        }
    }

    /// <summary>Another client's sync (knockback) also moves the start of this client's movement check</summary>
    internal override void Sync(int x, int y) => Place(x, y);

    /// <summary>S2-08: refused syncs forgiven so far (the original's m_iSyncHackCount, never reset). Tick only.</summary>
    internal int SyncHackCount { get; set; }

    /// <summary>
    /// S2-08: the time of this player's hits (<see cref="Entity.RecordHit"/>), from the injected TimeProvider and not
    /// the connection's server clock, which test doubles of the connection do not have
    /// </summary>
    internal TimeSpan HitClock => _time.GetElapsedTime(0);

    private void Place(int x, int y)
    {
        _simulation?.AssertTick();
        PositionX = x;
        PositionY = y;

        // Reset movement info
        Stop();
        _movement.Reset(x, y);
    }

    /// <summary>
    /// Tick only (S1-60): runs what the connection queued, in its order, then lets the read loop go on. A failing
    /// item is dropped and the connection kept, as a failing handler (SEC-07). Returns how many items it ran.
    /// </summary>
    internal int DrainInbox(TickPacketHandlers handlers)
    {
        _simulation?.AssertTick();
        Inbox.Unschedule();
        var drained = 0;
        while (Inbox.TryDequeue(out var item))
        {
            if (_isDisposed) continue; // logged out meanwhile: nothing left to move

            drained++;

            try
            {
                if (item.Packet is { } packet)
                {
                    handlers.Apply(Connection, packet);
                }
                else
                {
                    Place(item.X, item.Y);
                    ShowAgain();
                }
            }
            catch (Exception e)
            {
                _logger.LogError(e, "Queued {Item} of {Name} failed", item.Packet?.GetType().Name ?? "placement",
                    Name);
            }
        }

        Inbox.SignalEmptied();
        return drained;
    }

    /// <summary>
    /// S1-05: checks a position the client reports in <c>CharacterMove</c> (speed, step length, walls and map
    /// limits). False if it was refused: then the character is put back where it was, or the connection is
    /// closed after repeated corrections, and the packet must not be used nor sent to the players around.
    /// </summary>
    internal bool AcceptClientPosition(int x, int y)
    {
        var speed = GetRunSpeedPerMs() ?? RunSpeedPerMs(FALLBACK_RUN_ANIMATION_SPEED, MovementSpeed);
        var now = Connection.Server.Clock.Elapsed.TotalMilliseconds;
        var verdict = _movement.Check(x, y, now, speed, Map as IMovementTerrain);
        switch (verdict)
        {
            case MovementVerdict.Accepted:
                return true;
            case MovementVerdict.Ignored:
                if (_logger.IsEnabled(LogLevel.Debug))
                {
                    _logger.LogDebug("Dropped movement of {Name} to ({X}, {Y}) sent before its correction", Name, x,
                        y);
                }

                return false;
            case MovementVerdict.Corrected:
                if (_logger.IsEnabled(LogLevel.Warning))
                {
                    _logger.LogWarning(
                        "Movement of {Name} to ({X}, {Y}) refused ({Violation}: {Distance:0} of {Allowed:0} units), " +
                        "put back at ({AnchorX}, {AnchorY})", Name, x, y, _movement.LastViolation,
                        _movement.LastDistance, _movement.LastAllowed, _movement.AnchorX, _movement.AnchorY);
                }

                PutBack(_movement.AnchorX, _movement.AnchorY);
                return false;
            default:
                _logger.LogWarning("Closing the connection of {Name}: movement refused too often ({Violation})", Name,
                    _movement.LastViolation);
                CloseConnection();
                return false;
        }
    }

    /// <summary>
    /// S2-10: false when this chat line reaches <see cref="ChatOptions.FloodLinesPerWindow"/>: dropped,
    /// and with <see cref="ChatFloodAction.Disconnect"/> the connection closes (the original's CHAT_HACK), with
    /// <see cref="ChatFloodAction.Drop"/> it counts on the movement's abuse counter. No allocation while it passes.
    /// </summary>
    internal bool AllowChat()
    {
        if (_chat.FloodLinesPerWindow <= 0) return true;

        var now = Connection.Server.Clock.Elapsed.TotalMilliseconds;
        if (now - _chatWindowStartMs >= _chat.WindowSeconds * 1000.0)
        {
            _chatWindowStartMs = now;
            _chatInWindow = 0;
        }

        if (++_chatInWindow < _chat.FloodLinesPerWindow) return true;

        if (_chat.FloodAction == ChatFloodAction.Disconnect)
        {
            if (_chatInWindow == _chat.FloodLinesPerWindow) // the lines already queued behind it close nothing more
            {
                _logger.LogWarning("Closing the connection of {Name}: chat flood, {Lines} lines in {Window} s", Name,
                    _chatInWindow, _chat.WindowSeconds);
                CloseConnection();
            }

            return false;
        }

        if (_logger.IsEnabled(LogLevel.Debug))
        {
            _logger.LogDebug("Dropped a chat line of {Name}: {Lines} in {Window} s", Name, _chatInWindow,
                _chat.WindowSeconds);
        }

        if (_movement.AddAbuse(now, _droppedChatScore))
        {
            _logger.LogWarning("Closing the connection of {Name}: chat flood", Name);
            CloseConnection();
        }

        return false;
    }

    /// <summary>
    /// The chat commands ("/stat", "/skillup", ...) of this player in <see cref="ChatOptions.WindowSeconds"/>: past
    /// <see cref="ChatOptions.CommandsPerWindow"/> they are dropped silently and count on the movement's abuse counter,
    /// as a dropped chat line. A player in a permission group (a GM) has no limit. No allocation while it passes.
    /// </summary>
    internal bool AllowCommand()
    {
        if (_chat.CommandsPerWindow <= 0 || Groups.Count > 0) return true;

        var now = Connection.Server.Clock.Elapsed.TotalMilliseconds;
        if (now - _commandWindowStartMs >= _chat.WindowSeconds * 1000.0)
        {
            _commandWindowStartMs = now;
            _commandsInWindow = 0;
        }

        if (++_commandsInWindow <= _chat.CommandsPerWindow) return true;

        if (_logger.IsEnabled(LogLevel.Debug))
        {
            _logger.LogDebug("Dropped a command of {Name}: {Commands} in {Window} s", Name, _commandsInWindow,
                _chat.WindowSeconds);
        }

        if (_movement.AddAbuse(now, _droppedChatScore))
        {
            _logger.LogWarning("Closing the connection of {Name}: command flood", Name);
            CloseConnection();
        }

        return false;
    }

    /// <summary>
    /// S2-10: the original's shout checks, before the prisms: from <see cref="ChatOptions.ShoutMinLevel"/> (below,
    /// its message), then <see cref="ChatOptions.ShoutCooldownSeconds"/> after the last shout (dropped silently)
    /// </summary>
    internal bool CanShout()
    {
        if (Player.Level < _chat.ShoutMinLevel)
        {
            this.SendChatInfo($"Precisas de ser nível {_chat.ShoutMinLevel} para poderes usar o Chamar.");
            return false;
        }

        return Connection.Server.Clock.Elapsed.TotalMilliseconds - _lastShoutMs >= _chat.ShoutCooldownSeconds * 1000.0;
    }

    /// <summary>S2-10: a shout went out; the next waits for <see cref="ChatOptions.ShoutCooldownSeconds"/></summary>
    internal void Shouted() => _lastShoutMs = Connection.Server.Clock.Elapsed.TotalMilliseconds;

    /// <summary>
    /// The original's PMCounter, before anything else of a whisper: false when <see cref="ChatOptions.WhispersPerBurst"/>
    /// went out in this burst (see <see cref="Whispered"/>). Dropped, and <see cref="ChatOptions.WhisperFloodAction"/>
    /// closes the connection at once, as there, or counts it as abuse. No allocation while it passes.
    /// </summary>
    internal bool AllowWhisper()
    {
        if (_chat.WhispersPerBurst <= 0) return true;

        var now = Connection.Server.Clock.Elapsed.TotalMilliseconds;
        if (now - _lastWhisperMs >= _chat.WhisperBurstSeconds * 1000.0) _whispersInBurst = 0;
        if (_whispersInBurst < _chat.WhispersPerBurst) return true;

        if (_chat.WhisperFloodAction == ChatFloodAction.Disconnect)
        {
            if (_whispersInBurst++ == _chat.WhispersPerBurst) // the whispers already queued behind it close nothing more
            {
                _logger.LogWarning("Closing the connection of {Name}: whisper flood, {Whispers} in a burst", Name,
                    _chat.WhispersPerBurst + 1);
                CloseConnection();
            }

            return false;
        }

        if (_logger.IsEnabled(LogLevel.Debug)) _logger.LogDebug("Dropped a whisper of {Name}", Name);
        if (_movement.AddAbuse(now, _droppedChatScore))
        {
            _logger.LogWarning("Closing the connection of {Name}: whisper flood", Name);
            CloseConnection();
        }

        return false;
    }

    /// <summary>A whisper to another player went out: it counts on the burst, which goes on for 1 more gap</summary>
    internal void Whispered()
    {
        _whispersInBurst++;
        _lastWhisperMs = Connection.Server.Clock.Elapsed.TotalMilliseconds;
    }

    /// <summary>The original's reach of a player's normal hit (battle_melee_attack), the same for every weapon</summary>
    internal const int MELEE_REACH = 300;

    /// <summary>
    /// S2-04: the reach of this player's normal hit on <paramref name="victim"/>, as the original's battle_melee_attack:
    /// <see cref="MELEE_REACH"/>, or 115 % of the attack range of a melee monster when that is longer (a monster
    /// that hits from further away can be hit back from there)
    /// </summary>
    internal static int MeleeReach(IEntity victim) =>
        victim is MonsterEntity monster && monster.GetBattleType() == EBattleType.MELEE
            ? Math.Max(MELEE_REACH, (int)(monster.Proto.AttackRange * 1.15f))
            : MELEE_REACH;

    /// <summary>
    /// S2-04: false if <paramref name="victim"/> is out of reach of a normal hit from where the server has this
    /// player now (the moves before the attack already ran on the tick), measured as the original, with its
    /// DISTANCE_APPROX. A refused hit does nothing; past the reach by more than
    /// <see cref="BattleOptions.AttackAbuseMargin"/> it also counts on the movement's abuse counter
    /// (<see cref="BattleOptions.RefusedAttacksToKick"/>). Integers only, no allocation: this runs on every hit (rule 5).
    /// </summary>
    internal bool AcceptAttackTarget(IEntity victim)
    {
        // the original's battle_melee_attack skips this for a building; there are none yet
        var distance = MathUtils.DistanceApprox(victim.PositionX - PositionX, victim.PositionY - PositionY);
        var reach = MeleeReach(victim);
        if (distance <= reach) return true;

        OutOfReach(victim, distance, reach);
        return false;
    }

    /// <summary>
    /// A hit, an arrow or a skill refused for the distance: logged, and past <paramref name="reach"/> (the farthest
    /// accepted) by more than <see cref="BattleOptions.AttackAbuseMargin"/> it counts on the movement's abuse
    /// counter (<see cref="BattleOptions.RefusedAttacksToKick"/>)
    /// </summary>
    private void OutOfReach(IEntity victim, long distance, long reach)
    {
        if (_logger.IsEnabled(LogLevel.Debug))
        {
            _logger.LogDebug("Attack of {Name} on {Vid} refused: {Distance} units away, reach {Reach}", Name,
                victim.Vid, distance, reach);
        }

        if (distance > reach + _attackAbuseMargin &&
            _movement.AddAbuse(Connection.Server.Clock.Elapsed.TotalMilliseconds, _refusedAttackScore))
        {
            _logger.LogWarning("Closing the connection of {Name}: attacks out of reach too often", Name);
            CloseConnection();
        }
    }

    /// <summary>The original's DISTANCE_SQRT, which the bow and the skills use (the melee hit uses DISTANCE_APPROX)</summary>
    private int DistanceTo(IEntity other)
    {
        double dx = other.PositionX - PositionX, dy = other.PositionY - PositionY;
        return (int)Math.Sqrt(dx * dx + dy * dy);
    }

    /// <summary>
    /// The farthest an arrow does damage, as the original's CalcArrowDamage: it loses 5 % for every metre (100 units)
    /// past 5 m plus the bow distance bonus, so nothing is left from 25 m plus the bonus on
    /// </summary>
    internal static int BowReach(int bowDistance) => (25 + bowDistance) * 100 - 1;

    /// <summary>
    /// S2-04: false if <paramref name="target"/> is too far for <paramref name="skill"/>, as the original's
    /// ComputeSkill: its TargetRange + 50 (0: any distance). Refused before the cost is paid; past the margin it
    /// counts on the abuse counter, as a hit out of reach.
    /// </summary>
    internal bool AcceptSkillTarget(SkillData skill, IEntity target)
    {
        ArgumentNullException.ThrowIfNull(skill);
        ArgumentNullException.ThrowIfNull(target);
        var distance = DistanceTo(target);
        // a skill with no range of its own reaches as far as the player sees
        var reach = skill.TargetRange > 0 ? skill.TargetRange + 49L : VIEW_DISTANCE; // the original refuses from TargetRange + 50 on
        if (distance <= reach) return true;

        OutOfReach(target, distance, reach);
        return false;
    }

    /// <summary>
    /// The arrow's target, as the original's CHARACTER::FlyTarget: shown to the players around (not the shooter, who
    /// draws it already). Only <see cref="FlyTargeting"/> sets the target of the next <see cref="Shoot"/>.
    /// </summary>
    internal void FlyTarget(uint targetVid, int x, int y, bool add)
    {
        var target = targetVid == 0 ? null : Map?.GetEntity(targetVid);
        if (target is not null)
        {
            (x, y) = (target.PositionX, target.PositionY);
            // AddFlyTargeting's targets are the extra ones of a skill that shoots at several (arrow shower)
            if (add) AddFlyTarget(targetVid);
            else _flyTarget = targetVid;
        }

        var shown = target?.Vid ?? 0;
        foreach (var nearby in NearbyEntities)
        {
            if (nearby is not IPlayerEntity player || player == this) continue;
            if (add)
            {
                player.Connection.Send(new AddProjectilePacket { Shooter = Vid, Target = shown, TargetX = x, TargetY = y });
            }
            else
            {
                player.Connection.Send(new ProjectilePacket { Shooter = Vid, Target = shown, TargetX = x, TargetY = y });
            }
        }
    }

    /// <summary>
    /// The arrow at the target set by <see cref="FlyTarget"/>, as the original's CHARACTER::Shoot (type 0): only a
    /// ninja with a bow and arrows worn; one arrow spent from the worn stack; the branch that is not the archer's pays
    /// 5 SP. The damage is the original's CalcArrowDamage less the resistance to bows. Refused, with nothing spent,
    /// when the target is out of the bow's reach (<see cref="BowReach"/>, counted as a hit out of reach) or hit too
    /// soon (<see cref="IsSpeedHack"/>), where the original spent the arrow for no damage. No allocation but the
    /// packets (rule 5).
    /// </summary>
    internal void Shoot(byte type, PvpManager pvp)
    {
        var vid = _flyTarget;
        _flyTarget = 0;
        if (type > 1)
        {
            ShootSkill((ESkill)type, vid, pvp);
            return;
        }

        if (type != 0 || vid == 0 || CannotUseSkills || Job != EPlayerClass.NINJA) return;

        var victim = Map?.GetEntity(vid);
        if (victim is null || victim == this || victim.Dead) return;
        if (InSafeZone(this, victim)) return;
        if (victim is IPlayerEntity other && !pvp.CanAttack(this, other)) return;

        var equipment = Inventory.EquipmentWindow;
        var arrows = equipment.GetItem(EquipmentSlot.ARROW);
        var bow = equipment.Weapon is { } weapon ? _itemManager.GetItem(weapon.ItemId) : null;
        var arrow = arrows is null ? null : _itemManager.GetItem(arrows.ItemId);
        if (arrows is not { Count: > 0 } || bow is null || !bow.IsType(EItemType.WEAPON) ||
            bow.Subtype != (byte)EWeaponType.BOW || arrow is null || !arrow.IsType(EItemType.WEAPON) ||
            arrow.Subtype != (byte)EWeaponType.ARROW || IsHeld(arrows))
        {
            return;
        }

        var distance = DistanceTo(victim);
        var reach = BowReach(GetBonus(EApplyType.BOW_DISTANCE));
        if (distance > reach)
        {
            OutOfReach(victim, distance, reach);
            return;
        }

        if (IsSpeedHack(victim)) return;

        if (Player.SkillGroup == ESkillGroup.BRANCH_A)
        {
            if (Mana < 5) return;
            Mana -= 5;
            this.SendPoints();
        }

        var damage = ArrowDamage(victim, bow, arrow, distance);
        UseArrow(arrows);
        damage = (int)(damage * (100 - (long)victim.GetPoint(EPoint.RESIST_BOW)) / 100);

        // the original's Damage: a hit from afar can be dodged
        var dodge = victim.GetPoint(EPoint.DODGE);
        if (dodge > 0 && RollInclusive(1, 100) <= dodge) damage = 0;
        victim.Damage(this, EDamageType.NORMAL_RANGE, Math.Max(0, damage));
    }

    /// <summary>
    /// The original's CalcArrowDamage at <paramref name="distance"/>. As the original, the victim's defence grows with
    /// the attacker's defence bonus (the melee hit uses the victim's), and nothing is added for a party: no party
    /// attack bonus yet.
    /// </summary>
    internal int ArrowDamage(IEntity victim, ItemData bow, ItemData arrow, int distance, bool ignoreDefence = false)
    {
        var gap = distance / 100 - 5 - GetBonus(EApplyType.BOW_DISTANCE);
        var percent = Math.Min(100, 100 - gap * 5);
        if (percent <= 0) return 0;

        var level = (int)GetPoint(EPoint.LEVEL);
        var damage = RollInclusive(bow.Values[3], bow.Values[4]) * 2 + arrow.Values[3];
        var attack = (int)GetPoint(EPoint.ATTACK_GRADE) + damage - level * 2;
        attack = (int)(attack * AttackRating(victim)) + level * 2;
        attack += bow.Values[5] * 2;
        attack = (int)(attack * (100 + GetPoint(EPoint.ATTACK_BONUS) + GetPoint(EPoint.MAGIC_ATTACK_BONUS)) / 100);
        attack = CalculateAttackBonus(victim, attack);

        var defence = ignoreDefence
            ? 0
            : (int)(victim.GetPoint(EPoint.DEFENCE_GRADE) * (100 + GetPoint(EPoint.DEFENCE_BONUS)) / 100);
        return Math.Max(0, attack - defence) * percent / 100;
    }

    /// <summary>
    /// One arrow less in the worn stack, as the original's UseArrow; the last one leaves the body. Written behind,
    /// no I/O on the tick.
    /// </summary>
    // ponytail: the original then wears the next stack of the same arrows from the inventory; here the player does
    internal void UseArrow(ItemInstance arrows)
    {
        using var move = MoveScope.BeginNow(MoveReason.Used); // one per shot: it must not allocate
        if (--arrows.Count > 0)
        {
            _writeBehind?.SaveItem(arrows, _session);
            this.SendItem(arrows);
            return;
        }

        _writeBehind?.DeleteItem(arrows.Id, Player.Id, _session);
        RemoveItem(arrows);
        this.SendRemoveItem(arrows.Window, (ushort)arrows.Position);
    }

    /// <summary>
    /// S2-04: the shortest time between two hits on the same target, in ms, as the original's GET_ATTACK_SPEED: the
    /// fastest combo step of the race and the weapon worn (<see cref="ComboSpeeds"/>; 1000 bare-handed) × 100 /
    /// (3 × <see cref="BattleOptions.SpeedHackLimitBonus"/> (240) + the attack speed), halved with a dagger: the 240
    /// leaves legit combos a wide margin. No horses yet, so never the original's +50 when riding.
    /// </summary>
    internal int AttackInterval()
    {
        var weapon = Inventory.EquipmentWindow.Weapon;
        var proto = weapon is null ? null : _itemManager.GetItem(weapon.ItemId);
        var combo = proto is not null && proto.IsType(EItemType.WEAPON)
            ? _comboSpeeds?.Fastest(Player.PlayerClass, (EWeaponType)proto.Subtype) ?? ComboSpeeds.Unloaded
            : 1000;
        var interval = combo * 100 / (_speedHackBonus + AttackSpeed);
        return proto?.Subtype == (byte)EWeaponType.DAGGER ? interval / 2 : interval;
    }

    /// <summary>
    /// S2-04, the original's IS_SPEED_HACK: true (the hit is refused) if this player hits the same target again, or a
    /// target it was the last to hit, sooner than <see cref="AttackInterval"/>. A refused hit counts on the movement's
    /// abuse counter (<see cref="BattleOptions.FastAttacksToKick"/>). No allocation: this runs on every hit (rule 5).
    /// </summary>
    internal bool IsSpeedHack(IEntity victim)
    {
        var target = (Entity)victim;
        var now = Connection.Server.Clock.Elapsed.TotalMilliseconds;
        var limit = AttackInterval();
        var fast = _attackLogVid == target.Vid && now - _attackLogMs < limit;
        _attackLogVid = target.Vid;
        _attackLogMs = now;
        // the original's second check, skipped when the first refused: it also catches two targets in turns
        fast = fast || target.AttackedByPid == Player.Id && now - target.AttackedAtMs < limit;
        target.AttackedByPid = Player.Id;
        target.AttackedAtMs = now;
        if (!fast) return false;

        if (_logger.IsEnabled(LogLevel.Debug))
        {
            _logger.LogDebug("Attack of {Name} on {Vid} refused: faster than {Limit} ms", Name, target.Vid, limit);
        }

        if (_fastAttackScore == 0)
        {
            // as the original's European locales: the speed hack log, no kick
            if (++_fastAttacks % 50 == 0)
            {
                _logger.LogWarning("{Name} sent {Count} attacks too fast", Name, _fastAttacks);
            }
        }
        else if (_movement.AddAbuse(now, _fastAttackScore))
        {
            _logger.LogWarning("Closing the connection of {Name}: attacks too fast too often", Name);
            CloseConnection();
        }

        return true;
    }

    /// <summary>
    /// Puts the character back at a position and shows it again there to itself and to the players around, like
    /// the original's <c>Show</c> (a client ignores move packets about its own character)
    /// </summary>
    private void PutBack(int x, int y)
    {
        Stop();
        PositionX = x;
        PositionY = y;
        ShowAgain();
    }

    /// <summary>Shows the character again where it is, to itself and to the players around</summary>
    private void ShowAgain()
    {
        var remove = new RemoveCharacter { Vid = Vid };
        Connection.Send(remove);
        ShowEntity(Connection);
        foreach (var entity in NearbyEntities)
        {
            if (entity is PlayerEntity player)
            {
                player.Connection.Send(remove);
                ShowEntity(player.Connection);
            }

            entity.ShowEntity(Connection);
        }
    }

    private void CalculateDefence()
    {
        _defence = GetPoint(EPoint.LEVEL) + (uint)Math.Floor(0.8 * GetPoint(EPoint.HT));

        foreach (var slot in Enum.GetValues<EquipmentSlot>())
        {
            var item = Inventory.EquipmentWindow.GetItem(slot);
            if (item is null) continue;
            var proto = _itemManager.GetItem(item.ItemId);
            if (proto is null || !proto.IsType(EItemType.ARMOR)) continue;

            _defence += (uint)proto.Values[1] + (uint)proto.Values[5] * 2;
        }

        _logger.LogDebug("Calculate defence value for {Name}, result: {Defence}", Name, _defence);

        // todo add defence bonus from quests
    }

    // the speeds as the original's points, the whole sum (GetPoint reads it, the character window shows it); the
    // byte properties get them limited, as its GetLimitPoint for the packets and the movement
    private int _movementSpeedPoint = PlayerConstants.DEFAULT_MOVEMENT_SPEED;
    private int _attackSpeedPoint = PlayerConstants.DEFAULT_ATTACK_SPEED;

    private void CalculateMovement()
    {
        // the original's ComputePoints: 100, and the bonuses (APPLY_MOV_SPEED) added as points, not a percentage
        _movementSpeedPoint = PlayerConstants.DEFAULT_MOVEMENT_SPEED + GetBonus(EApplyType.MOV_SPEED);
        MovementSpeed = LimitPoint(_movementSpeedPoint, PLAYER_MOVEMENT_SPEED_LIMIT);
        _logger.LogDebug("Calculate Movement value for {Name}, result: {MovementSpeed}", Name, MovementSpeed);
    }

    private void CalculateAttackSpeed()
    {
        _attackSpeedPoint = PlayerConstants.DEFAULT_ATTACK_SPEED + GetBonus(EApplyType.ATTACK_SPEED);
        AttackSpeed = LimitPoint(_attackSpeedPoint, PLAYER_ATTACK_SPEED_LIMIT);
    }

    public override void Die()
    {
        if (Dead)
        {
            return;
        }

        HpRecovery = SpRecovery = 0; // the potions drunk do not heal the dead, nor the one who comes back
        CurrentQuest?.Cancel(); // a dead player does not go on with a dialog
        SashWindow.Close(this);
        CancelTrade(TradeEnd.Died);
        base.Die();
        ClearAffectsOnDeath();

        var dead = new CharacterDead { Vid = Vid };
        foreach (var entity in NearbyEntities)
        {
            if (entity is PlayerEntity player)
            {
                player.Connection.Send(dead);
            }
        }

        Connection.Send(dead);
    }

    private void SendGuildInfo()
    {
        if (Guild is not null)
        {
            var onlineMemberIds = _world.GetGuildMembers(Guild.Id).Select(x => x.Player.Id).ToArray();
            Connection.SendGuildMembers(Guild.Members, onlineMemberIds);
            Connection.SendGuildRanks(Guild.Ranks);
            Connection.SendGuildInfo(Guild);
            Connection.Send(new GuildName { Id = Guild.Id, Name = Guild.Name });
        }
    }

    public async Task RefreshGuildAsync()
    {
        var guildManager = _scope.ServiceProvider.GetRequiredService<IGuildManager>();
        Guild = await guildManager.GetGuildForPlayerAsync(Player.Id);
        Player.GuildId = Guild?.Id;
        SendGuildInfo();
        this.SendCharacterUpdate();
    }

    public void SetParty(PartyData? party)
    {
        Party = party;
    }

    public void Respawn(bool town)
    {
        if (!Dead)
        {
            return;
        }

        Shop?.Close(this);

        Dead = false;
        HpRecovery = SpRecovery = 0;
        PositionChanged = true; // the aggressive monsters near look at it again (Map.UpdateView)

        if (town && TryGetTownCoordinates(Player.Empire, Map!, out var coordinates))
        {
            Move(coordinates.Value);
        }

        // todo spawn with invisible affect

        this.SendChatCommand("CloseRestartWindow");
        Connection.SetPhase(EPhase.GAME);

        var remove = new RemoveCharacter { Vid = Vid };

        Connection.Send(remove);
        ShowEntity(Connection);

        foreach (var entity in NearbyEntities)
        {
            if (entity is PlayerEntity pe)
            {
                ShowEntity(pe.Connection);
            }

            entity.ShowEntity(Connection);
        }

        Health = PlayerConstants.RESPAWN_HEALTH;
        Mana = PlayerConstants.RESPAWN_MANA;
        this.SendPoints();
    }

    private static bool TryGetTownCoordinates(EEmpire playerEmpire, IMap map,
        [NotNullWhen(true)] out Coordinates? coordinates)
    {
        coordinates = null;
        var townCoordinates = map.TownCoordinates;
        if (townCoordinates is not null)
        {
            coordinates = playerEmpire switch
            {
                EEmpire.CHUNJO => townCoordinates.Chunjo,
                EEmpire.JINNO => townCoordinates.Jinno,
                EEmpire.SHINSOO => townCoordinates.Shinsoo,
                _ => throw new ArgumentOutOfRangeException(nameof(playerEmpire),
                    $"Can't get empire coordinates for empire {playerEmpire}")
            };
            return true;
        }

        return false;
    }

    public void RecalculateStatusPoints()
    {
        var shouldHavePoints = (uint)((Player.Level - 1) * 3);
        var steps = (byte)Math.Floor(
            GetPoint(EPoint.EXPERIENCE) / (double)GetPoint(EPoint.NEEDED_EXPERIENCE) * 4);
        shouldHavePoints += steps;

        if (shouldHavePoints <= Player.GivenStatusPoints)
        {
            // Remove available points if possible
            var tooMuch = Player.GivenStatusPoints - shouldHavePoints;
            if (Player.AvailableStatusPoints < tooMuch)
            {
                tooMuch = Player.AvailableStatusPoints;
            }

            Player.AvailableStatusPoints -= tooMuch;
            Player.GivenStatusPoints -= tooMuch;

            return;
        }

        Player.AvailableStatusPoints += shouldHavePoints - Player.GivenStatusPoints;
        Player.GivenStatusPoints = shouldHavePoints;
    }

    private bool CheckLevelUp()
    {
        var exp = GetPoint(EPoint.EXPERIENCE);
        var needed = GetPoint(EPoint.NEEDED_EXPERIENCE);

        if (needed > 0 && exp >= needed)
        {
            SetPoint(EPoint.EXPERIENCE, exp - needed);
            LevelUp();

            if (!CheckLevelUp())
            {
                this.SendPoints();
            }

            return true;
        }

        RecalculateStatusPoints();
        return false;
    }

    private void LevelUp(int level = 1)
    {
        if (Player.Level + level > _experienceManager.MaxLevel)
        {
            return;
        }

        AddPoint(EPoint.SKILL, level);
        AddPoint(EPoint.SUB_SKILL, level < 10 ? 0 : level - Math.Max((int)Player.Level, 9));

        Player.Level = (byte)(Player.Level + level);

        // Each level-up draws its HP/SP gain once and keeps it; the level-up also refills HP and SP
        for (var i = 0; i < level; i++)
        {
            var (hp, sp) = RollLevelGain();
            Player.RandomHp += hp;
            Player.RandomSp += sp;
        }

        RecalculateMaxHpSp();
        Health = GetPoint(EPoint.MAX_HP);
        Mana = GetPoint(EPoint.MAX_SP);

        if (Player.Level >= PlayerSkills.MINIMUM_LEVEL && (byte)Player.SkillGroup == 0)
        {
            this.SendChatInfo("Já podes escolher o teu caminho de habilidades! Abre a janela de Habilidades (K) e escolhe o Grupo 1 ou o Grupo 2.");
        }

        // todo: animation (I think this actually is a quest sent by the server on character login and not an actual packet at this stage)

        foreach (var entity in NearbyEntities)
        {
            if (entity is not IPlayerEntity other) continue;
            this.SendCharacterAdditional(other.Connection);
        }

        RecalculateStatusPoints();
        this.SendPoints();
    }

    /// <summary>
    /// The attack grade as the original (CHARACTER::ComputePoints): twice the level plus the job's stat attack,
    /// <c>(4·ST + 2·stat) / 3</c> with the job's <see cref="Job.AttackStatus"/> (ST for warrior and sura, which gives
    /// 2·ST; DX for the ninja; IQ for the shaman). Mounted, the stat attack is at least 2·ST and the horse level adds
    /// a thirtieth of the attack per level (a sixtieth for a sura of skill group 1). Then the attack grade bonus.
    /// </summary>
    internal static uint AttackGrade(uint level, uint st, uint jobStat, int bonus, bool mounted = false,
        uint horseLevel = 0, bool suraGroup1 = false)
    {
        var stat = (4L * st + 2L * jobStat) / 3;
        if (mounted && stat < 2L * st)
        {
            stat = 2L * st; // a job stat set low does not weaken a rider
        }

        var attack = 2L * level + stat;
        if (mounted)
        {
            attack += attack * horseLevel / (suraGroup1 ? 60 : 30);
        }

        return (uint)Math.Clamp(attack + bonus, 0, uint.MaxValue);
    }

    public override void Update(TickContext ctx)
    {
        if (Map is null) return; // We don't have a map yet so we aren't spawned

        base.Update(ctx);
        Trade?.CheckDistance(this); // only the two players of a trade do any work here

        _lastSnapshot ??= ctx.Timestamp;
        if (ctx.ElapsedSince(_lastSnapshot.Value) >= _snapshotInterval)
        {
            _lastSnapshot = ctx.Timestamp;
            SavePlayerSnapshot();
        }

        // the original counts the whole minutes at each save, with the position at that moment; here each whole
        // minute on the tick, the rest carried to the next
        _alignmentMinuteStart ??= ctx.Timestamp;
        var minutes = (int)ctx.ElapsedSince(_alignmentMinuteStart.Value).TotalMinutes;
        if (minutes > 0)
        {
            _alignmentMinuteStart = ctx.Clock.Advance(_alignmentMinuteStart.Value, TimeSpan.FromMinutes(minutes));
            AddAlignment(AlignmentRules.PlayTime(minutes, Alignment,
                HasUniqueItemEquipped(AlignmentRules.FasterByTimeItem), this.PositionIsAttr(EMapAttributes.NON_PVP)));
        }

        RemoveExpired();
        if (ctx.ElapsedSince(_lastExpiryCheck) >= ExpiryCheckInterval)
        {
            _lastExpiryCheck = ctx.Timestamp;
            CheckExpiry();
        }

        var hpOrSpChanged = false;

        var maxHp = GetPoint(EPoint.MAX_HP);
        if (Health < maxHp && !Dead)
        {
            var inCombat = _lastDamagedTick > 0 &&
                           (Environment.TickCount64 - _lastDamagedTick) < COMBAT_REGEN_PAUSE_MS;
            if (inCombat)
            {
                // Reset timer so the 3-second interval begins fresh once combat ends.
                _lastHealthRegenTime = null;
            }
            else if (!_lastHealthRegenTime.HasValue)
            {
                // start counting interval only from first viable reset
                _lastHealthRegenTime = ctx.Timestamp;
            }
            else if (ctx.ElapsedSince(_lastHealthRegenTime.Value) >= HealthRegenInterval)
            {
                var factor = State == EEntityState.IDLE ? 0.05 : 0.01;
                Health = Math.Min((int)maxHp, Health + 15 + (int)(maxHp * factor));
                hpOrSpChanged = true;

                _lastHealthRegenTime = RegenDue(ctx, _lastHealthRegenTime.Value, HealthRegenInterval);
            }
        }

        var maxSp = GetPoint(EPoint.MAX_SP);
        if (Mana < maxSp && !Dead)
        {
            if (!_lastManaRegenTime.HasValue)
            {
                // start counting interval only from first viable reset
                _lastManaRegenTime = ctx.Timestamp;
            }
            else if (ctx.ElapsedSince(_lastManaRegenTime.Value) >= ManaRegenInterval)
            {
                var factor = State == EEntityState.IDLE ? 0.05 : 0.01;
                Mana = Math.Min((int)maxSp, Mana + 15 + (int)(maxSp * factor));
                hpOrSpChanged = true;

                _lastManaRegenTime = RegenDue(ctx, _lastManaRegenTime.Value, ManaRegenInterval);
            }
        }

        if (HpRecovery > 0 || SpRecovery > 0)
        {
            RecoverFromPotions(ctx, ref hpOrSpChanged);
        }

        if (hpOrSpChanged)
        {
            this.SendPoints();
        }
    }

    /// <summary>Each second the pools give back 7 % of the maximum at most; full, they empty</summary>
    private void RecoverFromPotions(TickContext ctx, ref bool changed)
    {
        if (Dead)
        {
            HpRecovery = SpRecovery = 0;
            return;
        }

        if (_lastRecovery is not { } last)
        {
            _lastRecovery = ctx.Timestamp;
            return;
        }

        if (ctx.ElapsedSince(last) < TimeSpan.FromSeconds(1)) return;
        _lastRecovery = ctx.Timestamp;

        var (maxHp, maxSp) = ((long)GetPoint(EPoint.MAX_HP), (long)GetPoint(EPoint.MAX_SP));
        if (HpRecovery > 0)
        {
            var step = Health >= maxHp ? HpRecovery : PlayerUtils.Potions.Step(HpRecovery, maxHp);
            if (Health < maxHp) Health = Math.Min(maxHp, Health + step);
            HpRecovery -= step;
            changed = true;
        }

        if (SpRecovery > 0)
        {
            var step = Mana >= maxSp ? SpRecovery : PlayerUtils.Potions.Step(SpRecovery, maxSp);
            if (Mana < maxSp) Mana = Math.Min(maxSp, Mana + step);
            SpRecovery -= step;
            changed = true;
        }
    }

    /// <summary>
    /// Where the next interval counts from: when this one was due, not the tick that noticed it, or every interval
    /// would last up to a tick more, whatever the tick rate. After a pause of a whole interval it starts over: no burst
    /// </summary>
    private static ServerTimestamp RegenDue(TickContext ctx, ServerTimestamp last, TimeSpan interval)
    {
        var due = ctx.Clock.Advance(last, interval);
        return ctx.ElapsedSince(due) < interval ? due : ctx.Timestamp;
    }

    /// <summary>
    /// Expired (<see cref="IsExpired"/>), in the sash window, in the trade window or with a write in flight (<see cref="Inventory.Mark"/>):
    /// it stays where it is
    /// </summary>
    internal bool IsHeld(ItemInstance item) =>
        IsExpired(item) || SashWindow.Holds(item) || Trade?.Holds(this, item) == true ||
        (Inventory is Inventory bag && bag.IsBusy(item));

    internal Inventory Bag => (Inventory)Inventory;

    /// <summary>
    /// Past the end of its duration: it only leaves through the expiry (<see cref="CheckExpiry"/>). Moving, using,
    /// dropping, selling, giving it or a quest taking it is refused, from its end on and while its delete is in flight, so no write puts
    /// its row back (a move saves the row) and nothing is paid for it. A clock not started yet is not past its end.
    /// </summary>
    internal bool IsExpired(ItemInstance item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (_itemManager.GetItem(item.ItemId) is not { } proto) return false;
        foreach (var limit in proto.Limits)
        {
            var started = (ELimitType)limit.Type switch
            {
                ELimitType.REAL_TIME => item.Sockets[0] != 0,
                ELimitType.REAL_TIME_START_FIRST_USE => item.Sockets[1] != 0,
                _ => (bool?)null,
            };
            if (started is { } s) return s && _time.GetUtcNow().ToUnixTimeSeconds() > item.Sockets[0];
        }

        return false;
    }

    /// <summary>The last expiry delete started (<see cref="CheckExpiry"/>); tests wait on it</summary>
    internal Task ExpiryInFlight { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Items with a duration in their proto limits, as the original (item.cpp, char_item.cpp). REAL_TIME: socket 0 is
    /// the end (unix seconds), from when the item is first seen here if it has none. REAL_TIME_START_FIRST_USE: the
    /// clock starts when it is first worn (socket 1, the uses), socket 0 holding the duration until then. An item past
    /// its end is deleted in the database first, then taken out of memory (<see cref="RemoveExpired"/>).
    /// No allocation and no I/O here: only the write-behind queue is given work.
    /// </summary>
    private void CheckExpiry()
    {
        if (_deadLettered) return; // see PersistAsync
        var now = _time.GetUtcNow().ToUnixTimeSeconds();
        if (Inventory is Inventory bag)
        {
            var items = bag.ItemList;
            for (var i = 0; i < items.Count; i++) CheckExpiry(items[i], now, false);
        }

        foreach (var slot in WornSlots)
        {
            if (Inventory.EquipmentWindow.GetItem(slot) is { } item) CheckExpiry(item, now, true);
        }
    }

    private void CheckExpiry(ItemInstance item, long now, bool worn)
    {
        var proto = _itemManager.GetItem(item.ItemId);
        if (proto is null) return;
        foreach (var limit in proto.Limits)
        {
            var type = (ELimitType)limit.Type;
            if (type is not (ELimitType.REAL_TIME or ELimitType.REAL_TIME_START_FIRST_USE)) continue;

            var sockets = item.Sockets;
            var started = type == ELimitType.REAL_TIME ? sockets[0] != 0 : sockets[1] != 0;
            if (!started)
            {
                if (type == ELimitType.REAL_TIME_START_FIRST_USE && !worn) return;
                var duration = type == ELimitType.REAL_TIME_START_FIRST_USE && sockets[0] != 0 ? sockets[0] :
                    limit.Value != 0 ? (long)limit.Value : DEFAULT_ITEM_DURATION;
                sockets[0] = (int)Math.Min(int.MaxValue, now + duration);
                if (type == ELimitType.REAL_TIME_START_FIRST_USE) sockets[1] = 1;
                _writeBehind?.SaveItem(item, _session);
                this.SendItem(item);
            }
            else if (now > sockets[0] && !_expiring.Contains(item) && !Bag.IsBusy(item)) // a write in flight ends first
            {
                _expiring.Add(item);
                Bag.Mark(item); // until its row is gone (RemoveExpired) or the delete failed (_expireFailed)
                ExpiryInFlight = ExpireAsync(item);
            }

            return;
        }
    }

    // Off the tick after the first await: only the database and the cache, memory is the tick's (RemoveExpired)
    private async Task ExpireAsync(ItemInstance item)
    {
        using var move = MoveScope.Begin(MoveReason.Expired);
        try
        {
            await _itemRepository.DeleteItemAsync(item).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            // refused (dead letter: the player is disconnected and gets it back on login, where it expires again);
            // it stays in _expiring, so this session does not try again
            _logger.LogError(e, "Could not delete the expired item {ItemId}", item.Id);
            _expireFailed.Enqueue(item);
            return;
        }

        _expired.Enqueue(item);
        try
        {
            await item.DestroyAsync(_cacheManager).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            _logger.LogWarning(e, "Could not remove the expired item {ItemId} from the cache", item.Id);
        }
    }

    /// <summary>Tick: the items whose rows are gone leave the inventory or the body (the look is sent again)</summary>
    private void RemoveExpired()
    {
        while (_expireFailed.TryDequeue(out var failed)) Bag.Unmark(failed);
        while (_expired.TryDequeue(out var item))
        {
            Bag.Unmark(item);
            _expiring.Remove(item);
            // only where it still is: a slot's new item is not touched
            if (!ReferenceEquals(GetItem(item.Window, (ushort)item.Position), item)) continue;
            RemoveItem(item);
            this.SendRemoveItem(item.Window, (ushort)item.Position);
        }
    }

    public override EBattleType GetBattleType()
    {
        return EBattleType.MELEE;
    }

    public override int GetMinDamage()
    {
        var weapon = Inventory.EquipmentWindow.Weapon;
        if (weapon is null) return 0;
        var item = _itemManager.GetItem(weapon.ItemId);
        if (item is null) return 0;
        return item.Values[3];
    }

    public override int GetMaxDamage()
    {
        var weapon = Inventory.EquipmentWindow.Weapon;
        if (weapon is null) return 0;
        var item = _itemManager.GetItem(weapon.ItemId);
        if (item is null) return 0;
        return item.Values[4];
    }

    public override int GetBonusDamage()
    {
        var weapon = Inventory.EquipmentWindow.Weapon;
        if (weapon is null) return 0;
        var item = _itemManager.GetItem(weapon.ItemId);
        if (item is null) return 0;
        return item.Values[5];
    }

    public int Alignment => Player.Alignment;

    public void AddAlignment(int amount)
    {
        var before = Player.Alignment;
        Player.Alignment = AlignmentRules.Clamp((long)before + amount);
        if (before / 10 != Player.Alignment / 10)
        {
            this.SendCharacterUpdate();
        }
    }

    public override void AddPoint(EPoint point, int value)
    {
        if (value == 0)
        {
            return;
        }

        switch (point)
        {
            case EPoint.LEVEL:
                LevelUp(value);
                break;
            case EPoint.EXPERIENCE:
                if (_experienceManager.GetNeededExperience((byte)GetPoint(EPoint.LEVEL)) == 0)
                {
                    // we cannot add experience if no level up is possible
                    return;
                }

                var before = Player.Experience;
                if (value < 0 && Player.Experience <= -value)
                {
                    Player.Experience = 0;
                }
                else
                {
                    Player.Experience = (uint)(Player.Experience + value);
                }

                if (value > 0)
                {
                    var partialLevelUps = CalcPartialLevelUps(before, GetPoint(EPoint.EXPERIENCE),
                        GetPoint(EPoint.NEEDED_EXPERIENCE));
                    if (partialLevelUps > 0)
                    {
                        Health = GetPoint(EPoint.MAX_HP);
                        Mana = GetPoint(EPoint.MAX_SP);
                        for (var i = 0; i < partialLevelUps; i++)
                        {
                            RecalculateStatusPoints();
                        }
                    }

                    CheckLevelUp();
                }

                break;
            case EPoint.GOLD:
                var gold = Player.Gold + value;
                Player.Gold = (uint)Math.Min(uint.MaxValue, Math.Max(0, gold));
                SavePlayerSnapshot();
                break;
            case EPoint.ST:
                Player.St += (byte)value;
                break;
            case EPoint.DX:
                Player.Dx += (byte)value;
                break;
            case EPoint.HT:
                Player.Ht += (byte)value;
                RecalculateMaxHpSp();
                break;
            case EPoint.IQ:
                Player.Iq += (byte)value;
                RecalculateMaxHpSp();
                break;
            case EPoint.HP:
                if (value <= 0)
                {
                    // 0 gets ignored by client
                    // Setting the Hp to 0 does not register as killing the player
                }
                else if (value > GetPoint(EPoint.MAX_HP))
                {
                    Health = GetPoint(EPoint.MAX_HP);
                }
                else
                {
                    Health = value;
                }

                break;
            case EPoint.SP:
                if (value <= 0)
                {
                    // 0 gets ignored by client
                }
                else if (value > GetPoint(EPoint.MAX_SP))
                {
                    Mana = GetPoint(EPoint.MAX_SP);
                }
                else
                {
                    Mana = value;
                }

                break;
            case EPoint.STATUS_POINTS:
                Player.AvailableStatusPoints += (uint)value;
                break;
            case EPoint.STAT_RESET_COUNT:
                Player.StatResetCount = (uint)Math.Max(0, Player.StatResetCount + value);
                break;
            case EPoint.SKILL:
                Player.AvailableSkillPoints += (uint)value;
                break;
            case EPoint.PLAY_TIME:
                Player.PlayTime += (uint)value;
                break;
            default:
                _logger.LogError("Failed to add point to {Point}, unsupported", point);
                break;
        }
    }

    internal static int CalcPartialLevelUps(uint before, uint after, uint requiredForNextLevel)
    {
        if (after >= requiredForNextLevel) return 0;

        const int CHUNK_AMOUNT = 4;
        var chunk = requiredForNextLevel / CHUNK_AMOUNT;
        var beforeChunk = (int)(before / (float)chunk);
        var afterChunk = (int)(after / (float)chunk);

        return afterChunk - beforeChunk;
    }

    public override void SetPoint(EPoint point, uint value)
    {
        switch (point)
        {
            case EPoint.LEVEL:
                var targetLevel = Math.Max((uint)1, value);

                if (_experienceManager.MaxLevel > 0)
                {
                    targetLevel = Math.Min(targetLevel, _experienceManager.MaxLevel);
                }

                if (targetLevel == Player.Level)
                {
                    break;
                }

                if (_experienceManager.MaxLevel == 0)
                {
                    // Fallback for setups without exp.csv: allow explicit GM level assignment.
                    Player.Level = (byte)targetLevel;
                    RecalculateStatusPoints();
                }
                else if (targetLevel > Player.Level)
                {
                    LevelUp((int)(targetLevel - Player.Level));
                }
                else
                {
                    Player.Level = (byte)targetLevel;
                    RecalculateStatusPoints();
                }

                // Setting the level (GM) redraws the gain like the original's point reset:
                // one draw times the levels above 1
                var (hp, sp) = RollLevelGain();
                Player.RandomHp = (uint)(Player.Level - 1) * hp;
                Player.RandomSp = (uint)(Player.Level - 1) * sp;
                RecalculateMaxHpSp();

                this.SendCharacterUpdate();
                break;
            case EPoint.EXPERIENCE:
                Player.Experience = value;
                CheckLevelUp();
                break;
            case EPoint.GOLD:
                Player.Gold = value;
                SavePlayerSnapshot();
                break;
            case EPoint.PLAY_TIME:
                Player.PlayTime = value;
                break;
            case EPoint.SKILL:
                Player.AvailableSkillPoints = (byte)value;
                break;
            default:
                _logger.LogError("Failed to set point to {Point}, unsupported", point);
                break;
        }
    }

    private void Inventory_OnSlotChanged(object? sender, SlotChangedEventArgs args)
    {
        RecalculateEquipmentBonus();
        switch (args.Slot)
        {
            case EquipmentSlot.WEAPON:
                if (args.ItemInstance is not null)
                {
                    var item = _itemManager.GetItem(args.ItemInstance.ItemId);
                    Player.MinWeaponDamage = item?.MinWeaponDamage ?? 0;
                    Player.MaxWeaponDamage = item?.MaxWeaponDamage ?? 0;
                }
                else
                {
                    Player.MinWeaponDamage = 0;
                    Player.MaxWeaponDamage = 0;
                }

                break;
        }
    }

    public override uint GetPoint(EPoint point)
    {
        switch (point)
        {
            case EPoint.LEVEL:
                return Player.Level;
            case EPoint.EXPERIENCE:
                return Player.Experience;
            case EPoint.NEEDED_EXPERIENCE:
                return _experienceManager.GetNeededExperience(Player.Level);
            case EPoint.HP:
                return (uint)Health;
            case EPoint.SP:
                return (uint)Mana;
            case EPoint.MAX_HP:
                return MaxWithBonus(Player.MaxHp, EApplyType.MAX_HP, EApplyType.MAX_HP_PCT, 3500);
            case EPoint.MAX_SP:
                return MaxWithBonus(Player.MaxSp, EApplyType.MAX_SP, EApplyType.MAX_SP_PCT, 800);
            case EPoint.ST:
                return Player.St;
            case EPoint.HT:
                return Player.Ht;
            case EPoint.DX:
                return Player.Dx;
            case EPoint.IQ:
                return Player.Iq;
            case EPoint.ATTACK_SPEED: // the whole sum, as the original's GetPoint (a point is unsigned here)
                return (uint)Math.Max(_attackSpeedPoint, 0);
            case EPoint.MOVE_SPEED:
                return (uint)Math.Max(_movementSpeedPoint, 0);
            case EPoint.GOLD:
                return Player.Gold;
            case EPoint.MIN_WEAPON_DAMAGE:
                return Player.MinWeaponDamage;
            case EPoint.MAX_WEAPON_DAMAGE:
                return Player.MaxWeaponDamage;
            case EPoint.MIN_ATTACK_DAMAGE:
                return Player.MinAttackDamage;
            case EPoint.MAX_ATTACK_DAMAGE:
                return Player.MaxAttackDamage;
            case EPoint.ATTACK_GRADE:
                // ponytail: never mounted until the mounts (F2-06) exist
                return AttackGrade(GetPoint(EPoint.LEVEL), GetPoint(EPoint.ST),
                    _jobManager.Get(Player.PlayerClass)?.AttackStatus is EPoint stat and (EPoint.ST or EPoint.DX or
                        EPoint.IQ or EPoint.HT)
                        ? GetPoint(stat)
                        : GetPoint(EPoint.ST), GetBonus(EApplyType.ATT_GRADE_BONUS));
            case EPoint.DEFENCE:
            case EPoint.DEFENCE_GRADE:
                return _defence + (uint)Math.Max(0,
                    GetBonus(EApplyType.DEF_GRADE_BONUS) + GetBonus(EApplyType.DEF_GRADE));
            case EPoint.STATUS_POINTS:
                return Player.AvailableStatusPoints;
            case EPoint.STAT_RESET_COUNT:
                return Player.StatResetCount;
            case EPoint.PLAY_TIME:
                return (uint)TimeSpan.FromMilliseconds(Player.PlayTime).TotalMinutes;
            case EPoint.SKILL:
                return Player.AvailableSkillPoints;
            case EPoint.SUB_SKILL:
                return 1;
            case EPoint.HORSE_SKILL:
                return 0;
            default:
                if (_pointToApply.TryGetValue(point, out var applyType))
                {
                    var bonus = GetBonus(applyType);
                    return bonus > 0 ? (uint)bonus : 0;
                }

                // once per point: the hit reads ATTACK_BONUS and others on every attack, and this logged each time,
                // with a new array of every EPoint to check it (rule 5 and 8)
                if ((uint)point < (uint)_unimplementedLogged.Length && !_unimplementedLogged[(int)point] &&
                    Enum.IsDefined(point))
                {
                    _unimplementedLogged[(int)point] = true;
                    _logger.LogWarning("Point {Point} is not implemented on player (logged once)", point);
                }

                return 0;
        }
    }

    private async Task PersistAsync()
    {
        // The logout save is a unit of its own, whatever flow began it (a kick or a close inside a write unit)
        _writeBehind?.DetachUnit();
        if (_deadLettered)
        {
            return; // memory has a change the database refused; the next login reads the database
        }

        await _dbLock.WaitAsync();
        try
        {
            // despawned and disposed by the tick: the save that ran with the despawn already has everything
            if (Volatile.Read(ref _scopeDisposed) == 1) return;

            using (var unit = BeginWriteUnit())
            {
                // Skills, the time left of the affects (the original's SaveAffect at logout) and the character in
                // one transaction, after what was queued before (FIFO). On the tick: only the logout
                // (World.DespawnPlayerAsync) gets here, and it runs there (S1-60, S1-53)
                Skills.Save();
                SaveAffects();
                SyncPosition();
                var playerManager = _scope.ServiceProvider.GetRequiredService<IPlayerManager>();
                await playerManager.SetPlayerAsync(Player);
                try
                {
                    await unit.CommitAsync();
                }
                catch (DeadLetterException e) when (e.InnerException is null && _deadLettered)
                {
                    return; // discarded: an earlier change (a book read) was refused; memory has it, the next login reads the database
                }
            }

            _saved = true;
            // The character is in the database: a bar it refuses (alone, queued behind it) must neither disconnect
            // nor fail the warp. It is not in the unit: refused with the character, it would take it along.
            _exiting = true;
            try
            {
                await QuickSlotBar.PersistAsync();
            }
            catch (Exception e)
            {
                _logger.LogError(e, "Saving the quick slots of {Name} failed", Name);
            }
        }
        finally
        {
            _dbLock.Release();
            // Dekker with Dispose (flag store, then count load in Wait(0), which has a lock-free fast path):
            // without the barrier this load can pass the release and both sides miss the scope
            Thread.MemoryBarrier();
            // Dispose ran while this save held the lock: it left the scope to us
            if (_disposeRequested) TryDisposeScope();
        }
    }

    /// <summary>
    /// Disposes _scope (its DbContext) unless a save holds it; then the save does it when it ends. Never waits:
    /// Dispose runs in the tick (Map.Update), and a second OnCloseAsync can still be saving this player on its
    /// connection thread. Disposing under it closed the SQLite connection with an active statement ("Tick failed",
    /// SQLite Error 5) or failed the save with ObjectDisposedException.
    /// </summary>
    private void TryDisposeScope()
    {
        if (!_dbLock.Wait(0)) return; // try-acquire, never blocks: the holder sees _disposeRequested on release
        try
        {
            if (Interlocked.Exchange(ref _scopeDisposed, 1) == 0) _scope.Dispose();
        }
        finally
        {
            _dbLock.Release();
        }
    }

    /// <summary>Queues the player row and waits for its commit; throws if it was refused or the player is dead-lettered</summary>
    internal Task SavePlayerCommittedAsync()
    {
        if (_writeBehind is null)
        {
            return Task.CompletedTask;
        }

        if (_deadLettered)
        {
            throw new DeadLetterException("A change of this player was refused before (write-behind dead letter)");
        }

        SyncPosition();
        return _writeBehind.SavePlayerCommittedAsync(Player, _session);
    }

    /// <summary>
    /// Queues a copy of the player row (no I/O, safe in the tick). Also on every gold change, so the queue (FIFO)
    /// commits a loss before the gain that follows it (drop then pickup, pay then get the item): no dupe after a
    /// crash. Code that moves value between an item and gold does it in one unit (<see cref="BeginWriteUnit"/>).
    /// </summary>
    // ponytail: the tick snapshot and a handler's (shop unit) run on different threads until S1-01; a tick
    // snapshot in the middle of a unit can be queued before it.
    internal void SavePlayerSnapshot()
    {
        if (_deadLettered || _handedOver)
        {
            return; // see PersistAsync
        }

        SyncPosition();
        _writeBehind?.SavePlayer(Player, _session);
    }

    private void SyncPosition() => (Player.PositionX, Player.PositionY) = WarpTo ?? (PositionX, PositionY);

    // The database refused a change of this player (ADR-003): the next login reads it from the database again
    private void OnDeadLettered(uint playerId, long session)
    {
        if (playerId == Player.Id && session == SessionNumber && !_exiting)
        {
            _deadLettered = true;
            _logger.LogError("Disconnecting player {PlayerId}: a change of it could not be saved", playerId);
            Connection.Close();
        }
    }

    /// <summary>
    /// A later selection of this character holds the database: this session writes nothing more and ends. Unlike a
    /// refused bar (<see cref="_exiting"/>) this also counts after the character was committed: the warp that follows
    /// would send the client to a core that reads what the later session left, and this one is not the session of the
    /// character any more.
    /// </summary>
    private void OnSuperseded(uint playerId, long session)
    {
        if (playerId == Player.Id && session == SessionNumber)
        {
            _deadLettered = true;
            _logger.LogWarning("Closing player {PlayerId}: the character was selected again", playerId);
            Connection.Close();
        }
    }

    /// <summary>Queues the skill's row (no I/O): inside <see cref="BeginWriteUnit"/> it goes with the unit</summary>
    internal void SaveSkill(Skill skill)
    {
        if (!_deadLettered) _writeBehind?.SaveSkill(skill, _session);
    }

    /// <summary>Queues the state of a quest (no I/O): inside <see cref="BeginWriteUnit"/> it goes with the unit</summary>
    internal void SaveQuestState(QuestStateData state)
    {
        if (!_deadLettered) _writeBehind?.SaveQuestState(Player.Id, state, _session);
    }

    internal IItemManager ItemManager => _itemManager;

    internal ILogger PlayerLogger => _logger;

    internal PlayerSession? Session => _session;

    /// <summary>
    /// Can be in a trade now, and keep being: alive, in the world, not leaving (quit, warp, close), this session the
    /// live one for the database and the queue taking writes. Checked when a trade is accepted and again when it is done.
    /// </summary>
    internal bool CanKeepTrade => Map is not null && CanReceiveReward;

    /// <summary>Alive, not leaving, this session the live one and the queue taking writes: what a quest reward needs</summary>
    internal bool CanReceiveReward =>
        !Dead && !LeftTheGame && WarpTo is null && !_handedOver && !_exiting && !_deadLettered &&
        !ConnectionClosed && (_writeBehind is null || _writeBehind.Accepting && _writeBehind.IsCurrent(_session));

    /// <summary>A quest reward waits for the database: no other is given meanwhile</summary>
    internal bool RewardPending { get; set; }

    /// <summary>Queues the row of an item (no I/O): inside <see cref="BeginWriteUnit"/> it goes with the unit</summary>
    internal void QueueItem(ItemInstance item)
    {
        if (!_deadLettered) _writeBehind?.SaveItem(item, _session);
    }

    /// <summary>Can start a trade: <see cref="CanKeepTrade"/> and no shop, dialog or window of an NPC open</summary>
    internal bool CanStartTrade =>
        CanKeepTrade && Shop is null && CurrentQuest is null && !SashWindow.IsOpen;

    /// <summary>Trades done in memory whose write the database has not decided yet: nothing the trade gave is spent meanwhile</summary>
    internal int PendingTrades { get; set; }

    private long? _lastTradeOpen;

    /// <summary>At most one trade opened a second by the same player (the click that opens it sends two packets)</summary>
    internal bool TryOpenTrade()
    {
        var now = _time.GetTimestamp();
        if (_lastTradeOpen is { } last && _time.GetElapsedTime(last, now) < TimeSpan.FromSeconds(1)) return false;
        _lastTradeOpen = now;
        return true;
    }

    /// <summary>The trade ends because this player died or leaves (no-op when there is none)</summary>
    internal void CancelTrade(TradeEnd why) => Trade?.Abort(this, why);

    /// <summary>
    /// Memory may have what the database does not (a trade it did not take): this session writes nothing more and
    /// the connection closes, so the next login reads the database. As the queue does for a dead letter.
    /// </summary>
    internal void AbortSession(string why)
    {
        _deadLettered = true;
        _logger.LogError("Closing the session of {PlayerId}: {Why}", Player.Id, why);
        Connection.Close();
    }

    /// <summary>
    /// Queues the trade of two players as one write unit (items with the session of their new owner, the row of both
    /// characters). No I/O; the task is the database's answer.
    /// </summary>
    internal static Task QueueTradeAsync(PlayerEntity first, PlayerEntity second,
        IReadOnlyList<(ItemInstance Item, PlayerSession? Session)> items)
    {
        first.SyncPosition();
        second.SyncPosition();
        return first._writeBehind?.QueueTradeAsync(items, first.Player, first._session, second.Player,
            second._session) ?? Task.CompletedTask;
    }

    /// <summary>Changes until the scope is disposed reach the database together (see <see cref="Shop"/>)</summary>
    internal WriteBehindQueue.UnitScope BeginWriteUnit() => _writeBehind?.BeginUnit() ?? default;

    protected override void OnNewNearbyEntity(IEntity entity)
    {
        ArgumentNullException.ThrowIfNull(entity);
        entity.ShowEntity(Connection);
    }

    protected override void OnRemoveNearbyEntity(IEntity entity)
    {
        ArgumentNullException.ThrowIfNull(entity);
        entity.HideEntity(Connection);
    }

    public async Task DropItemAsync(ItemInstance item, byte count)
    {
        ArgumentNullException.ThrowIfNull(item);
        using var move = MoveScope.Begin(MoveReason.Dropped);
        if (count > item.Count)
        {
            return;
        }

        if (count == 0)
        {
            count = item.Count; // like the original: 0 drops the whole stack, never a 0-count item
        }

        if (!CanUnequip(item))
        {
            return; // the weapon stays on under a weapon costume (F2-05)
        }

        if (!TryTakeDrop())
        {
            return;
        }

        Bag.Mark(item);
        try
        {
            await DropMarkedAsync(item, count);
        }
        finally
        {
            Bag.Unmark(item);
        }
    }

    private async Task DropMarkedAsync(ItemInstance item, byte count)
    {
        if (item.Count == count)
        {
            // Like DestroyItemAsync: the database first (if it throws, nothing changed); once the row is gone the
            // item is on the ground, even if the cache cleanup throws.
            var removed = false;
            try
            {
                // Delete only this instance (by Guid; the vnum would hit every stack of the same item).
                await _itemRepository.DeleteItemAsync(item);
                RemoveItem(item);
                this.SendRemoveItem(item.Window, (ushort)item.Position);
                removed = true;
                await item.DestroyAsync(_cacheManager);
            }
            finally
            {
                if (removed)
                {
                    // Its row is gone and the ground item keeps its id: pickup inserts the row again (the queue inserts
                    // what it does not find), and the movement log follows one item from the drop to whoever takes it.
                    (Map as Map)?.AddGroundItem(item, PositionX, PositionY);
                }
            }

        }
        else
        {
            item.Count -= count;
            try
            {
                await _itemRepository.SaveItemToDatabaseAsync(item);
            }
            catch
            {
                item.Count += count; // nothing was written: the stack stays as it was
                throw;
            }

            this.SendItem(item);

            try
            {
                var proto = _itemManager.GetItem(item.ItemId);
                if (proto is null)
                {
                    _logger.LogCritical("Failed to find proto {ProtoId} for instanced item {ItemId}",
                        item.ItemId, item.Id);
                    return;
                }

                // The split part is the same item: it keeps the sockets and bonuses of the stack
                var part = _itemManager.CreateItem(proto, count);
                part.SplitFrom = item.Id;
                part.Sockets = [.. item.Sockets];
                part.Attributes = [.. item.Attributes];
                (Map as Map)?.AddGroundItem(part, PositionX, PositionY);
            }
            finally
            {
                // the row is stored; its cache entry is removed (the write-behind queue writes it after the
                // commit), and a cache failure never undoes the drop
                await ForgetCachedItemAsync(item);
            }
        }
    }

    /// <summary>
    /// Takes <paramref name="count"/> (less than the stack) from a stack: the database first, so a refused write
    /// throws with the stack as it was. Called inside a write unit (the sale), where the save does not wait for the
    /// commit: the cache entry is removed, not written, so a refused unit (dead letter) cannot leave the smaller
    /// stack in the cache for the next login while the database has the whole one.
    /// </summary>
    internal async Task TakeFromStackAsync(ItemInstance item, byte count)
    {
        ArgumentNullException.ThrowIfNull(item);
        Bag.Mark(item);
        try
        {
            await TakeFromMarkedStackAsync(item, count);
        }
        finally
        {
            Bag.Unmark(item);
        }
    }

    private async Task TakeFromMarkedStackAsync(ItemInstance item, byte count)
    {
        item.Count -= count;
        try
        {
            await _itemRepository.SaveItemToDatabaseAsync(item);
        }
        catch
        {
            item.Count += count; // nothing was written: the stack stays as it was
            throw;
        }

        this.SendItem(item);
        await ForgetCachedItemAsync(item);
    }

    /// <summary>
    /// Inside a write unit the save does not wait for the commit, and a refused or discarded unit (dead letter)
    /// never touches the cache: so code in a unit removes the item's cache entry instead of writing it. A miss reads
    /// the database; the queue caches the row after the commit.
    /// </summary>
    internal async Task ForgetCachedItemAsync(ItemInstance item)
    {
        ArgumentNullException.ThrowIfNull(item);
        await _cacheManager.Server.DelAsync("item:" + item.Id);
    }

    public async Task PickupAsync(IGroundItem groundItem)
    {
        ArgumentNullException.ThrowIfNull(groundItem);
        if (Map is null) return;

        if (this.DistanceTo(groundItem) > PICKUP_MAX_DISTANCE)
        {
            return;
        }

        // Ownership applies to gold too. While it lasts only the owner picks the item up.
        // ponytail: the original hands an item picked up by a party member to its owner (PickupItem,
        // FFindOwnership). That writes the owner's inventory and DbContext from this connection's thread, so it
        // waits for the single simulation thread (S1-01, ADR-001); until then the member waits for the ownership
        // to end.
        if (!string.IsNullOrEmpty(groundItem.OwnerName) && !string.Equals(groundItem.OwnerName, Name))
        {
            this.SendChatInfo("Este item não é teu.");
            return;
        }

        // The map only removes the item on the next tick: claim it now so a repeated (or parallel) pickup
        // can't credit it twice.
        if (!groundItem.TryClaim())
        {
            return;
        }

        var item = groundItem.Item;
        if (item.ItemId == 1)
        {
            using var yangMove = MoveScope.Begin(MoveReason.YangPickedUp);
            // The higher gold is committed before the gold leaves the ground; if it is refused (dead letter), the
            // gold stays there for anyone (ADR-003 5b)
            var gold = GetPoint(EPoint.GOLD);
            var added = (uint)Math.Min(groundItem.Amount, uint.MaxValue - gold);
            SetPoint(EPoint.GOLD, gold + added);
            try
            {
                await SavePlayerCommittedAsync();
            }
            catch (Exception e) when (e is DeadLetterException or WriteBehindStoppedException)
            {
                // Only a dead letter or a stopped queue (shutdown, also while the commit was awaited: S1-102) says
                // the row was not written: nobody has the gold, so it goes back to the ground. Takes back only what this
                // pickup added: the gold may have changed while the commit was awaited. Any other exception may come
                // after the write: the claim stays, so the gold is never had twice.
                SetPoint(EPoint.GOLD, GetPoint(EPoint.GOLD) - Math.Min(added, GetPoint(EPoint.GOLD)));
                groundItem.ReleaseClaim();
                throw;
            }

            this.SendPoints();
            Map.DespawnEntity(groundItem);

            return;
        }

        // A dead letter (ADR-003) or a stopped queue (also while the commit was awaited) means the row was not
        // written, so the item is still only on the ground: release it. Any other exception (a cache step after the
        // commit) keeps the claim: the row may be stored already.
        using var itemMove = MoveScope.Begin(MoveReason.PickedUp, item.SplitFrom);
        bool placed;
        try
        {
            placed = await Inventory.PlaceItemAsync(item);
        }
        catch (Exception e) when (e is DeadLetterException or WriteBehindStoppedException)
        {
            groundItem.ReleaseClaim();
            throw;
        }

        if (!placed) // TODO
        {
            groundItem.ReleaseClaim();
            this.SendChatInfo("Não tens espaço no inventário.");
            return;
        }

        var itemName = _itemManager.GetItem(item.ItemId)?.TranslatedName ?? "Desconhecido";
        this.SendChatInfo($"Apanhaste {groundItem.Amount}x {itemName}.");

        this.SendItem(item);
        Map.DespawnEntity(groundItem);
    }

    /// <summary>At most <see cref="MAX_DROPS_PER_SECOND"/> drops (items and gold) per second</summary>
    private bool TryTakeDrop()
    {
        var now = _time.GetTimestamp();
        if (_time.GetElapsedTime(_dropWindowStart, now) >= TimeSpan.FromSeconds(1))
        {
            _dropWindowStart = now;
            _dropsInWindow = 0;
        }

        if (_dropsInWindow >= MAX_DROPS_PER_SECOND)
        {
            this.SendChatInfo("Estás a largar itens depressa demais.");
            return false;
        }

        _dropsInWindow++;
        return true;
    }

    public async Task DropGoldAsync(uint amount)
    {
        var proto = _itemManager.GetItem(1);

        if (proto is null)
        {
            _logger.LogCritical("Cannot find proto for gold. This must never happen");
            return;
        }

        if (amount > GetPoint(EPoint.GOLD))
        {
            return; // We can't drop more gold than we have ^^
        }

        if (PendingTrades > 0)
        {
            this.SendChatInfo("A troca ainda está a ser guardada. Tenta outra vez daqui a pouco.");
            return;
        }

        if (!TryTakeDrop())
        {
            return;
        }

        // Like the item drop (ADR-003 5b): the lower gold is committed before the gold is on the ground; if it is
        // refused (dead letter), nothing is dropped
        using var move = MoveScope.Begin(MoveReason.YangDropped);
        SetPoint(EPoint.GOLD, GetPoint(EPoint.GOLD) - amount);
        try
        {
            await SavePlayerCommittedAsync();
        }
        catch
        {
            SetPoint(EPoint.GOLD, GetPoint(EPoint.GOLD) + amount);
            throw;
        }

        this.SendPoints();

        var item = _itemManager.CreateItem(proto); // count will be overwritten as it's gold
        (Map as Map)?.AddGroundItem(item, PositionX, PositionY, amount, lifetime: GroundItem.GoldDropLifetime);
    }

    /// <summary>
    /// Stops the affect timers and leaves the open shop; every despawn (logout, quit, kick, phase select, warp, lost connection) ends
    /// here through the map. To persist the player use <see cref="OnDespawnAsync"/>
    /// </summary>
    public override void OnDespawn()
    {
        CurrentQuest?.Cancel(); // nobody is left to answer the dialog
        ClearAffects();
        Shop?.Close(this); // logout, lost connection and map change (warp) all end here
        CancelTrade(TradeEnd.Left);
        _pvp.Leave(this);
    }

    public async Task OnDespawnAsync()
    {
        CancelTrade(TradeEnd.Left); // the save below is no reason to leave it open
        await PersistAsync();
    }

    /// <summary>
    /// Item drop rate in percent (the original's mob_item_rate, base 100). Premium doubles the drop chance in
    /// <see cref="QuantumCore.Game.Services.DropProvider.CalculateDropPercentages"/>, not here: the original's
    /// premium rate is also 100 by default.
    /// </summary>
    public int GetMobItemRate() => 100; // todo: configurable server rate (BAL-01)

    public int GetPremiumRemainSeconds(EPremiumType type)
    {
        _logger.LogTrace("GetPremiumRemainSeconds not implemented yet");
        return 0; // todo: implement premium system
    }

    public bool IsUsableSkillMotion(ESkill motion)
    {
        // todo: check if riding, mining or fishing
        return true;
    }

    public bool HasUniqueGroupItemEquipped(uint itemProtoId)
    {
        _logger.LogTrace("HasUniqueGroupItemEquipped not implemented yet");
        return false; // todo: implement unique group item system
    }

    public bool HasUniqueItemEquipped(uint itemProtoId)
    {
        {
            var item = Inventory.EquipmentWindow.GetItem(EquipmentSlot.UNIQUE1);
            if (item is not null && item.ItemId == itemProtoId)
            {
                return true;
            }
        }
        {
            var item = Inventory.EquipmentWindow.GetItem(EquipmentSlot.UNIQUE2);
            if (item is not null && item.ItemId == itemProtoId)
            {
                return true;
            }
        }

        return false;
    }

    // The server clock up to which the session's play time is counted; null until the entry is accepted. It is
    // entity state, set and read on the tick only (the entry, and the one way out), so it needs no lock.
    internal TimeSpan? PlayTimeCountedTo { get; set; }

    public Task CalculatePlayedTimeAsync()
    {
        // an entry that was never accepted has no session to count
        if (PlayTimeCountedTo is not { } countedTo) return Task.CompletedTask;

        var now = Connection.Server.Clock.Elapsed;
        if (now <= countedTo) return Task.CompletedTask;

        AddPoint(EPoint.PLAY_TIME, (int)(now - countedTo).TotalMilliseconds);
        // counted up to now: a second call adds only what came after
        PlayTimeCountedTo = now;
        return Task.CompletedTask;
    }

    public ItemInstance? GetItem(WindowType window, ushort position)
    {
        (window, position) = ToInternalItemPosition(window, position);

        switch (window)
        {
            case WindowType.INVENTORY:
                if (position >= Inventory.Size)
                    return Inventory.EquipmentWindow.GetItem(position);
                return Inventory.GetItem(position);
            case WindowType.EQUIPMENT:
                return Inventory.EquipmentWindow.GetItem((EquipmentSlot)position);
        }

        return null;
    }

    public bool IsSpaceAvailable(ItemInstance item, WindowType window, ushort position)
    {
        (window, position) = ToInternalItemPosition(window, position);

        switch (window)
        {
            case WindowType.INVENTORY:
                if (position >= Inventory.Size)
                {
                    // Equipment
                    // Make sure item fits in equipment window
                    if (IsEquippable(item) && Inventory.EquipmentWindow.IsSuitable(_itemManager, item, position))
                    {
                        return Inventory.EquipmentWindow.GetItem(position) is null;
                    }
                }

                // Inventory
                return Inventory.IsSpaceAvailable(item, position);
        }

        return false;
    }

    public bool IsEquippable(ItemInstance item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var proto = _itemManager.GetItem(item.ItemId);
        if (proto is null)
        {
            // Proto for item not found
            return false;
        }

        if (proto.WearFlags == 0 && !proto.IsType(EItemType.COSTUME))
        {
            // No wear flags -> not wearable
            return false;
        }

        // Check anti flags
        var antiFlags = (EAntiFlags)proto.AntiFlags;
        if ((antiFlags & AntiFlagClass) == AntiFlagClass)
        {
            return false;
        }

        if ((antiFlags & AntiFlagGender) == AntiFlagGender)
        {
            return false;
        }

        // the proto's limits, as the original's CanEquipNow: level and the four stats
        foreach (var limit in proto.Limits)
        {
            var have = (ELimitType)limit.Type switch
            {
                ELimitType.LEVEL => Player.Level,
                ELimitType.STR => GetPoint(EPoint.ST),
                ELimitType.DEX => GetPoint(EPoint.DX),
                ELimitType.INT => GetPoint(EPoint.IQ),
                ELimitType.CON => GetPoint(EPoint.HT),
                _ => long.MaxValue,
            };
            if (have < limit.Value)
            {
                return false;
            }
        }

        // the weapon costume (CanEquipNow): only over a worn weapon of its type (VALUE3 = the weapon's subtype), and
        // while it is worn no other weapon, rod or pick goes on (arrows do), so the look is never of another weapon
        var equipment = Inventory.EquipmentWindow;
        if (proto.IsType(EItemType.COSTUME) && proto.IsSubtype(EItemSubtype.COSTUME_WEAPON))
        {
            return equipment.Weapon is { } weapon && _itemManager.GetItem(weapon.ItemId) is { } weaponProto &&
                   weaponProto.IsType(EItemType.WEAPON) && weaponProto.Subtype == proto.Values.ElementAtOrDefault(3);
        }

        return equipment.CostumeWeapon is null || !LooksLikeTheWeapon(proto);
    }

    /// <summary>
    /// The worn weapon can't come off while a weapon costume is worn (CanUnequipNow); everything else can
    /// </summary>
    internal bool CanUnequip(ItemInstance item) =>
        (Inventory.EquipmentWindow.CostumeWeapon is null || item != Inventory.EquipmentWindow.Weapon ||
         !LooksLikeTheWeapon(_itemManager.GetItem(item.ItemId))) && !IsHeld(item);

    // a weapon other than arrows, a rod or a pick: what the weapon costume shows over
    private static bool LooksLikeTheWeapon(ItemData? proto) =>
        proto is not null && (proto.IsType(EItemType.WEAPON) && proto.Subtype != (byte)EWeaponType.ARROW ||
                              proto.IsType(EItemType.ROD) || proto.IsType(EItemType.PICK));

    public async Task<bool> DestroyItemAsync(ItemInstance item)
    {
        ArgumentNullException.ThrowIfNull(item);
        using var move = MoveScope.BeginIfNone(MoveReason.Destroyed);
        Bag.Mark(item);
        try
        {
            return await DestroyMarkedAsync(item);
        }
        finally
        {
            Bag.Unmark(item);
        }
    }

    private async Task<bool> DestroyMarkedAsync(ItemInstance item)
    {
        // The database first (login loads the inventory from it): if it throws, nothing changed. Once the row is
        // gone the item leaves the inventory too, even if the cache cleanup below throws.
        await _itemRepository.DeleteItemAsync(item);
        RemoveItem(item);
        this.SendRemoveItem(item.Window, (ushort)item.Position);
        await item.DestroyAsync(_cacheManager);
        return true;
    }

    public async Task<bool> TakeItemAsync(ItemInstance item, byte count)
    {
        ArgumentNullException.ThrowIfNull(item);
        using var move = MoveScope.BeginIfNone(MoveReason.Quest);
        // Only the inventory: an equipped item is worn, not handed over. An expired one only leaves through the expiry
        // (F2-05): the quest checked it when it was given, but its end may come while the dialog waits. One in the
        // sash window (F2-04) stays there too.
        if (Dead || count == 0 || count > item.Count || item.Window != WindowType.INVENTORY ||
            item.Position >= Inventory.Size || !ReferenceEquals(Inventory.GetItem((ushort)item.Position), item) ||
            IsHeld(item))
        {
            return false;
        }

        Bag.Mark(item);
        try
        {
            return await TakeMarkedItemAsync(item, count);
        }
        finally
        {
            Bag.Unmark(item);
        }
    }

    private async Task<bool> TakeMarkedItemAsync(ItemInstance item, byte count)
    {
        if (count == item.Count)
        {
            // Like ItemDestroyHandler: out of the inventory now, then the database and the cache. Refused (dead
            // letter): the row is still there, so the item goes back to its slot, in memory too
            var position = item.Position;
            RemoveItem(item);
            this.SendRemoveItem(item.Window, (ushort)position);
            try
            {
                await item.DestroyAsync(_cacheManager, _itemRepository);
            }
            catch (Exception e) when (e is DeadLetterException or WriteBehindStoppedException)
            {
                UndoMoves((item, position, position));
                throw;
            }
        }
        else
        {
            item.Count -= count;
            this.SendItem(item);
            // The save is only queued (and dropped for a dead-lettered player): the cache entry is removed, not
            // written, so the next login never loads a stack the database does not have
            await _itemRepository.SaveItemAsync(item);
            await ForgetCachedItemAsync(item);
        }

        return true;
    }

    public void RemoveItem(ItemInstance item)
    {
        ArgumentNullException.ThrowIfNull(item);
        switch (item.Window)
        {
            case WindowType.INVENTORY:
                if (item.Position >= Inventory.Size)
                {
                    // Equipment
                    Inventory.RemoveEquipment(item);
                    this.SendCharacterUpdate();
                    this.SendPoints();
                }
                else
                {
                    // Inventory
                    Inventory.RemoveItem(item);
                }

                break;
        }
    }

    /// <summary>
    /// Puts the item (already taken out of its slot in memory) at the given slot and writes it. If the database
    /// refuses (dead letter) or the queue stops before the commit (shutdown), the item goes back to the slot it came
    /// from (<see cref="UndoMoves"/>) and the exception is rethrown.
    /// </summary>
    public async Task SetItemAsync(ItemInstance item, WindowType window, ushort position)
    {
        ArgumentNullException.ThrowIfNull(item);
        Bag.Mark(item);
        try
        {
            await SetMarkedItemAsync(item, window, position);
        }
        finally
        {
            Bag.Unmark(item);
        }
    }

    private async Task SetMarkedItemAsync(ItemInstance item, WindowType window, ushort position)
    {
        (window, position) = ToInternalItemPosition(window, position);
        var from = item.Position; // the item still has the slot it is leaving
        try
        {
            await SetItemAtAsync(item, window, position);
        }
        catch (Exception e) when (e is DeadLetterException or WriteBehindStoppedException)
        {
            UndoMoves((item, from, position));
            throw;
        }
    }

    /// <summary>
    /// The database refused these moves (dead letter): each item leaves the slot it was moved to (if it got there)
    /// and goes back to the one the database still has, in memory too. The points are recalculated and the client
    /// is sent the real slots. Positions are internal ones of the inventory window (equipment after it).
    /// </summary>
    internal void UndoMoves(params ReadOnlySpan<(ItemInstance Item, uint From, uint To)> moves)
    {
        var inventory = (Inventory)Inventory;
        foreach (var (item, _, to) in moves)
        {
            if (to >= Inventory.Size ? Inventory.EquipmentWindow.GetItem((ushort)to) != item : Inventory.GetItem((ushort)to) != item)
            {
                continue; // never got there (or something else is there)
            }

            item.Position = to; // removal goes by the item's position
            if (to >= Inventory.Size) Inventory.RemoveEquipment(item);
            else Inventory.RemoveItem(item);
        }

        foreach (var (item, from, _) in moves)
        {
            item.PlayerId = Player.Id;
            item.Window = WindowType.INVENTORY;
            item.Position = from;
            bool back;
            if (from >= Inventory.Size)
            {
                back = Inventory.EquipmentWindow.GetItem((ushort)from) is null;
                if (back) Inventory.SetEquipment(item, (ushort)from); // memory only, like its removal
            }
            else
            {
                back = inventory.PutBack(item);
            }

            if (!back)
            {
                _logger.LogError("Could not put item {Id} back in slot {Position} after a refused move", item.Id, from);
            }
        }

        foreach (var (_, from, to) in moves)
        {
            if (to != from)
            {
                var (window, position) = ToClientItemPosition(WindowType.INVENTORY, to);
                this.SendRemoveItem(window, position);
            }
        }

        foreach (var (item, _, _) in moves)
        {
            this.SendItem(item);
        }

        this.SendCharacterUpdate();
        this.SendPoints();
    }

    private async Task SetItemAtAsync(ItemInstance item, WindowType window, ushort position)
    {
        switch (window)
        {
            case WindowType.INVENTORY:
                if (position >= Inventory.Size)
                {
                    // Equipment
                    if (Inventory.EquipmentWindow.GetItem(position) is null)
                    {
                        Inventory.SetEquipment(item, position);
                        await item.SetAsync(_cacheManager, Player.Id, window, position, _itemRepository);
                        this.SendCharacterUpdate();
                        this.SendPoints();
                    }
                }
                else
                {
                    // Inventory
                    if (!await Inventory.PlaceItemAsync(item, position))
                    {
                        _logger.LogWarning("Failed to place item {ItemId} in inventory slot {Position}", item.ItemId,
                            position);
                    }
                }

                break;
        }
    }

    public override void ShowEntity(IConnection connection)
    {
        SendGuildInfo();
        this.SendCharacter(connection);
        this.SendCharacterAdditional(connection);
    }

    public override void HideEntity(IConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        connection.Send(new RemoveCharacter { Vid = Vid });
        SendOfflineNotice(connection);
    }

    private void SendOfflineNotice(IConnection connection)
    {
        var guildId = Player.GuildId;
        if (guildId is not null && connection is IGameConnection gameConnection &&
            gameConnection.Player!.Player.GuildId == guildId)
        {
            connection.Send(new GuildMemberOfflinePacket { PlayerId = Player.Id });
        }
    }

    /// <summary>Sum of all active affect bonuses for the given stat (passive + timed).</summary>
    public int GetAffectBonus(EApplyType applyOn) => _affectBonus[(byte)applyOn];

    /// <summary>Remove all passive (IsPassive=true) affects from the list without sending AffectRemove
    /// — caller will immediately re-add them with fresh values.</summary>
    public void ClearPassiveAffects()
    {
        _activeAffects.RemoveAll(a => a.IsPassive);
        Array.Clear(_affectBonus);
        foreach (var affect in _activeAffects) _affectBonus[(byte)affect.ApplyOn] += affect.Value;
    }

    /// <summary>
    /// Whether an affect already on this player is at least as good as the one that would replace it, in value and in time
    /// left (an affect with no end is the longest). A buff of another player never takes the place of one like that.
    /// </summary>
    internal bool HasAtLeast(uint type, EApplyType applyOn, int value, int seconds)
    {
        var existing = _activeAffects.Find(a => a.Type == type && a.ApplyOn == applyOn);
        if (existing is null || existing.Value < value) return false;
        var left = existing.Duration <= 0 ? int.MaxValue
            : existing.SpCost > 0 ? existing.SecondsLeft
            : _events.Remaining(existing.ExpiryEventId) is { } time ? (int)Math.Ceiling(time.TotalSeconds) : 0;
        return seconds > 0 ? left >= seconds : existing.Duration <= 0;
    }

    /// <summary>Add or replace an affect. Duration &lt;= 0 means infinite (no EventSystem event).
    /// For passive skill bonuses use isPassive=true so they are batch-cleared on re-apply.</summary>
    /// <param name="evenIfZero">add it with a value of 0 too: a marker such as the book affects (USE_AFFECT)</param>
    public void AddAffect(uint type, EApplyType applyOn, int value, uint flag, int duration, int spCost,
        bool isPassive = false, bool evenIfZero = false)
    {
        AssertTheTick();
        if (value == 0 && !evenIfZero) return;
        var seen = Seen;

        // Replace existing affect with same type+applyOn
        var existing = _activeAffects.FirstOrDefault(a => a.Type == type && a.ApplyOn == applyOn);
        if (existing is not null)
        {
            if (existing.ExpiryEventId >= 0) _events.CancelEvent(existing.ExpiryEventId);
            _activeAffects.Remove(existing);
            _affectBonus[(byte)existing.ApplyOn] -= existing.Value;
            if (!isPassive) Connection.Send(new AffectRemove { Type = type, ApplyOn = (byte)applyOn });
        }

        var affect = new ActiveAffect
        {
            Type = type, ApplyOn = applyOn, Value = value, Flag = flag,
            SpCost = spCost, IsPassive = isPassive, Duration = duration,
        };

        if (spCost > 0)
        {
            // An affect with an SP cost drains it every second and ends when the SP runs out or the time is up
            affect.SecondsLeft = duration > 0 ? duration : int.MaxValue;
            affect.ExpiryEventId = _events.EnqueueEvent(() =>
            {
                if (Mana >= spCost)
                {
                    Mana -= spCost;
                    this.SendPoints();
                    if (--affect.SecondsLeft > 0) return OneSecond;
                }

                RemoveAffect(affect);
                return TimeSpan.Zero;
            }, OneSecond, retryAfter: OneSecond); // removed, the affect would stay on and cost nothing
        }
        else if (duration > 0)
        {
            affect.ExpiryEventId = _events.EnqueueEvent(() =>
            {
                RemoveAffect(affect);
                return TimeSpan.Zero;
            }, TimeSpan.FromSeconds(duration));
        }

        _activeAffects.Add(affect);
        _affectBonus[(byte)applyOn] += value;

        Connection.Send(new AffectAdd
        {
            Type = type,
            PointApplyOn = (byte)applyOn,
            ApplyValue = value,
            Flag = flag,
            Duration = duration <= 0 ? -1 : duration,
            SpCost = spCost
        });

        AffectChanged(applyOn);
        if (!isPassive) SaveAffects();

        SendIfSeenChanged(seen); // the effect starts for whoever is around (UpdatePacket)
    }

    /// <summary>The flags of the affects on (the original's m_afAffectFlag); the passive skills show none</summary>
    public ulong AffectFlags
    {
        get
        {
            ulong flags = 0;
            foreach (var affect in _activeAffects)
            {
                if (!affect.IsPassive) flags |= affect.Flag;
            }

            return flags;
        }
    }

    private static readonly TimeSpan OneSecond = TimeSpan.FromSeconds(1);

    /// <summary>
    /// The original's ComputeAffect: the points the affect changes again, on add, end (expiry, SP out, death) and
    /// removal. A new speed goes to this player and the ones around (UpdatePacket), so they see it run faster and the
    /// movement check measures with it
    /// </summary>
    private void AffectChanged(EApplyType applyOn)
    {
        switch (applyOn)
        {
            case EApplyType.DEF_GRADE_BONUS or EApplyType.DEF_GRADE:
                CalculateDefence();
                break;
            case EApplyType.MOV_SPEED or EApplyType.ATTACK_SPEED:
                CalculateMovement();
                CalculateAttackSpeed();
                break;
        }
    }

    /// <summary>What the others see of the affects: the speeds and the flags (the original's afOld, lMovSpd, lAttSpd)</summary>
    private (byte Movement, byte Attack, ulong Flags) Seen => (MovementSpeed, AttackSpeed, AffectFlags);

    /// <summary>
    /// As the original after an affect change: one UpdatePacket if the speeds or the flags changed (a speed potion
    /// changes both), and the points if a speed did
    /// </summary>
    private void SendIfSeenChanged((byte Movement, byte Attack, ulong Flags) before)
    {
        var now = Seen;
        if (now == before) return;
        this.SendCharacterUpdate();
        if ((now.Movement, now.Attack) != (before.Movement, before.Attack)) this.SendPoints();
    }

    /// <summary>
    /// The saved affects back, once in the game: the original also waits for the game phase (LoadAffect), the
    /// client drops them while it loads. Their time goes on from what was left: it counts while online only.
    /// </summary>
    public void RestoreAffects()
    {
        if (_loadedAffects is not { } saved) return;
        foreach (var a in saved)
        {
            if (a.Type >= PlayerSkills.CooldownRowBase)
            {
                (Skills as PlayerSkills)?.RestoreCooldown(a.Type - PlayerSkills.CooldownRowBase, a.Duration);
                continue;
            }

            AddAffect(a.Type, (EApplyType)a.ApplyOn, a.Value, a.Flag, a.Duration, a.SpCost, evenIfZero: true);
        }

        _loadedAffects = null; // from now on every change is saved
    }

    /// <summary>
    /// The affects as the original saves them (SaveAffect): not the passive skills (set again at login), nor the
    /// ones it never saves (IS_NO_SAVE_AFFECT: the war flag, the revive invisibility, premium) nor Muyeong, which its
    /// load drops. Each with the seconds it has left.
    /// </summary>
    internal List<AffectData> AffectsToSave()
    {
        var rows = new List<AffectData>();
        foreach (var a in _activeAffects)
        {
            if (a.IsPassive || a.Type is AFFECT_REVIVE_INVISIBLE or AFFECT_WAR_FLAG or (uint)ESkill.FLAME_SPIRIT ||
                a.Type is >= AFFECT_PREMIUM_START and <= AFFECT_PREMIUM_END)
            {
                continue;
            }

            var left = a.Duration <= 0 ? 0
                : a.SpCost > 0 ? a.SecondsLeft
                : _events.Remaining(a.ExpiryEventId) is { } time ? Math.Max(1, (int)Math.Ceiling(time.TotalSeconds)) : 1;
            rows.Add(new AffectData(a.Type, (byte)a.ApplyOn, a.Value, a.Flag, left, a.SpCost));
        }

        (Skills as PlayerSkills)?.AppendCooldowns(rows);
        return rows;
    }

    private const uint AFFECT_REVIVE_INVISIBLE = 215, AFFECT_WAR_FLAG = 222; // the original's affect.h
    private const uint AFFECT_PREMIUM_START = 500, AFFECT_PREMIUM_END = 509;
    internal const uint AFFECT_STUN = 210, AFFECT_POLYMORPH = 220, AFFECT_BLOCK_CHAT = 223;
    private const uint AFFECT_POISON = 209, AFFECT_SLOW = 211, AFFECT_FIRE = 216;

    private protected override bool SlowsTheSpeed => false;

    private protected override void OnBadStatusRemoved()
    {
        foreach (var type in (ReadOnlySpan<uint>)[AFFECT_POISON, AFFECT_FIRE, AFFECT_STUN, AFFECT_SLOW]) RemoveAffects(type);
    }

    internal override void RemoveGoodAffects()
    {
        for (var i = _activeAffects.Count - 1; i >= 0; i--)
        {
            var affect = _activeAffects[i];
            if (!affect.IsPassive && PlayerSkills.IsGoodAffect(affect.Type)) RemoveAffect(affect);
        }
    }

    /// <summary>The client draws poison, fire, stun and slow from the affects, so each also goes on as one</summary>
    private protected override void OnStatusStarted(EDamageType? dot, int seconds, bool stun = false, bool slow = false,
        int slowPercent = 0)
    {
        if (stun)
        {
            AddAffect(AFFECT_STUN, EApplyType.NONE, 0, (uint)EAffectFlags.STUN, seconds, 0, evenIfZero: true);
        }
        else if (slow)
        {
            AddAffect(AFFECT_SLOW, EApplyType.MOV_SPEED, -slowPercent, (uint)EAffectFlags.SLOW, seconds, 0);
        }
        else if (dot == EDamageType.POISON)
        {
            AddAffect(AFFECT_POISON, EApplyType.NONE, 0, (uint)EAffectFlags.POISON, seconds, 0, evenIfZero: true);
        }
        else if (dot == EDamageType.FIRE)
        {
            AddAffect(AFFECT_FIRE, EApplyType.NONE, 0, (uint)EAffectFlags.FIRE, seconds, 0, evenIfZero: true);
        }
    }

    /// <summary>
    /// The original's ClearAffect at death: every affect goes (skill buffs, potions, poison, stun, polymorph, quest
    /// affects) but the chat block, 500 to 599 (premium, the books, auto potions...) and the ones it never saves (the
    /// war flag, the revive invisibility). Passive skills are points there, not affects: they stay.
    /// </summary>
    private void ClearAffectsOnDeath()
    {
        for (var i = _activeAffects.Count - 1; i >= 0; i--)
        {
            var a = _activeAffects[i];
            if (a.IsPassive || KeptOnDeath(a.Type)) continue;
            RemoveAffect(a); // tells the client and saves, as the original sends each AffectRemove
        }
    }

    internal static bool KeptOnDeath(uint type) =>
        type is AFFECT_BLOCK_CHAT or AFFECT_WAR_FLAG or AFFECT_REVIVE_INVISIBLE or >= 500 and < 600;

    /// <summary>Turned into a monster (the polymorph affect): status points do not move then (S2-06)</summary>
    internal bool IsPolymorphed => _activeAffects.Exists(a => a.Type == AFFECT_POLYMORPH);

    /// <summary>The original's UseSkill gate: no skill stunned (CanMove: AFF_STUN) or polymorphed; dead, the server
    /// checks too instead of trusting the client</summary>
    internal bool CannotUseSkills =>
        Dead || _activeAffects.Exists(a => a.Type is AFFECT_STUN or AFFECT_POLYMORPH ||
                                           ((EAffectFlags)a.Flag & EAffectFlags.STUN) != 0);

    /// <summary>Queues the affects as they are now (no I/O: also from the tick, when one ends)</summary>
    // ponytail: the whole set on every change (a list and an array, 1 DELETE + N INSERT per player and batch, coalesced);
    // write only what changed if profiling ever shows the buffs of a fight here
    internal void SaveAffects() => QueueAffects([.. AffectsToSave()]);

    private void QueueAffects(AffectData[] affects)
    {
        // not before RestoreAffects: an empty list would delete what the last session saved
        if (_deadLettered || _handedOver || _loadedAffects is not null) return;
        _writeBehind?.SaveAffects(Player.Id, affects, _session);
    }

    /// <summary>
    /// The original's chat block (AFFECT_BLOCK_CHAT, a GM's punishment): true while it lasts, after telling the
    /// player, as the original's Chat (SendBlockChatInfo, with the time left) and Whisper (only that it is blocked)
    /// </summary>
    internal AccountMute Mute { get; } = new(); // the mute of the account (S2-50): the chat reads it

    internal bool IsChatBlocked(bool withTimeLeft)
    {
        var block = _activeAffects.Find(a => a.Type == AFFECT_BLOCK_CHAT);
        if (block is null) return false;

        var left = !withTimeLeft || block.Duration <= 0 ? 0
            : _events.Remaining(block.ExpiryEventId) is { } time ? (int)Math.Ceiling(time.TotalSeconds) : 0;
        this.SendChatInfo(ChatBlockMessage(left));
        return true;
    }

    /// <summary>The original's SendBlockChatInfo, with its PT texts (locale_string_PT)</summary>
    internal static string ChatBlockMessage(int seconds)
    {
        if (seconds <= 0) return "O teu Chat está bloqueado.";

        int hours = seconds / 3600, minutes = seconds % 3600 / 60;
        seconds %= 60;
        return (hours, minutes) switch
        {
            (> 0, > 0) => $"Faltam {hours} horas, {minutes} minutos e {seconds} segundos para o bloqueio de chat passar.",
            (> 0, _) => $"Faltam {hours} horas e {seconds} segundos para o teu bloqueio de chat passar.",
            (_, > 0) => $"Faltam {minutes} minutos e {seconds} segundos para o teu bloqueio de chat passar.",
            _ => $"Faltam {seconds} segundos para o bloqueio do chat acabar.",
        };
    }

    /// <summary>The original's FindAffect: an affect of this type, on <paramref name="applyOn"/> if given</summary>
    internal bool HasAffect(uint type, EApplyType? applyOn = null) =>
        _activeAffects.Exists(a => a.Type == type && (applyOn is null || a.ApplyOn == applyOn));

    /// <summary>Remove every non-passive affect of the given type (e.g. all buffs of one skill).</summary>
    /// <returns>True if at least one affect was removed.</returns>
    public bool RemoveAffects(uint type)
    {
        var removed = false;
        for (var i = _activeAffects.Count - 1; i >= 0; i--)
        {
            var affect = _activeAffects[i];
            if (affect.Type != type || affect.IsPassive) continue;

            RemoveAffect(affect);
            removed = true;
        }

        return removed;
    }

    /// <summary>Remove an affect by type+applyOn, cancel its expiry event, and notify the client.</summary>
    public void RemoveAffect(uint type, EApplyType applyOn)
    {
        var affect = _activeAffects.FirstOrDefault(a => a.Type == type && a.ApplyOn == applyOn);
        if (affect is not null) RemoveAffect(affect);
    }

    /// <summary>Remove this affect instance (not another one with the same type, such as a passive).</summary>
    private void RemoveAffect(ActiveAffect affect)
    {
        AssertTheTick();
        var seen = Seen;
        if (!_activeAffects.Remove(affect)) return;
        _affectBonus[(byte)affect.ApplyOn] -= affect.Value;

        if (affect.ExpiryEventId >= 0) _events.CancelEvent(affect.ExpiryEventId);
        Connection.Send(new AffectRemove { Type = affect.Type, ApplyOn = (byte)affect.ApplyOn });

        AffectChanged(affect.ApplyOn);
        if (!affect.IsPassive) SaveAffects(); // ended, used up or removed: not back at the next login

        SendIfSeenChanged(seen); // the effect ends for whoever is around
    }

    /// <summary>
    /// Drop every affect and cancel their timers (expiry and SP drain) without telling the client; called when
    /// the player leaves the world, so no event keeps running on an entity that is gone.
    /// </summary>
    public void ClearAffects()
    {
        foreach (var affect in _activeAffects)
        {
            if (affect.ExpiryEventId >= 0) _events.CancelEvent(affect.ExpiryEventId);
        }

        _activeAffects.Clear();
        Array.Clear(_affectBonus);
    }

    /// <summary>Server-side (window, position) to the slot id the original client expects
    /// (equipment lives after the inventory pages, at CLIENT_EQUIPMENT_START).</summary>
    public (WindowType Window, ushort Position) ToClientItemPosition(WindowType internalWindow, long internalPosition)
    {
        if (internalWindow == WindowType.EQUIPMENT)
            return (WindowType.INVENTORY, (ushort)(CLIENT_EQUIPMENT_START + internalPosition));

        if (internalWindow == WindowType.INVENTORY && internalPosition >= Inventory.Size)
            return (WindowType.INVENTORY, (ushort)(CLIENT_EQUIPMENT_START + (internalPosition - Inventory.Size)));

        return (internalWindow, (ushort)internalPosition);
    }

    /// <summary>Client slot id to the server-side (window, position).</summary>
    public (WindowType Window, ushort Position) ToInternalItemPosition(WindowType clientWindow, ushort clientPosition)
    {
        if (clientWindow == WindowType.INVENTORY)
        {
            if (clientPosition >= CLIENT_EQUIPMENT_START)
                return (WindowType.INVENTORY, (ushort)(Inventory.Size + (clientPosition - CLIENT_EQUIPMENT_START)));

            return (WindowType.INVENTORY, clientPosition);
        }

        if (clientWindow == WindowType.EQUIPMENT)
        {
            // Some client code paths use EQUIPMENT with relative slot ids, others with absolute c_Equipment_* ids.
            if (clientPosition >= CLIENT_EQUIPMENT_START)
                return (WindowType.INVENTORY, (ushort)(Inventory.Size + (clientPosition - CLIENT_EQUIPMENT_START)));

            return (WindowType.INVENTORY, (ushort)(Inventory.Size + clientPosition));
        }

        return (clientWindow, clientPosition);
    }

    public void Disconnect()
    {
        Inventory.OnSlotChanged -= Inventory_OnSlotChanged;
        Connection.Close();
    }

    public override string ToString()
    {
        return Player.Name + "(Player)";
    }

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
        if (_isDisposed) return;

        if (disposing)
        {
            if (_writeBehind is not null)
            {
                _writeBehind.PlayerDeadLettered -= OnDeadLettered;
                _writeBehind.SessionSuperseded -= OnSuperseded;
            }

            _disposeRequested = true; // before the try, so a save releasing the lock now sees it
            Thread.MemoryBarrier(); // store-load: the flag must be visible before Wait(0) reads the count
            TryDisposeScope();
        }

        _isDisposed = true;
    }
}