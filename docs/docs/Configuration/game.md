# Game Settings

The [`Hosting`](common.md#hosting) settings also apply, among them `Hosting:MaxConnectionsPerIp` (connections per IP, counted by this server alone) and the login failure limits (`Hosting:MaxLoginFailuresPerIp` and the others, counted by the auth and the game servers together).

|Key|Type|Default|Required|Examples|Notes|
|---|---|---|---|---|---|
|`maps`|`string[]`||`true`|`["metin2_map_a1","metin2_map_b1","metin2_map_c1"]`|Maps this core is handling|


## Auth

Section: `Auth`

|Key|Type|Default|Required|Examples|Notes|
|---|---|---|---|---|---|
|`BaseUrl`|`string`|`http://localhost:5000`|`false`|`http://auth:5000`|Http endpoint base for communicating with the auth server (the check of a delete code). Use an internal address; never publish this port|
|`Credential`|`string`||outside Development|a random value of 32 or more characters|Shared with the auth server (the same value in both). From 32 to 256 printable characters. Never put it in the repository|
|`CredentialFile`|`string`||`false`|`/run/secrets/qcx-auth-credential`|Path of a file that holds the credential (a mounted secret); used instead of `Credential` when set|

Without the credential the game still asks, without one, and the auth server refuses (outside Development): deleting a character is then refused with the normal failure answer. In the single-process mode (`Executables/Single`) no HTTP and no credential are used. The Aspire AppHost generates one and gives it to both servers.

## Game

Section: `Game`

|Key|Type|Default|Required|Examples|Notes|
|---|---|---|---|---|---|
|`Game:InGameShop`|`string`|`https://example.com/`|`false`|`https://example.com/`|URL that will be opened when the client clicks on the item shop|
|`Game:PlayerSnapshotSeconds`|`int`|`30`|`false`|`60`|Seconds between saves of each online player (position, gold, level...) through the write-behind queue. A crash loses at most this much of the player; gold changes are saved at once|
|`Game:TickRate`|`int`|`100`|`false`|`50`, `25`|Ticks of the world a second, `25` (the original's) to `100`; outside it the start fails. The game goes at the same speed at any rate (regeneration, attacks, movement, affects, respawns). A lower rate costs less CPU and answers later: a packet waits up to one tick (40 ms at 25), and a connection runs one packet a tick of those that are not movement or combat (items, chat, shops)|
|`Game:DefaultLanguage`|`string`|`pt`|`false`|`en`|Language of the server's texts (and the NPC names) for an account that never chose one: `pt` (European Portuguese) or `en`; anything else fails the start. A player changes it with `/language pt\|en`, kept with the account (auth database) for the next logins|

## Commands

Section: `Game:Commands`

| Key          | Type   | Default | Required | Examples | Notes                                                                                                                                   |
|--------------|--------|---------|----------|----------|-----------------------------------------------------------------------------------------------------------------------------------------|
| `StrictMode` | `bool` | `false` | `false`  | `true`   | Will throw exceptions (and maybe disconnect the player) when commands fail. Used for testing. Otherwise sends chat messages in response |

### Skills

Section: `Game:Skills`

|Key|Type|Default|Required|Examples|Notes|
|---|---|---|---|---|---|
|`GenericSkillBookId`|`uint`|`50300`|`false`|`50300`|Skill book id that is used when creating a specific skill book for a skill|
|`SkillBookStartId`|`uint`|`50400`|`false`|`50400`|Identifier for iterating over skill book ids|
|`SkillBookNeededExperience`|`int`|`50400`|`false`|`50400`|Consumed player experience when using a skill book|
|`SkillBookDelayMin`|`int`|`64800`|`false`|`64800`|Minimum delay to wait after using a skill book|
|`SkillBookDelayMax`|`int`|`108000`|`false`|`108000`|Maximum delay to wait after using a skill book|
|`SoulStoneId`|`int`|`50513`|`false`|`50513`|Identifier for the soul stone item|
|`CastWindowMs`|`int`|`1500`|`false`|`1000`, `0`|How long after an attack skill is used its hits still count, in ms. `0` turns the check off|
|`HitsPerTarget`|`map byte to int`|`{1:3, 33:3, 46:7, 139:10, 140:5}`|`false`|`{"1": 3}`|Hits one use of the skill (its number) may land on the same victim, by attack packet, shot or area. Any skill not listed: `1`|
|`DefaultMaxHit`|`int`|`12`|`false`|`8`|Hits one use lands over all its victims when the skill table gives no `MaxHit` (`0`). Never unlimited|
|`MaxTargetsPerCast`|`int`|`16`|`false`|`10`|Most different victims one use may reach|
|`CooldownSaveSeconds`|`int`|`5`|`false`|`10`|A skill's wait is saved with the player, to go on after a relog, when more than this many seconds are left|
|`StatusIntervalSeconds`|`int`|`3`|`false`|`2`|Seconds between the hits of poison and fire|
|`PoisonTicks`|`int`|`10`|`false`|`10`|Hits of a poison|
|`FireTicks`|`int`|`5`|`false`|`5`|Hits of a burn|
|`PoisonRatePlayer`|`int`|`50`|`false`|`50`|Per mille of the maximum HP a poison takes on a player each hit, less the player's poison reduction|
|`PoisonRateByRank`|`int[]`|`[80,50,40,30,25,1]`|`false`||Per mille of the maximum HP a poison takes on a monster each hit, by rank (pawn to king)|
|`PoisonLevelChance`|`int[]`|`[100,90,80,70,50,30,10,5,0]`|`false`||Percent chance a poison takes on a victim of a higher level, by levels of difference (the last entry for more). The same level or lower always takes|
|`SlowPoints`|`int`|`30`|`false`|`30`|Movement speed points a slow takes away|
|`CrushStunSeconds`|`int`|`4`|`false`|`4`|Seconds a skill that throws its victim stuns the one it was aimed at|
|`ChainLightningSteps`|`map int to int`|`{1:2, 9:3, 19:4, 24:5}`|`false`|`{"1": 2}`|How many victims one use of the chain lightning strikes, by skill level: the lowest level of each step and its count. Below the first step: none|
|`ChainLightningDelayMs`|`int`|`200`|`false`|`200`|Wait between one victim of the chain lightning and the next, in milliseconds|
|`ChainLightningRange`|`int`|`1000`|`false`|`1000`|How far from the last victim the chain lightning looks for the next, in units|
|`MuyeongFirstPulseMs`|`int`|`1000`|`false`|`1000`|Wait before the toggle that strikes on its own (Muyeong) first strikes, in milliseconds|
|`MuyeongPulseMs`|`int`|`3000`|`false`|`3000`|Wait between its strikes, in milliseconds|
|`MuyeongRange`|`int`|`1000`|`false`|`1000`|How far from its user it looks for a victim, in units|
|`CrushSlideLength`|`int`|`200`|`false`|`200`|Units a skill that throws its victim throws it, away from the user, or as far as the ground allows|
|`CrushLongMultiplier`|`int`|`2`|`false`|`2`|How many times as far a long throw goes|
|`AmbushBehindAngle`|`int`|`35`|`false`|`35`|Degrees between the two facings under which a hit counts as from behind|
|`AmbushBehindAdjust`|`double`|`1.5`|`false`|`1.5`|The ambush's multiplier from behind|
|`AmbushOtherAdjust`|`double`|`1.0`|`false`|`1.0`|The ambush's multiplier from the side|
|`AmbushDaggerAddition`|`double`|`0.5`|`false`|`0.5`|What a dagger adds to the ambush's multiplier|
|`FastAttackDaggerAdjust`|`double`|`1.35`|`false`|`1.35`|What a dagger multiplies the fast attack's damage by|

### Drops

Section: `Game:Drops`

|Key|Type|Default|Required|Examples|Notes|
|---|---|---|---|---|---|
|`OwnershipSeconds`|`int`|`30`|`false`|`10`|Seconds only the killer (or a member of the killer's party, for the killer) can pick up a monster item drop. The original uses 10, raised to 30 in its Europe locales; 30 is this project's choice; `0` = no ownership (negative values count as `0`). Ground items disappear after 5 minutes (gold dropped by a player after 150 s)|

### Battle

Section: `Game:Battle`

|Key|Type|Default|Required|Examples|Notes|
|---|---|---|---|---|---|
|`MobDamageRate`|`int`|`100`|`false`|`150`|Percent of every monster hit on a player, applied first in the attack bonus, before the element resistance. Same as the original's `mob_dam` event flag: change it for an event; a configuration reload applies at once. Cannot be negative: the start fails, and a reload with a negative value is refused with a warning, keeping the previous rate|
|`ElementApplyCap`|`int`|`20`|`false`|`15`|Highest element apply (attack bonus against an element, applies 94 to 99, or one of the six element resistances) an item proto should have. At startup, each proto above it logs one warning. The original's protos go up to 10. Cannot be negative|
|`RefusedAttacksToKick`|`int`|`10`|`false`|`20`|normal hits refused as out of reach by more than `AttackAbuseMargin` that close the connection, on the movement's abuse counter: each is worth 1/this of what closes it, and the counter loses a correction's worth every 10 s. Above `0`|
|`AttackAbuseMargin`|`int`|`500`|`false`|`300`|how far past the reach of a normal hit (300, or 115 % of a melee monster's range) a refused hit starts to count as abuse. Closer it is only dropped, as the original's VICTIM_FAR: a target that ran off while the client lags lands there. Cannot be negative|
|`FastAttacksToKick`|`int`|`50`|`false`|`100`, `0`|hits refused as too fast (the original's IS_SPEED_HACK) that close the connection, on the movement's abuse counter: each is worth 1/this of what closes it. 50, as the original's SPEEDHACK_LIMIT_COUNT. `0`: never closes it, only logs a warning every 50 such hits, as the original's European locales|
|`SpeedHackLimitBonus`|`int`|`80`|`false`|`100`|the original's SPEEDHACK_LIMIT_BONUS: the limit between two hits is the fastest combo step × 100 / (3 × this + the attack speed). Higher is looser. 1 to 10000000|

### Chat

Section: `Game:Chat`

|Key|Type|Default|Required|Examples|Notes|
|---|---|---|---|---|---|
|`FloodLinesPerWindow`|`int`|`10`|`false`|`10`, `0`|the chat line (normal or shout) that makes this many in `WindowSeconds` is a flood: it and the next ones in the window are dropped, and `FloodAction` says what else happens. As the original's CHAT_HACK counter: 10 in 5 s, so 9 pass. Commands (`/stat st` and the others) do not count, as there. `0`: no limit|
|`WindowSeconds`|`int`|`5`|`false`|`5`, `1`|the window of `FloodLinesPerWindow`, the original's 5. Above `0`|
|`FloodAction`|`ChatFloodAction`|`Disconnect`|`false`|`Disconnect`, `Drop`|`Disconnect`: the flooding line closes the connection, as the original. `Drop`, the alternative that throws out nobody who types too fast: the lines are only dropped and count on the abuse counter (`DroppedMessagesToKick`)|
|`CommandsPerWindow`|`int`|`50`|`false`|`50`, `0`|chat commands (`/stat_val`, `/skillup`, `/cube ...`) a player may send in `WindowSeconds`; they do not count on `FloodLinesPerWindow`. Past it they are dropped silently and count on the movement's abuse counter as `DroppedMessagesToKick` says (a flood that goes on closes the connection). The default leaves room for the client's bursts (a click per stat point, the cube's info pages). Players in a permission group (GMs) have no limit. `0`: no limit|
|`DroppedMessagesToKick`|`int`|`100`|`false`|`50`|with `Drop` only: dropped lines count on the movement's abuse counter, with the refused moves and attacks; each is worth 1/this of what closes the connection, and the counter loses a correction's worth every 10 s. A flood that goes on (a bot) is closed, a few seconds of one is not. Above `0`|
|`ShoutCooldownSeconds`|`int`|`15`|`false`|`30`, `0`|seconds between two shouts of a player, as the original; one sooner is dropped silently, before it takes any prism. `0`: none|
|`ShoutMinLevel`|`int`|`15`|`false`|`3`, `0`|level a player needs to shout, as the original (15; 3 without a locale). Below, the original's message: "Precisas de ser nível 15 para poderes usar o Chamar." `0`: any level|
|`WhispersPerBurst`|`int`|`4`|`false`|`4`, `0`|whispers have their own counter, as the original's PMCounter, and do not count on `FloodLinesPerWindow`: a burst is whispers each less than `WhisperBurstSeconds` after the one before, and the one after this many is a flood (the original's 4: the 5th closes). A whisper to a name that is not online counts, one to oneself does not, as there. `0`: no limit|
|`WhisperBurstSeconds`|`int`|`1`|`false`|`1`, `2`|the gap after a whisper that ends its burst, the original's 1 s. Above `0`|
|`WhisperFloodAction`|`ChatFloodAction`|`Disconnect`|`false`|`Disconnect`, `Drop`|as `FloodAction`, for the whispers: `Disconnect` closes the connection at once, as the original; `Drop` only drops them and counts them on the abuse counter (`DroppedMessagesToKick`)|

## Jobs

Section: `job` (array, defaults built in)

Starting stats and HP/SP growth per job. The list must have exactly 4 entries, one per job in this order: warrior, ninja, sura, shaman; both genders of a job share its entry. Any other number of entries fails at startup.

|Key|Type|Default|Required|Examples|Notes|
|---|---|---|---|---|---|
|`job:N:St`, `Ht`, `Dx`, `Iq`|`byte`|per job|`false`|`6`|Starting status points|
|`job:N:StartHp`, `StartSp`|`uint`|per job|`false`|`600`|HP/SP at level 1|
|`job:N:HpPerHt`, `SpPerIq`|`uint`|`40`, `20`|`false`|`40`|Max HP per HT, max SP per IQ|
|`job:N:HpPerLevelMin`, `HpPerLevelMax`|`uint`|`36`, `44`|`false`|`36`|HP gained per level: drawn once at each level-up (inclusive range) and saved on the character|
|`job:N:SpPerLevelMin`, `SpPerLevelMax`|`uint`|`18`, `22`|`false`|`18`|SP gained per level, drawn and saved like the HP|

## Movements

Section: `Movements`

The log of item and yang movements (what moved, why, from whom to whom; see `docs/design/item-history.md`). The lines are written in the transaction of the change itself and only ever added, so the tables grow all the time: decide the retention before the first public test.

|Key|Type|Default|Required|Examples|Notes|
|---|---|---|---|---|---|
|`Movements:RetentionDays`|`int`|`0`|`false`|`90`|Lines older than this many days are deleted. `0` keeps everything and the purge does nothing|
|`Movements:BatchSize`|`int`|`2000`|`false`|`5000`|Lines deleted per statement, so the tables are never locked for long|
|`Movements:Interval`|`TimeSpan`|`01:00:00`|`false`|`00:30:00`|Time between two runs of the purge and of the size check|
|`Movements:WarnRows`|`long`|`50000000`|`false`|`10000000`|The server logs a warning, at start and at every interval, when the item or yang table holds more lines than this (counted as the span of the ids, never with a `COUNT`). `0` turns the warning off. It does not delete anything|

The totals of consumables and of yang picked up (one line per player and minute) are always on; their window is not a setting.
