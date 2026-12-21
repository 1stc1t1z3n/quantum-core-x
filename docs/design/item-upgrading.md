# Item upgrading at the blacksmith (refining, +0 to +9)

Owner: `gameplay-engineer`. Date: 21 Dec 2026. Phase 2, item F2-03 (packet CG 96 of S2-18). Code:
`ItemRefinement`, `RefineTables`, `PlayerEntity.Refine.cs`, `RefineRequestHandler`.

The player hands an item to the blacksmith (drags it to the NPC) or uses a scroll on it. The
server shows the cost in yang, the materials and the probability; the player confirms; the server
draws, saves and only then shows the result.

## What stays the same as the original

- **Vnum chain:** in the `item_proto`, `UpgradeId` is the refined (next) vnum and `UpgradeSet` is the refine
  set (the row of the `refine_proto`). Success moves the item to the next vnum on the same instance:
  **stones (sockets) and bonuses stay**.
- **Blacksmith:** the item handed to the NPC shows the window; on failure the item is destroyed; materials and yang are always
  spent. The probability is the one in the table. The blacksmiths are 20016, 20044 (weapons), 20045 (armor), 20046
  (accessories) and 20091 (the second general one).
- **Only items from the bag:** worn items are never refined (as in the original).
- **The refine level** is the number after the last `+` in the item name (+0 to +9).
- **Scrolls** (in the original they are `USE` items of subtype 2, and the first value gives the type). All charge the
  cost from the table and the materials, and are always spent. What changes is the probability and what happens on failure:

| Original type | Probability | On failure | Here (`refine_scrolls.txt`) |
|---|---|---|---|
| blessing | from the table | goes down one level (or stays, if there is no level below) | `blessing` |
| Hyun iron | from the table | the item is supposed to be destroyed | `destroy` |
| scrolls with their own probability per level (0 to 8) | per level | goes down one level | `levels c0 ... c8` |
| of Musin and of memory | 100 %, limited to certain levels | (do not fail) | `fixed 100 min max` |
| of the blue dragon | 80 %, only for stones of level +4 | goes down one level | **not done** (see below) |

- **Discounts and NPCs:** the only discount in the original is at the guild's refine building (10 % less for
  guild members; three times more for another empire). Marriage and Yongbi do not take part in refining. Here there are no
  guild buildings, so the cost is always the one in the table.
- **Limits of the original:** you cannot refine with your own shop open, the sash window, the cube, the dragon soul window
  or while changing map. Here: trade, sash window, map change, busy or expired item (see below).

### What we did not copy, and why

- **The numbers** (costs, probabilities per level, material lists): they stay in configuration files
  outside the repo. The scrolls' own probabilities too. The repo only has the format.
- **Hyun iron:** in the original the warning talks about destruction but the failure leaves the item. Here it destroys, as the warning
  tells the player; whoever wants another rule changes the scroll type in the file.
- **Blue dragon scroll** and the refine set "501" that the original refuses for scrolls: these are
  rules for specific items and sets. Whoever wants them configures them with `fixed`.
- **"Yang only" refining at the demon tower, free refining from the level 7 quest, a 5-minute block per
  event and the failure of minimum level stones:** these are links to quests and events that do not exist here yet.
- **The blessing's step down** uses the previous vnum (`vnum - 1`) if it points to the current item; the original
  looks for any item whose refined vnum is the current one. For the normal chain (consecutive vnums) it gives the same.

## Better than the original

What we actually did, and what the original does not do (or does in separate steps):

| Point | Original | Here |
|---|---|---|
| Validation | on opening and, in part, on confirming | **everything is validated again on confirming**: item (in the player's inventory, in the same cell, with no write in progress, not worn, not expired, outside the sash window and the trade window), materials, yang, distance to the blacksmith (2000), maximum level, whether the offer is still the one shown |
| Write | item, materials and yang in separate steps, saved when the DB happens to | **one single write unit** (ADR-003, 5a): the item, the materials, the scroll and the yang go in the same transaction or none do |
| Result | | **decided and saved before it is shown**: the client only sees the new item, the yang and the result after the commit |
| Database refusing | | everything goes back to what it was (vnum, amounts, yang), the player is disconnected as in the other units and sees "Nada foi cobrado" |
| Repeated request | | the offer is discarded before the first `await`: the second request does nothing |
| Busy item | | `IsHeld`: write in progress, expired, in the sash window or the trade. Material received in a trade not yet saved does not count (it is marked) and the refine waits for the trade to be saved |
| Trade | | whoever is trading does not open or confirm an upgrade; if the trade opens after the offer, the confirmation is refused |
| Probability | the client shows the one from the table even when the scroll uses another | **shows the real one** (the scroll's, per level) |
| Messages | | refusals with a clear message in PT-PT (table below) |
| No files | | the server starts, says "Item refining is OFF" in the log and the blacksmith answers "A melhoria de itens está desligada neste servidor." |

## Flow

1. Blacksmith: the client sends `ITEM_GIVE` (CG 83) to the NPC; the server, if the NPC is a blacksmith, does not open a
   quest dialog. Scroll: `ITEM_USE_TO_ITEM` (CG 60) with a scroll from `refine_scrolls.txt`.
2. The server validates the item and answers with `TPacketGCRefineInformationNew` (GC 119): type, cell, vnums,
   cost, probability and up to 5 materials. Nothing changes in the state.
3. The client shows the window and, on accepting, sends `TPacketCGRefine` (CG 96) with the cell and the type. `255, 255`
   cancels.
4. The server discards the offer, validates everything again, draws (`1..100 <= prob`), saves in one unit and
   sends: the item (`SetItem` or removal), the materials, the yang, a message and the command `RefineSuceeded` or
   `RefineFailed` (the ones the client already knows).

The materials are taken in cell order, from any stack in the inventory (never the item itself, never
a busy item).

## Packets (C++ structs of the client, pack 1)

```c
typedef struct SPacketCGRefine { BYTE header; BYTE pos; BYTE type; } TPacketCGRefine;       // 96, 3 bytes + sequence

struct TMaterial { DWORD vnum; DWORD count; };
typedef struct SRefineTable {
    DWORD src_vnum; DWORD result_vnum; BYTE material_count; int cost; int prob;
    TMaterial materials[5];                                                                  // 57 bytes
} TRefineTable;
typedef struct SPacketGCRefineInformationNew {
    BYTE header; BYTE type; BYTE pos; TRefineTable refine_table;                             // 119, 60 bytes
} TPacketGCRefineInformationNew;
```

`TPacketGCRefineInformation` (GC 95, without `type`) also exists in the client, but only 119 tells the client the type
(0 blacksmith, 2 blessing, 3 destroys, 5 no question, only with 100 %), so we only send 119.

## Messages (PT-PT)

| Situation | Message |
|---|---|
| Server without tables | A melhoria de itens está desligada neste servidor. |
| Trade, sash window or map change | Não podes melhorar itens durante uma troca, com a janela da faixa aberta ou a mudar de mapa. |
| Trade still being saved | A troca ainda está a ser guardada. Tenta outra vez daqui a pouco. |
| Scroll outside its levels | Este pergaminho não funciona neste nível de melhoria. |
| Item at the maximum level, with no refine, or the next one has another size | Este item já está no nível máximo ou não pode ser melhorado. |
| No row in the table | Este item não pode ser melhorado aqui. |
| Blacksmith far (more than 2000) | O ferreiro está longe demais. |
| Item changed cell, worn or from another player | O item mudou de sítio. Mostra-o outra vez. |
| Busy item | Este item não está disponível agora (em troca, na janela da faixa, expirado ou a ser gravado). |
| A stack instead of one item | Só podes melhorar um item de cada vez. Separa a pilha primeiro. |
| Cell or type different from the offer | O pedido não corresponde à melhoria que foi mostrada. |
| Values different from the offer | Os valores da melhoria mudaram. Mostra o item outra vez. |
| No yang | Não tens yang suficiente: a melhoria custa N. |
| No materials | Faltam materiais: Nx NOME. |
| Database refused | Não foi possível gravar a melhoria. Nada foi cobrado. |
| Success | A melhoria correu bem: NOME. |
| Failure at the blacksmith | A melhoria falhou e o item foi destruído. |
| Failure with blessing | A melhoria falhou e o item desceu um nível: NOME. |
| Failure with no loss | A melhoria falhou. O item ficou como estava. |

## Data: `refine_proto.txt` and `refine_scrolls.txt` (optional)

The server reads two optional files from the data folder; without the first nothing is refined, without the second only the blacksmith works.
`#` starts a comment; an invalid line (also a cost above 2,147,483,647) is ignored and logged; for a repeated set the last line wins.

`refine_proto.txt`, one line per set, separated by spaces or tabs:

```
# set  cost  prob  [vnum amount]...   (up to 5 materials; prob from 1 to 100)
7  10000  60  9001 3  9002 1
```

The set is the `refine_set` of the item's `item_proto` (`UpgradeSet`). `refine_scrolls.txt`, one line per scroll (`vnum type [numbers]`):

```
# vnum  type
9100  blessing                      # table chance; failure: goes down one level
9101  destroy                       # table chance; failure: destroys
9102  fixed 100 0 3                 # own chance 100 %, only at levels 0 to 3 (the two levels are optional)
9104  levels 100 90 80 70 60 50 40 30 20   # nine chances, one per level 0 to 8
```

The tests only use invented data like this.

## To confirm

- The vnums of the scrolls of each type and their numbers: they come from the configuration file.
- Whether the `UpgradeId`/`UpgradeSet` of our `item_proto` loader is at the right positions (the order of the fields
  matches the original's, but it was only tested with invented protos).
- The NPC of each region depends on the map data.
- The blessing's step down when the vnum chain is not consecutive.
- Nothing was tried with the graphical client, only with the headless client.
