using QuantumCore.API;
using QuantumCore.API.Game.Types;
using QuantumCore.Game.Drops;

namespace QuantumCore.Game.Extensions;

public class GameOptions
{
    /// <summary>
    /// Contains the in-game shop webpage address
    /// </summary>
    public string InGameShop { get; set; } = "https://example.com/";

    /// <summary>
    /// Contains the starting locations for each empire.
    /// <remarks>Index 0 will always contain a invalid empire coordinates</remarks>
    /// </summary>
    public Dictionary<EEmpire, Coordinates> Empire { get; set; } = new();

    public SkillsOptions Skills { get; set; } = new SkillsOptions();

    public DropOptions Drops { get; set; } = new DropOptions();

    public GuildOptions Guild { get; set; } = new GuildOptions();

    public BattleOptions Battle { get; set; } = new BattleOptions();

    public ChatOptions Chat { get; set; } = new ChatOptions();

    /// <summary>
    /// Seconds between the snapshots of an online player (position, gold, level...) put in the write-behind
    /// queue (ADR-003). A crash loses at most this much of the player row; gold changes are saved at once.
    /// </summary>
    public int PlayerSnapshotSeconds { get; set; } = 30;

    /// <summary>
    /// Ticks of the world a second. The game goes at the same speed at any rate: a lower one costs less CPU and answers
    /// later (up to a tick for each packet). Not below <see cref="MinTickRate"/>: two hits received in different ticks
    /// look up to a tick closer than they were sent, and the attack speed check (S2-04) leaves the fastest legit
    /// pace (a dagger's, ~117 ms with a limit of ~48) room for the 40 ms of the original's pulse, not for much more.
    /// </summary>
    public int TickRate { get; set; } = 100;

    /// <summary>The language of an account that never chose one (<c>/language</c>): "pt" or "en"</summary>
    public string DefaultLanguage { get; set; } = "pt";

    /// <summary>The original's PASSES_PER_SEC</summary>
    public const int MinTickRate = 25;

    /// <summary>10 ms: the sleep of the tick thread is ~1 ms precise</summary>
    public const int MaxTickRate = 100;
}

public class BattleOptions
{
    /// <summary>
    /// Percent of a monster's hit on a player, before the element resistance (the original's <c>mob_dam</c> event
    /// flag, GetMobDamageRate in CalcAttBonus: 100 unless an event changes it). A change to the configuration applies at
    /// once; a reload with an invalid value is refused with a warning and the previous value stays
    /// (<see cref="BattleSettings"/>).
    /// </summary>
    public int MobDamageRate { get; set; } = 100;

    /// <summary>
    /// Highest element apply (the attack bonus against an element, applies 94 to 99, and the six element resistances) an item proto may
    /// have; above it the start logs a warning for the proto (docs/design/client-systems.md, section 1, risks).
    /// The original's protos go up to 10 and the dragon stones give 10.
    /// </summary>
    public int ElementApplyCap { get; set; } = 20;

    /// <summary>
    /// S2-04: refused attacks far out of reach (past <see cref="AttackAbuseMargin"/>) that close the connection, on
    /// the movement's abuse counter: each is worth 1/this of what closes it, and the counter loses a correction's
    /// worth every 10 s.
    /// </summary>
    public int RefusedAttacksToKick { get; set; } = 10;

    /// <summary>
    /// S2-04: how far past the reach of a normal hit a refused hit starts to count as abuse. Closer, it is only
    /// dropped, as the original's VICTIM_FAR: a target that ran off while the client lags lands there.
    /// </summary>
    public int AttackAbuseMargin { get; set; } = 500;

    /// <summary>
    /// S2-04: hits refused as too fast (the original's IS_SPEED_HACK) that close the connection, on the movement's
    /// abuse counter: each is worth 1/this of what closes it. 50, as the original's SPEEDHACK_LIMIT_COUNT (50 in a
    /// minute); here the counter loses a correction's worth every 10 s instead of starting over every minute.
    /// 0: never closes it, only logs a warning every 50 such hits, as the original's European locales.
    /// </summary>
    public int FastAttacksToKick { get; set; } = 50;

    /// <summary>
    /// S2-04: the original's SPEEDHACK_LIMIT_BONUS (80, a setting there too): the limit between two hits is the
    /// fastest combo step × 100 / (3 × this + the attack speed). Higher is looser.
    /// </summary>
    public int SpeedHackLimitBonus { get; set; } = 80;
}

/// <summary>S2-10: the chat flood limits of each player</summary>
public class ChatOptions
{
    /// <summary>
    /// The chat line (normal or shout) that makes this many in <see cref="WindowSeconds"/> is a flood:
    /// it and the next ones in the window are dropped, and <see cref="FloodAction"/> says what else happens. The
    /// original's CHAT_HACK counter: 10 in 5 s, so 9 pass. Commands do not count, as there (they have <see cref="CommandsPerWindow"/>). 0: no limit
    /// </summary>
    public int FloodLinesPerWindow { get; set; } = 10;

    /// <summary>The window of <see cref="FloodLinesPerWindow"/>, in seconds (the original's 5)</summary>
    public int WindowSeconds { get; set; } = 5;

    public ChatFloodAction FloodAction { get; set; } = ChatFloodAction.Disconnect;

    /// <summary>
    /// Chat commands a player may send in <see cref="WindowSeconds"/>; the ones past it are dropped silently and
    /// count as <see cref="DroppedMessagesToKick"/> says. The client sends some in bursts (the status buttons, one
    /// "/stat_val" per click; the skill "+" buttons; the cube's "/cube r_info" pages), so the default leaves room
    /// for those: 50 in 5 s. Players in a permission group (GMs) have no limit. 0: no limit
    /// </summary>
    public int CommandsPerWindow { get; set; } = 50;

    /// <summary>
    /// With <see cref="ChatFloodAction.Drop"/>: the dropped lines count on the movement's abuse counter (S2-04),
    /// each worth 1/this of what closes the connection, and the counter loses a correction's worth every 10 s. A
    /// flood that goes on (a bot) closes it; a few seconds of one, a player holding Enter, does not.
    /// </summary>
    public int DroppedMessagesToKick { get; set; } = 100;

    /// <summary>Seconds between two shouts of a player, the original's 15; one sooner is dropped, as there. 0: none</summary>
    public int ShoutCooldownSeconds { get; set; } = 15;

    /// <summary>Level a player needs to shout, the original's 15 (3 without a locale); below, its message. 0: any</summary>
    public int ShoutMinLevel { get; set; } = 15;

    /// <summary>
    /// Whispers a player sends in a burst, each less than <see cref="WhisperBurstSeconds"/> after the one before;
    /// the next is a flood and <see cref="WhisperFloodAction"/> says what happens. The original's PMCounter: 4
    /// pass, the 5th closes. A whisper to oneself does not count, as there. 0: no limit
    /// </summary>
    public int WhispersPerBurst { get; set; } = 4;

    /// <summary>The gap after a whisper that ends the burst of <see cref="WhispersPerBurst"/> (the original's 1 s)</summary>
    public int WhisperBurstSeconds { get; set; } = 1;

    /// <summary>What a whisper flood does: as <see cref="FloodAction"/>, with its own counter</summary>
    public ChatFloodAction WhisperFloodAction { get; set; } = ChatFloodAction.Disconnect;
}

/// <summary>S2-10: what a chat flood does besides dropping the line</summary>
public enum ChatFloodAction
{
    /// <summary>Closes the connection at the first flooding line, as the original (CHAT_HACK)</summary>
    Disconnect,

    /// <summary>
    /// Only drops the lines and counts them as abuse (<see cref="ChatOptions.DroppedMessagesToKick"/>): an
    /// alternative that does not throw out a player who types too fast
    /// </summary>
    Drop,
}

public class GuildOptions
{
    /// <summary>
    /// Days a player cannot join or create a guild after leaving one (original guild_withdraw_delay)
    /// </summary>
    public int WithdrawDelayDays { get; set; } = 1;

    /// <summary>
    /// Days a player cannot join or create a guild after disbanding one (original guild_disband_delay)
    /// </summary>
    public int DisbandDelayDays { get; set; } = 1;
}

public class DropOptions
{
    /// <summary>
    /// Seconds only the killer (or their party) can pick up a monster drop. The original uses 10, raised to 30 in
    /// its Europe locales (SetOwnership); 30 is this project's choice.
    /// </summary>
    public int OwnershipSeconds { get; set; } = 30;

    /// <summary>
    /// Contains the delta chances for normal and boss monsters
    /// <remarks>Delta chance is applied in auxiliary item drop calculations in basis of the monster level that got killed.
    /// Check <see cref="QuantumCore.Game.Services.DropProvider"/> for implementation details</remarks>
    /// </summary>
    public DeltaChances Delta { get; set; } = new DeltaChances();

    /// <summary>
    /// Contains metin stone info regarding spirit stone chances and rank level chances (+0,+1,+2...)
    /// </summary>
    public IReadOnlyList<MetinStoneDrop> MetinStones { get; set; } = new List<MetinStoneDrop>();

    /// <summary>
    /// Contains the spirit stone ids (at +0) that are used in metin drops
    /// </summary>
    public IReadOnlyList<uint> SpiritStones { get; set; } = new List<uint>();
}

/// <summary>
/// Drop percentage by level difference, index <c>monster level + 15 - player level</c> clamped to 0..30
/// (the original's PERCENT_LVDELTA). Empty means the original's tables; a configured table has 31 entries.
/// </summary>
public class DeltaChances
{
    /// <summary>Entries of a table: level differences from -15 to +15 (the original's MAX_EXP_DELTA_OF_LEV)</summary>
    public const int Size = 31;

    /// <summary>The original's aiPercentByDeltaLevForBoss_euckr</summary>
    public static readonly IReadOnlyList<uint> OriginalBoss =
    [
        1, 3, 5, 7, 15, 30, 60, 90, 91, 92, 93, 94, 95, 97, 99, // -15 .. -1
        100, // 0
        105, 110, 115, 120, 125, 130, 135, 140, 145, 150, 155, 160, 165, 170, 180, // +1 .. +15
    ];

    /// <summary>The original's aiPercentByDeltaLev_euckr</summary>
    public static readonly IReadOnlyList<uint> OriginalNormal =
    [
        1, 5, 10, 20, 30, 50, 70, 80, 85, 90, 92, 94, 96, 98, 100, // -15 .. -1
        100, // 0
        105, 110, 115, 120, 125, 130, 135, 140, 145, 150, 155, 160, 165, 170, 180, // +1 .. +15
    ];

    // Empty by default: a list set here would be appended to by the configuration binder instead of replaced
    public IReadOnlyList<uint> Boss { get; set; } = [];
    public IReadOnlyList<uint> Normal { get; set; } = [];

    public IReadOnlyList<uint> BossOrOriginal => Boss.Count > 0 ? Boss : OriginalBoss;
    public IReadOnlyList<uint> NormalOrOriginal => Normal.Count > 0 ? Normal : OriginalNormal;

    /// <summary>Startup check: a configured table must have one entry per level difference</summary>
    public bool IsValid => Boss.Count is 0 or Size && Normal.Count is 0 or Size;
}

public class SkillsOptions
{
    /// <summary>
    /// Skill book id that is used when creating a specific skill book for a skill
    /// </summary>
    public uint GenericSkillBookId { get; set; } = 50300;

    /// <summary>
    /// Identifier for iterating over skill book ids
    /// </summary>
    public uint SkillBookStartId { get; set; } = 50400;

    /// <summary>
    /// Consumed player experience when using a skill book
    /// </summary>
    public int SkillBookNeededExperience { get; set; } = 20000;

    /// <summary>
    /// Minimum delay to wait after using a skill book
    /// </summary>
    public int SkillBookDelayMin { get; set; } = 64800;

    /// <summary>
    /// Maximum delay to wait after using a skill book
    /// </summary>
    public int SkillBookDelayMax { get; set; } = 108000;

    /// <summary>
    /// Identifier for the soul stone item
    /// </summary>
    public int SoulStoneId { get; set; } = 50513;

    /// <summary>
    /// How long after a skill is used its hits still count, in ms: a hit that comes later is refused (the original's
    /// check of too long a skill term). 0 turns it off.
    /// </summary>
    public int CastWindowMs { get; set; } = 1500;

    /// <summary>
    /// The hits one cast may land on the same target with attack packets (a skill number and its count); every other
    /// skill: one. The client sends a packet per hit of a skill with more.
    /// </summary>
    public Dictionary<byte, int> HitsPerTarget { get; set; } = new()
    {
        [1] = 3, // three-way cut
        [33] = 3, // rolling dagger
        [46] = 7, // repetitive shot
        [139] = 10, // horse escape
        [140] = 5 // horse wild attack (bow)
    };

    /// <summary>
    /// The hits one cast lands over all its victims when the table gives no <c>MaxHit</c> (0): never unlimited
    /// </summary>
    public int DefaultMaxHit { get; set; } = 12;

    /// <summary>The most different victims one cast may reach, whatever its budget</summary>
    public int MaxTargetsPerCast { get; set; } = 16;

    /// <summary>
    /// A skill's wait is saved with the player, to go on after a relog, when more than this many seconds are left
    /// (shorter ones are not worth a row)
    /// </summary>
    public int CooldownSaveSeconds { get; set; } = 5;

    /// <summary>Seconds between the hits of poison and fire</summary>
    public int StatusIntervalSeconds { get; set; } = 3;

    /// <summary>How many times poison hurts, and how many fire</summary>
    public int PoisonTicks { get; set; } = 10;

    public int FireTicks { get; set; } = 5;

    /// <summary>Poison per mille of the victim's maximum HP at each hit: a player, and a monster by rank (pawn to king)</summary>
    public int PoisonRatePlayer { get; set; } = 50;

    public IReadOnlyList<int> PoisonRateByRank { get; set; } = [80, 50, 40, 30, 25, 1];

    /// <summary>
    /// The chance in percent that poison takes on a victim of a higher level, by levels of difference (0 to 8 or more):
    /// the same level or lower always takes.
    /// </summary>
    public IReadOnlyList<int> PoisonLevelChance { get; set; } = [100, 90, 80, 70, 50, 30, 10, 5, 0];

    /// <summary>The movement speed points a slow takes away</summary>
    public int SlowPoints { get; set; } = 30;

    /// <summary>How many seconds the stun of a skill that sends its target flying lasts, on the target it was used on</summary>
    public int CrushStunSeconds { get; set; } = 4;

    /// <summary>
    /// The chain lightning: how many victims one use may strike, by skill level (the lowest level of each step and its
    /// count). Below the first step it strikes none. The wait between two victims and how far from the last one the
    /// next is looked for are the other two.
    /// </summary>
    public Dictionary<int, int> ChainLightningSteps { get; set; } = new()
    {
        [1] = 2,
        [9] = 3,
        [19] = 4,
        [24] = 5
    };

    public int ChainLightningDelayMs { get; set; } = 200;

    public int ChainLightningRange { get; set; } = 1000;

    /// <summary>
    /// The toggle that strikes on its own (the sura's Muyeong): the wait before its first strike and between strikes, in
    /// milliseconds, and how far from its user it looks for a victim, in units
    /// </summary>
    public int MuyeongFirstPulseMs { get; set; } = 1000;

    public int MuyeongPulseMs { get; set; } = 3000;

    public int MuyeongRange { get; set; } = 1000;

    /// <summary>How far a skill that throws its victim throws it, in units, and how many times as far a long one does</summary>
    public int CrushSlideLength { get; set; } = 200;

    public int CrushLongMultiplier { get; set; } = 2;

    /// <summary>The ambush from behind or the side, the dagger's addition and the angle that counts as behind</summary>
    public double AmbushBehindAdjust { get; set; } = 1.5;

    public double AmbushOtherAdjust { get; set; } = 1.0;

    public double AmbushDaggerAddition { get; set; } = 0.5;

    public int AmbushBehindAngle { get; set; } = 35;

    /// <summary>What a dagger multiplies the fast attack's damage by</summary>
    public double FastAttackDaggerAdjust { get; set; } = 1.35;
}
