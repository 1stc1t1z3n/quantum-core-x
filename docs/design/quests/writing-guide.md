# Quest writing guide

For whoever writes QuantumCore PT quests (`quest-designer`) and whoever implements them
(`gameplay-engineer`). All text is original (rule 9 of `CLAUDE.md`): lines, quest names
and scripts from the original are not copied, not even translated. A spec may say that the original has a
similar quest, without quoting it.

## 1. Tone

- **PT-PT, with "tu".** The official Portuguese Metin2 locale addresses the player as tu ("Ganhaste
  %d Yang.") and that is what players know. Older NPCs or NPCs with a rank may use "vós" or
  a more formal tone in a line or two, for color, without switching to "você".
- Sober oriental fantasy, with no internet humor or real-world references. NPCs speak like
  village people: short, concrete sentences, with a detail of the place they are in.
- Each line says one thing. The order the player has to follow appears on the last line of the page.
- No "Olá, aventureiro!" in every quest. Whoever speaks already knows the player from the previous step.
- The spelling of the 1990 Agreement in new text ("atual", "direção"). **Names of items, monsters and
  NPCs are written as the client shows them**, even in the old spelling ("Pêlo de Lobo").

## 2. Vocabulary

Terms that Portuguese-speaking players already use and that we keep as they are: **Yang**, **Metin** (Metin
stone), **Reino** (Shinsoo, Chunjo, Jinno), **Guild**, **Biólogo**, **Grupo** (party), **Duelo**,
**Habilidade**, **Grão-Mestre**, **Poção Vermelha / Azul**, **Armazém**, **Pedra de Espírito**,
**Dungeon** (or "masmorra" in narrative text), **XP** only in rewards ("Experiência" in text).

| Avoid (PT-BR or slang) | Use (PT-PT) |
|---|---|
| você | tu |
| time | equipa (de jogadores) ou grupo (party) |
| upar, subir de level | subir de nível |
| pegar (um item) | apanhar |
| matar os bichos, farmar | caçar, abater |
| tela | ecrã, janela |
| usuário | jogador |
| estou matando, vai lutando | estou a matar, vai a lutar |
| a gente vai | vamos |
| legal, beleza | bom, está bem |
| dropar | deixar cair, largar |
| quest (no texto do NPC) | missão, tarefa, recado |
| PT (party) | grupo |
| equipar o item ("equipa-o") | veste, empunha, põe (conforme o item) |

"Quest" and "drop" may appear in design documents and on Discord; in the game, not.

Brazilians read PT-PT without difficulty, as long as terms used only in Portugal are not used unnecessarily ("bué", "fixe", "miúdo" in the sense of child). When there is PT-BR in the future, it is
another text file (see QM-10), not a mix.

## 3. Length of lines

The client does not break lines by itself: each line ends where the server puts `[ENTER]` (in our
engine, each call to `Text(...)`). We measured the original's lines in English: median of 43
characters per line, 90 % up to 49, 99 % up to 60. Portuguese takes up more space than English.

| Thing | Limit | Why |
|---|---|---|
| Dialog line | **up to 50 characters**, preferably 45 | Fits the width of the normal window without cutting |
| Lines per page | **up to 6**, then `[NEXT]` | The window shows the rest with a scroll bar, and nobody uses it |
| Pages per conversation | up to 3; 4 only in the conversation that opens or closes the chain | The player wants to play |
| Choice option | up to 30 characters, at most 5 options | The buttons are narrow |
| Quest title (letter) | **up to 28 characters** | `QuestInfo` has 31 bytes; the client treats 28 as the useful maximum |
| Name of the counter or the clock | **up to 16 characters** | 17 bytes in `QuestInfo` |
| Name of a target (arrow) | up to 32 characters | 33 bytes in `TargetCreate` |

Characters: only those of code page **1252** (Portuguese accented letters, "ç", "«»", "…" and "–"
fit). No emoji. Do not use `[`, `]`, `;` or `|` in the text: they are the marks of tags and choices
(the engine does a `Debug.Assert` against `;` and `|` in options). Until QM-01 exists, accents arrive as
"?": specs are written with accents anyway.

Colors (`[COLOR]`) only for the name of an item or a place, never for whole sentences.

## 4. Format of a spec

Each quest has a section with these fields, in this order. A chain lives in one file
(`chain-NN-<name>.md`); a loose quest, in `<name>.md`.

```markdown
### M<n> — <Title (≤ 28)>

| Field | Value |
|---|---|
| Id | `<stable id, e.g. sino_03>` |
| Level | minimum and recommended |
| Prerequisites | earlier quests, class, kingdom, items |
| Teaches | the game system the player learns |
| NPCs | vnum, name in the client and map |
| Repetition | once / daily / weekly |

**Objective.** One sentence, from the player's point of view.

**Steps.** Numbered list. Each step says the event that advances it (NPC click, kill, handover,
place, level…) and what appears on the letter (title, counter).

**Dialogs.** Text blocks, one line per client line. `[NEXT]` separates pages; choices
are written `> 1. text`. Say who speaks. The last option of a choice is always the neutral one (for
example "Agora não"), because that is the one Esc picks. The dialog lines stay in PT-PT.

**Rewards (provisional).** XP, Yang and items (vnum and name in the client), by class where
relevant. The `balance-designer` sets the numbers.

**Failure and repetition.** What happens if the player dies, leaves, loses the item, has a full
inventory or does the steps out of order.

**The server validates.** Distance to the NPC, items and counts, who counts for the kill, limits.

**E2E scenario.** The headless test that proves the quest, in steps (`docs/plan/HEADLESS-TESTS.md`).
```

Rules for rewards:

- XP is also written as a percentage of the XP missing for the next level, at the
  recommended level (classic table: level 1 → 300, 5 → 4,300, 10 → 33,000, 15 → 130,000, 19 → 365,000).
- Items only if the client has them and the player can use them at the level at which they receive them.
- No shop items (XP rings, premium elixirs): the ROADMAP promises "a shop without power".
- Full inventory: the quest does not end and the NPC says why. The reward is never lost.
