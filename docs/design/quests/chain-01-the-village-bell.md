# Chain 01 — O Sino da Aldeia (The Village Bell)

Owner: `quest-designer`. State: proposal, for review by the `game-designer` and the `balance-designer`.
Implementation: `gameplay-engineer`, after the engine pieces in `README.md` (section 3).

Seven story quests for levels 1 to 20 and one daily that stays open at the end. They teach the game
in the order the player needs it: walking and fighting, shops and inventory, skills, drops and
handovers, group and Metin stones, duel. All text is original. The rewards are **provisional**.
The names of NPCs, monsters and items are written as the client shows them (in Portuguese), and so are
the dialog lines and the texts the player reads.

## The story

In the square of every village of the three kingdoms there is a bronze bell. At the end of the day, the Captain rings it, and the
wolves of the hills back off: so the old folk say, and the wolves seem to believe it. Three nights ago a
Metin stone fell in the fields. The crash cracked the clapper and the bell went silent. Since then the wolves come
closer and angrier.

The player has just arrived in the village. The Captain needs someone who fights. The Town Guard sets them to
hunting, the merchants equip them, the Old Woman teaches them a combat path, the Blacksmith remakes the
clapper with wolf claws in the alloy, and a group destroys the stone. Before letting the recruit ring the
bell, the Captain wants to see them in a duel. In the end the bell rings again and the whole village hears it.

The same chain runs in the three villages with the same NPC vnums; only the map and the name of the village change.

## NPCs and maps

The server hosts only the three village maps (`Executables/*/appsettings.json`): `metin2_map_a1`
(Shinsoo, village Yongan), `metin2_map_b1` (Chunjo, village Joan) and `metin2_map_c1` (Jinno, village
Pyungmoo). All the NPCs below exist in the three `npc.txt` and in the client. The coordinates are the
local ones from `npc.txt` (in map units, as in the file), so that whoever implements it can find the NPC.
The `gameplay-engineer` confirms that the spawns are in our data.

| Vnum | Name in the client | a1 (Shinsoo) | b1 (Chunjo) | c1 (Jinno) | Role in the chain |
|---|---|---|---|---|---|
| 20355 | Capitão | 573, 531 | 772, 682 | 286, 639 | Gives the chain, M5, M6, end, daily |
| 20354 | Guarda da Cidade | 605, 663 | 571, 558 | 468, 714 | M1 (already used by the `TestQuest`, which is not registered) |
| 9003 | Loja Geral | 678, 565 | 590, 689 | 383, 693 | M2 (it is also a shop) |
| 9002 | Vendedor de Armaduras | 596, 605 | 676, 617 | 403, 586 | M2 (it is also a shop) |
| 9006 | Idosa | 633, 622 | 588, 633 | 417, 671 | M3 |
| 20016 | Ferreiro | 672, 556 | 594, 692 | 393, 692 | M4, M7 (it will also upgrade items in the future) |

Monsters (level from the `mob_proto`), all in the `regen.txt` of the three maps:

| Vnum | Name in the client | Level | Used in |
|---|---|---|---|
| 101 | Cão Selvagem | 1 | M1 |
| 102 | Lobo | 3 | M3 |
| 103 | Lobo Alfa | 4 | M4 (drop) |
| 104 | Lobo Azul | 6 | M4 (drop) |
| 105 | Lobo Alfa Azul | 9 | daily |
| 109 | Javali Selvagem Rubro | 10 | daily |
| 106 | Lobo Cinza | 13 | M6, daily |
| 107 | Lobo Alfa Cinza | 16 | M7, daily |
| 8002 | Metin do Combate | 10 | M5 (`stone.txt` of the three maps) |

## Summary

| # | Id | Title | Level | Teaches | Repetition |
|---|---|---|---|---|---|
| M1 | `sino_01` | Recém-Chegado | 1–3 | walking, talking to NPCs, attacking, potions | once |
| M2 | `sino_02` | Bem Equipado | 3–5 | shop, inventory, wearing equipment | once |
| M3 | `sino_03` | Os Dois Caminhos | 5–6 | skill path, skill points | once |
| M4 | `sino_04` | O Badalo Rachado | 6–9 | drops, picking up, handing items to an NPC | once |
| M5 | `sino_05` | A Pedra Caída | 10–12 | group, Metin stones | once |
| M6 | `sino_06` | A Prova do Capitão | 12–16 | duel (`/pvp`) | once |
| M7 | `sino_07` | O Sino Volta a Tocar | 16–20 | closing the story, message to the map | once |
| D1 | `sino_d1` | Ronda ao Anoitecer | 10–20 | daily quest | daily |

Rules common to all:

- Progress is saved (QM-03): leaving the game, dying or changing channel does not lose it.
- Kills count for whoever lands the last hit and for the group members on the same map within
  5,000 units (50 m) of the monster, if they have the step active. Counters do not go over the total.
- Only one dialog open at a time. Closing the window midway does not advance or spoil anything (QM-02).
- Full inventory at the moment of the reward: the NPC says "Arranja espaço no inventário e volta."
  and the quest stays on the same step.
- With letters (QM-06), each step shows a letter with the title and, if there is one, the counter. Without letters,
  the server sends the same indication as a chat message on entering and on changing step.
- With arrows (QM-07), each "talk to X" step puts the arrow on the right NPC of the player's village.

---

### M1 — Recém-Chegado

| Field | Value |
|---|---|
| Id | `sino_01` |
| Level | minimum 1, recommended 1–3 |
| Prerequisites | none; appears to whoever enters with level ≤ 5 and does not have the chain |
| Teaches | walking around the village, talking to NPCs, attacking, using potions |
| NPCs | 20355 Capitão, 20354 Guarda da Cidade (a1, b1, c1) |
| Repetition | once |

**Objective.** Help the Guard drive the Cães Selvagens away from the edge of the village.

**Steps.**

1. `login` event: letter "Recém-Chegado" (or a message) telling the player to talk to the Capitão.
2. Click on the Capitão (20355): dialog A. With "Vou já", it moves to step 3.
3. Click on the Guarda da Cidade (20354): dialog B; receives 5× Poção Vermelha(P) (27001).
4. "Arrived at the place" event at the edge of the field (QM-07): a point to be chosen by the `gameplay-engineer`
   next to the first group of Cães Selvagens of each map. Without QM-07 this step is skipped.
5. Kill 10× Cão Selvagem (101). Counter "Cães Selvagens" 0/10.
6. Click on the Guarda: dialog C and reward.

The original has a similar starter quest, which takes the player to the town guard and then to the
shop; this one reuses nothing from it besides the idea.

**Dialogs.**

A. Capitão, step 2:

```text
Chegaste em má altura, forasteiro.
Ou em boa, se souberes segurar uma arma.
Ao fim de cada dia toco o sino da praça,
e o som manda os lobos de volta às colinas.
Há três noites que o sino não toca.
[NEXT]
Caiu uma pedra do céu nos campos.
O estrondo rachou o badalo, e desde então
os lobos chegam cada vez mais perto.
Preciso de quem lute. Fala com o Guarda
da Cidade, do outro lado da aldeia.
> 1. Vou já.
> 2. Agora não.
```

With "Agora não": `Volta quando quiseres. O sino espera.` and it stays on step 2.

B. Guarda da Cidade, step 3:

```text
O Capitão mandou-te? Ainda bem.
Os Cães Selvagens já rondam a orla do campo.
Vai até lá e abate dez deles.
Toma cinco Poções Vermelhas. Arrasta-as para
a barra de atalhos e carrega na tecla certa
quando a vida descer.
```

C. Guarda da Cidade, step 6:

```text
Dez a menos. Os outros vão pensar duas vezes.
Tens jeito para isto, mas essa roupa não
aguenta uma dentada de lobo.
Passa pela Loja Geral antes que a noite caia.
```

**Rewards (provisional).**

| When | XP | Yang | Items |
|---|---|---|---|
| Step 3 | — | — | 5× 27001 Poção Vermelha(P) |
| Step 6 | 1,000 (67 % of level 3) | 1,000 | — |

**Failure and repetition.** Dying does not reset the counter. If the player leaves on step 5, they come back with the
counter where it was. If they are already above level 5 when they first enter (an old character),
the chain starts all the same, but only if they click the Capitão (no automatic letter).

**The server validates.** Range to the NPC (the same as S1-14) on each click; only kills of 101
count; the potions of step 3 are given once (flag `pocoes_dadas`), even if the dialog repeats.

**E2E scenario.** New bot enters → receives the letter (or the message) → clicks 20355 and answers 0
("Vou já") → clicks 20354 and has 5× 27001 in the inventory → the test puts 10 Cães Selvagens next to it
(`/mob 101`) and the bot kills them → clicks 20354 → XP +1,000, Yang +1,000, state `sino_01` = done.
Variant: after the 5th kill the bot leaves and enters again; the counter is still at 5.

---

### M2 — Bem Equipado

| Field | Value |
|---|---|
| Id | `sino_02` |
| Level | minimum 2, recommended 3–5 |
| Prerequisites | M1 done |
| Teaches | buying in a shop, opening the inventory, wearing equipment |
| NPCs | 9003 Loja Geral, 9002 Vendedor de Armaduras |
| Repetition | once |

**Objective.** Buy supplies and leave the armor shop with the head protected.

**Steps.**

1. Click on the Loja Geral (9003). Since the NPC is also a shop, the choice between the shop and the
   quest appears (`InternalQuest`). On the quest: dialog A.
2. "Bought in the shop" event: buy at least 1× Poção Vermelha(P) (27001) in the shop of 9003.
3. Click on the Vendedor de Armaduras (9002): dialog B; receives the helmet of their class.
4. "Equipped" event: wear that helmet.
5. Click on 9002: dialog C and reward.

**Dialogs.**

A. Loja Geral, step 1:

```text
Vens da parte do Guarda? Ele manda-me toda
a gente que ainda cheira a estrada.
Compra-me pelo menos uma Poção Vermelha.
Abre a loja, clica na poção e confirma.
O teu Yang está no fundo do inventário (I).
```

B. Vendedor de Armaduras, step 3 (`{item}` is the name of the helmet in the client):

```text
Um elmo não faz um guerreiro, mas ajuda-o
a chegar a velho. Toma, é para ti:
{item}.
Abre o inventário com a tecla I e clica nele
com o botão direito para o pores.
Depois volta a falar comigo.
```

C. Vendedor de Armaduras, step 5:

```text
Assenta-te bem. Já pareces cá da aldeia.
A Idosa anda a perguntar por ti. Diz que
sabe coisas de combate que eu não sei.
```

If the player is not yet level 5, add: `Procura-a quando chegares ao nível 5.`

**Rewards (provisional).**

| When | XP | Yang | Items (by class) |
|---|---|---|---|
| Step 3 | — | — | Guerreiro 12200 Elmo Tradicional+0; Ninja 12340 Capuz em Pele+0; Sura 12480 Capacete Sangrento+0; Xamã 12620 Chapéu de Monge+0 (all level 0) |
| Step 5 | 1,800 (72 % of level 4) | 1,500 | — |

The `balance-designer` confirms that these four helmets are the ones for each class (the anti-flags of the
`item_proto`).

**Failure and repetition.** If the player sells or destroys the helmet before step 4, 9002 gives another one
once (flag `elmo_reposto`); the third time, it says to buy one and accepts any helmet of the class. Buying
the potion in another Loja Geral on the same map also counts.

**The server validates.** The buy event comes from the shop handler after the server debits the Yang
(not from the client's request); the equip event comes from `SetItemAsync` in the equipment window with the
vnum of the given helmet.

**E2E scenario.** Bot with M1 done and 1,000 Yang → clicks 9003, chooses the quest → opens the shop and
buys a 27001 → clicks 9002 and receives the class helmet → moves it to the helmet slot → clicks
9002 → XP +1,800, Yang +1,500. Variant: a bot without enough Yang cannot buy and step 2 does not
advance.

---

### M3 — Os Dois Caminhos

| Field | Value |
|---|---|
| Id | `sino_03` |
| Level | minimum 5, recommended 5–6 |
| Prerequisites | M2 done |
| Teaches | choosing the skill path, putting points, using skills |
| NPCs | 9006 Idosa |
| Repetition | once |

**Objective.** Choose a combat path and prove it on the Lobos.

**Steps.**

1. `levelup` event to 5 (or login with level ≥ 5): letter telling the player to talk to the Idosa.
2. Click on the Idosa (9006): dialog A. If the player has already chosen the path (with `/skillgroup`),
   the choice is skipped and it goes to dialog C.
3. Choice of the path (dialog B), with confirmation. Calls `PlayerSkills.SetSkillGroup`.
4. "Raised a skill" event: put at least 1 point in a skill.
5. Kill 15× Lobo (102). Counter "Lobos" 0/15.
6. Click on the Idosa: dialog D and reward.

The original chooses the path with teacher NPCs, one per path. Here it is the Idosa, in a single conversation,
and `/skillgroup` keeps working.

**Dialogs.**

A. Idosa, step 2:

```text
Então és tu que o Capitão anda a gabar.
Os lobos não têm medo de músculos.
Têm medo de quem sabe o que faz.
Cada arte tem dois caminhos. Escolhe um,
e escolhe bem: não há volta atrás.
```

B. Choice (the options depend on the class; the names have to match those of the client's skills
window, which the `client-engineer` confirms):

```text
Que caminho queres seguir?
> 1. {caminho 1}
> 2. {caminho 2}
> 3. Ainda não sei.
[NEXT]
O caminho {caminho}. Tens a certeza?
> 1. Tenho.
> 2. Deixa-me pensar.
```

| Class | Path 1 | Path 2 |
|---|---|---|
| Guerreiro | Corpo | Mente |
| Ninja | Lâmina | Arco |
| Sura | Arma Encantada | Magia Negra |
| Xamã | Dragão | Cura |

"Ainda não sei" and "Deixa-me pensar" close with `Pensa com calma. Eu não saio daqui.`

C. Idosa, after the choice:

```text
Abre a janela das habilidades com a tecla K
e põe um ponto na primeira que te agradar.
Depois vai à caça de Lobos e usa-a.
Quero ver que aprendeste alguma coisa.
```

D. Idosa, step 6:

```text
Vi-te da janela. Ainda bates como um
carroceiro, mas já não bates às cegas.
O Ferreiro quer falar contigo.
Coisa do sino, diz ele.
```

**Rewards (provisional).** XP 3,000 (70 % of level 5), 3,000 Yang, 5× 27004 Poção Azul(P).

**Failure and repetition.** The choice of path is not undone by this quest. Kills of Lobo only count
after step 4, so that the player tries the skill.

**The server validates.** Level ≥ 5 before calling `SetSkillGroup` (the method itself already refuses below
5); the choice option is in range; the "raised a skill" event comes from the server after
spending the point.

**E2E scenario.** Level 5 bot with M2 done → clicks 9006 → chooses 0 and confirms 0 → receives the
`ChangeSkillGroup` with group 1 → raises a skill → kills 15 Lobos (`/mob 102`) → clicks 9006
→ XP +3,000. Variant: a bot that already did `/skillgroup 2` does not see the choice.

---

### M4 — O Badalo Rachado

| Field | Value |
|---|---|
| Id | `sino_04` |
| Level | minimum 6, recommended 6–9 |
| Prerequisites | M3 done |
| Teaches | drops, picking up items, handing items to an NPC (dragging onto it) |
| NPCs | 20016 Ferreiro |
| Repetition | once |

**Objective.** Gather five Garras de Lobo so the Blacksmith can cast a new clapper.

**Steps.**

1. Click on the Ferreiro (20016): dialog A.
2. Quest drop (QM-05): 30028 Garra de Lobo drops from 103 Lobo Alfa and 104 Lobo Azul, with a 20 %
   probability, only for whoever has this step active and while they have not handed over the 5.
3. Handover (`ItemGive` on 20016): accepts 1 to 5 claws at a time. Counter "Garras de Lobo" 0/5.
4. With the 5 handed over: dialog C and reward.

**Dialogs.**

A. Ferreiro, step 1:

```text
O badalo do sino está aqui, partido ao meio.
Posso fundir outro, mas o bronze precisa
de garras de lobo na liga. É o costume:
o lobo foge do som da sua própria espécie.
Traz-me cinco Garras de Lobo.
Os Lobos Alfa e os Lobos Azuis têm-nas.
[NEXT]
Quando as tiveres, arrasta-as do inventário
para cima de mim. Não precisas de as trazer
todas de uma vez.
```

B. Ferreiro, partial handover: `Faltam {n}. Não te demores.`

C. Ferreiro, step 4:

```text
Chegam. Mas há outra coisa que me rói.
Enquanto aquela pedra estiver nos campos,
o metal sai baço e quebradiço.
Sinto-o no malho. Fala com o Capitão:
isto já não é trabalho para um só.
```

**Rewards (provisional).** XP 8,000 (47 % of level 8), 5,000 Yang and a level 5 weapon:

| Class | Item |
|---|---|
| Guerreiro, Sura | 20 Espada Longa+0 |
| Ninja (Lâmina) | 20 Espada Longa+0 |
| Ninja (Arco) | 2010 Arco Longo+0 |
| Xamã | 7010 Leque de Ferro+0 |

The `balance-designer` confirms that the ninja can use the Espada Longa (anti-flags) or swaps it for another.

**Failure and repetition.** If the player throws away or sells the claws, they drop again. Extra claws
stay in the inventory: the Blacksmith only accepts the ones that are missing and returns the rest of the stack. Outside this step
30028 does not drop from these monsters because of the quest.

**The server validates.** Range to the Blacksmith on handover; the count is that of the item in the server's
inventory (not the packet's); taking the claws and adding to the counter is a single operation (no dupes, as in
S1-14); the quest drop has an owner (the player who killed), like the other drops.

**E2E scenario.** Bot with M3 done → clicks 20016 → the test forces the drop to 100 % and puts 5 Lobos Alfa
next to it → the bot kills them and picks up 5× 30028 → drags 3 to the Blacksmith (counter 3/5) → drags a
stack of 4 (counter 5/5, 1 stays in the inventory) → receives the class weapon. Variant: two identical
handovers at the same instant only deduct once.

---

### M5 — A Pedra Caída

| Field | Value |
|---|---|
| Id | `sino_05` |
| Level | minimum 10, recommended 10–12 |
| Prerequisites | M4 done |
| Teaches | forming a group, destroying a Metin stone |
| NPCs | 20355 Capitão |
| Repetition | once |

**Objective.** Destroy with a group the Metin do Combate that fell in the fields.

**Steps.**

1. Click on the Capitão (20355): dialog A. If the player is level < 10, it says
   `Ainda és verde para isto. Volta no nível 10.` and does not advance.
2. "Joined a group" event (or is already in a group of 2 or more).
3. Kill 1× Metin do Combate (8002) with the group: counts for all group members on the same map within
   5,000 units of the stone when it is destroyed and who have this step active.
4. Click on the Capitão: dialog B and reward.

**Dialogs.**

A. Capitão, step 1:

```text
O Ferreiro tem razão. A pedra é uma Metin,
e uma Metin envenena tudo à volta dela.
Sozinho não lhe fazes mossa. Junta um grupo
de pelo menos duas pessoas e destruam-na.
Para convidar alguém, clica no jogador e
escolhe «Convidar» na janela do alvo.
```

B. Capitão, step 4:

```text
Ouvi-a rebentar daqui. A terra já respira.
Leva isto, que bem o ganhaste.
Quando fores mais forte, volta. Quero ver
do que és capaz frente a outra pessoa.
```

**Rewards (provisional).** XP 15,000 (35 % of level 11), 8,000 Yang and the level 9 armor of the
class: Guerreiro 11210 Armadura de Ferro+0, Ninja 11410 Quimono Marfim+0, Sura 11610 Armadura
Tempestade+0, Xamã 11810 Robe Turquesa+0.

**Failure and repetition.** Alone, the stone does not count. If the group breaks up before the stone falls, it does not
count for anyone. With few people online (closed beta), the `producer` may decide to accept 2 stones destroyed alone; it stays as a configuration option, turned off.

**The server validates.** The group has 2 or more members at the moment of destruction; the distance of each
member to the stone; each member only counts once.

**E2E scenario.** Two level 10 bots with M4 done → both click 20355 → bot A invites B and B
accepts → the test puts an 8002 next to them → both attack until it falls → both are on step 4 → both
click the Capitão and receive the armor. Variant: a third bot with M4 done, outside the group, that
also hits the stone, does not advance.

---

### M6 — A Prova do Capitão

| Field | Value |
|---|---|
| Id | `sino_06` |
| Level | minimum 12, recommended 12–16 |
| Prerequisites | M5 done |
| Teaches | duel with `/pvp`; hunting stronger monsters |
| NPCs | 20355 Capitão |
| Repetition | once |

**Objective.** Finish a duel against another player and clear the valley of the Lobos Cinza.

**Steps.**

1. Click on the Capitão: dialog A.
2. "End of duel" event (QM-04, from `PvpManager.Died`): a duel finished against another
   player of level ≥ 10, won or lost.
3. Kill 20× Lobo Cinza (106). Counter "Lobos Cinza" 0/20. Steps 2 and 3 are done in any
   order.
4. Click on the Capitão: dialog B and reward.

**Dialogs.**

A. Capitão, step 1:

```text
Os lobos atacam sempre da mesma maneira.
As pessoas não. Antes de tocares o sino,
quero ver-te num duelo a sério.
Escreve /pvp e o nome do outro no chat.
Ele aceita com /pvp e o teu nome.
Ganhar ou perder conta o mesmo: acaba-o.
[NEXT]
E já agora: os Lobos Cinza desceram ao vale.
Abate vinte. Um duelo não enche a barriga
a ninguém, e a ronda tem de se fazer.
```

B. Capitão, step 4:

```text
Não caíste, ou caíste e levantaste-te.
É o que eu queria ver.
Vai ao Ferreiro: o badalo novo
já deve estar a arrefecer.
```

**Rewards (provisional).** XP 30,000 (30 % of level 14), 12,000 Yang, 5× 70038 Capa de Bravura.

**Failure and repetition.** One duel counts per character. A duel that is cancelled or expires (the `PvpManager`
request lasts 10 minutes) does not count.

**The server validates.** The opponent is not a character of the same account (compare the account id) and
has level ≥ 10; the duel ended by the death of one of the two inside the duel, not by leaving; the quest only
gives the reward once, so arranging duels with a friend earns nothing.

**E2E scenario.** Two level 12 bots (different accounts), A with M5 done → A clicks 20355 → A
types `/pvp B`, B types `/pvp A` → the test lowers B's health and A finishes the duel → A has step 2
done; B, who does not have the quest, nothing → A kills 20 Lobos Cinza → clicks the Capitão → reward.
Variant: a duel between two characters of the same account does not count.

---

### M7 — O Sino Volta a Tocar

| Field | Value |
|---|---|
| Id | `sino_07` |
| Level | minimum 16, recommended 16–20 |
| Prerequisites | M6 done |
| Teaches | closing the story; server flag (counter per kingdom) |
| NPCs | 20016 Ferreiro, 20355 Capitão |
| Repetition | once |

**Objective.** Take the new clapper to the Capitão, drive off the Lobos Alfa Cinza and ring the bell again.

**Steps.**

1. Click on the Ferreiro (20016): dialog A. The clapper is not an item: it stays as a flag (`badalo_novo`).
2. Kill 15× Lobo Alfa Cinza (107). Counter "Lobos Alfa" 0/15.
3. Click on the Capitão: dialog B, the message to the map, dialog C and reward.
4. Server flag `sino_tocado_<kingdom>` plus 1 (QM-09). Opens the daily D1.

**Dialogs.**

A. Ferreiro, step 1:

```text
Aqui está. Ainda quente, cuidado com os dedos.
Leva-o ao Capitão, mas olha: os Lobos Alfa
Cinza juntaram-se à saída da aldeia.
Sentem que o sino vai voltar a tocar.
Abate quinze antes que cheguem às casas.
```

B. Capitão, step 3:

```text
É este. Pesa como deve pesar.
Afasta-te, que o sino é velho e o som é forte.
```

Message to all players on the map (notice, one line):
`O sino de {aldeia} voltou a tocar.` (`{aldeia}`: Yongan, Joan or Pyungmoo, as on the client's map.)

C. Capitão, after the bell:

```text
Ouviste? Os lobos também ouviram.
A aldeia fica a dever-te. Eu também.
Volta ao anoitecer, quando quiseres:
há sempre uma ronda para fazer.
```

**Rewards (provisional).** XP 70,000 (32 % of level 17), 25,000 Yang, 20× 27002 Poção
Vermelha(M), 10× 27005 Poção Azul(M).

**Failure and repetition.** Once per character. The message to the map goes out once per character; if
several finish in the same minute, the server merges them into one per minute, so as not to fill the chat.

**The server validates.** Range to the Capitão; the limit of one message per minute; the server flag
adds without races (on the tick).

**E2E scenario.** Level 16 bot with M6 done → clicks 20016 → kills 15 Lobos Alfa Cinza (`/mob 107`)
→ clicks 20355 → a second bot on the same map receives the message "O sino de … voltou a tocar." →
reward → the flag `sino_tocado_<kingdom>` went up 1 → D1 becomes available.

---

### D1 — Ronda ao Anoitecer

| Field | Value |
|---|---|
| Id | `sino_d1` |
| Level | minimum 10, recommended 10–20 |
| Prerequisites | M7 done |
| Teaches | daily quests |
| NPCs | 20355 Capitão |
| Repetition | daily; resets at 06:00 Lisbon time (03:00 in Brasília during Portugal's winter time) |

**Objective.** Kill 30 monsters of the player's level around the village, once a day.

**Steps.**

1. Click on the Capitão: dialog A. The monster is chosen by the level at the moment the player accepts:
   10–12 → 105 Lobo Alfa Azul; 13–15 → 106 Lobo Cinza; 16–20 → 107 Lobo Alfa Cinza. 109 Javali
   Selvagem Rubro counts as an alternative at 10–12.
2. Kill 30× of that monster. Counter "Monstros" 0/30.
3. Click on the Capitão: dialog B and reward. Saves the date of completion.

**Dialogs.**

A. Capitão, accept:

```text
A ronda de hoje: trinta {monstro}.
Quando voltares, há Yang e poções para ti.
> 1. Aceito.
> 2. Hoje não.
```

B. Capitão, finish: `Ronda feita. Amanhã há mais.`

C. Already done today: `Já fizeste a ronda de hoje. Volta amanhã.`

**Rewards (provisional).** 5 % of the XP missing for the next level at the current level, 2,000 Yang,
5× 27002 Poção Vermelha(M).

**Failure and repetition.** Accepting and not finishing: the counter is kept until it is finished, even on another day, and
only counts as the round of the day it finishes. Days do not accumulate.

**The server validates.** The reset time is the server's, in `Europe/Lisbon` (QM-08); the date of the last
completion is saved, not a counter the client could repeat.

**E2E scenario.** Bot with M7 done → accepts the round → kills 30 → receives the reward → clicks again
and receives "Já fizeste a ronda de hoje" → the test advances the `TimeProvider` to after 06:00 of the next
day → the round is available again.
