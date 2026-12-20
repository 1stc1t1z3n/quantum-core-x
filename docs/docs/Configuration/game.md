# Game Settings

The [`Hosting`](common.md#hosting) settings also apply, among them `Hosting:MaxConnectionsPerIp` (connections per IP, counted by this server alone).

|Key|Type|Default|Required|Examples|Notes|
|---|---|---|---|---|---|
|`maps`|`string[]`||`true`|`["metin2_map_a1","metin2_map_b1","metin2_map_c1"]`|Maps this core is handling|


## Auth

Section: `Auth`

|Key|Type|Default|Required|Examples|Notes|
|---|---|---|---|---|---|
|`BaseUrl`|`string`|`http://localhost:5000`|`false`|`http://localhost:5000`|Http endpoint base for communicating with the auth server|

## Game

Section: `Game`

|Key|Type|Default|Required|Examples|Notes|
|---|---|---|---|---|---|
|`Game:InGameShop`|`string`|`https://example.com/`|`false`|`https://example.com/`|URL that will be opened when the client clicks on the item shop|
|`Game:PlayerSnapshotSeconds`|`int`|`30`|`false`|`60`|Seconds between saves of each online player (position, gold, level...) through the write-behind queue. A crash loses at most this much of the player; gold changes are saved at once|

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
