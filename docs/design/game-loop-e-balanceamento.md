# Game loop e balanceamento

Autor: `balance-designer`, 20 dez. 2026. Estado: estudo para decisão (ainda não é spec).

Base de comparação: o servidor original que acompanha o client Ulthar SF v2 (dados em
`quantum-core-x-recursos`, só para leitura), contra o `main` do nosso servidor a 20 dez. 2026.
Os números saem de `tools/analysis/balance_original.py`, que lê os dados originais a partir de
um caminho externo e só imprime agregados. Nenhuma tabela do original entra no repo (regra 9). As
fórmulas abaixo estão descritas por palavras.

```
python -I tools/analysis/balance_original.py --ulthar <recursos>/ulthar-sf-v2/extracted \
    --skilltable <client>/locale/common/skilltable.txt --kills-per-min 30 --aoe 5
```

## Resumo

1. **A curva de XP original é uma parede depois do 80.** Do 1 ao 99 são 19,6 mil milhões de XP, e
   65 % disso está entre o 90 e o 99. Com as taxas a ×1, o modelo dá cerca de **2 650 h de jogo
   dedicado até ao 99** (cerca de 4 500 h a jogar de forma casual). Há ainda um buraco de conteúdo
   entre o 70 e o 78. A partir do 99, cada nível custa cerca de 2,2 a 2,5 mil milhões e não há mobs
   acima do nível 100: o 120 do Ulthar é inalcançável (mais de 100 000 h).
2. **O nosso servidor ainda não tem economia.** Os monstros não dão ouro (`MinGold`/`MaxGold` estão
   no modelo mas não são usados). A venda a NPC paga 5,15 vezes mais do que no original e ignora a
   quantidade da pilha. `GetMobItemRate` devolve `100_000_000`, que transborda o `int` no cálculo
   dos drops. Antes de abrir um beta, isto tem de ser corrigido.
3. **Os dados de drops do original vêm vazios.** No pacote extraído, `common_drop_item`,
   `etc_drop_item` e `drop_item_group` têm 0 bytes. As pedras espirituais só saem dos metins do
   nível 25 ao 70 (60 % por metin), e livros e upp não têm fonte nos ficheiros. A tabela de drops
   tem de ser desenhada por nós, o que serve a regra 9 e a meta de ter conteúdo próprio.
4. **Em PvP, o original está mais equilibrado do que se diz, mas por acaso.** Ao nível 75, com G1
   e equipamento +7 igual, a média de tempo para matar fica entre 5 e 15 s e o DPS médio entre 690
   (xamã de cura) e 1 180 (guerreiro corporal). Os desequilíbrios a sério vêm das regras: as skills
   mágicas e de arco ignoram a defesa, a penetração soma a defesa da vítima ao dano, o crítico
   não tem teto nos golpes normais, e os bónus contra classes e a sash multiplicam tudo. No nosso
   combate há três divergências do original (ver a secção 4.3).
5. **Decisões aceites pelo dono (2026-12-20):** "Sim, aceito nível 99 e teto de 20% na sash".
   - **Nível máximo no lançamento: 99.**
   - **Sash: teto de absorção de 20 % no lançamento**, aplicado no servidor (regra 3, F2-04).

   - **Taxa de XP de lançamento: ×2,5 do 1 ao 69 e ×2 do 70 ao 98** ("Sim, aceito a taxa de XP",
     2026-12-20): ~163 h até ao 75 e ~1 300 h de jogo dedicado até ao 99. Fica no perfil de
     lançamento do `Game:Rates` (BAL-01); o default do código continua ×1.

   **Recomendação:** ouro e drops a ×1 até haver telemetria. Métricas de entrada e saída de yang e
   de itens por fonte desde o primeiro dia do beta.

Os itens propostos ao `producer` estão na secção 6 (BAL-01 a BAL-12).

---

## 1. Game loop

### 1.1 No original (Ulthar SF v2)

| Escala | O que o jogador faz | O que ganha | O que o faz voltar |
|---|---|---|---|
| **Sessão de 1 h** | Caça num mapa da sua faixa (grupos de 4 a 6 mobs com skills de área), parte metins, vende o lixo ao NPC, compra poções, sobe skills com livros | XP (1 a 10 milhões por hora entre o 30 e o 90 no modelo dedicado), 10 000 a 250 000 yang por hora, pedras espirituais, materiais | O próximo nível, a próxima pedra +4, um drop raro, o grupo da guilda |
| **Dia** | 2 a 4 sessões: caça, uma dungeon (Torre dos Demónios, grutas), biólogo, refinar uma peça, lojas privadas, um duelo ou guerra de guilda | Equipamento +7/+9, bónus trocados (encantar), um grau de skill (M → G), yang das vendas | Temporizadores (biólogo, dungeons), eventos (OX, hora feliz), a guilda |
| **Semanas** | Do 75 ao 90: grutas do Exílio; 90+: Cabo do Dragão e baía; sash, pedras do Dragão, guerra de reinos | Sash de grau 4, pedras do Dragão, títulos, ranking | O 99, o PvP (guerras de guilda, arena), a economia das lojas offline |

### 1.2 No nosso servidor hoje (`main`, 20 dez. 2026)

| Escala | O que o jogador faz | O que ganha | O que o faz voltar |
|---|---|---|---|
| **Sessão de 1 h** | Caça (golpes normais e skills de buff; as skills de ataque ainda não dão dano: `Damage` só aceita `NORMAL` e `NORMAL_RANGE`), apanha drops, vende ao NPC, compra poções | XP (sem teto por golpe nem partilha de party) e yang **só da venda a NPC** (os monstros não dão ouro) | O nível |
| **Dia** | Party, guilda, `/pvp` com aceitação | Nada que se acumule além do nível | Pouco: não há quests encadeadas (estado em #72), refinação, trocas, dungeons nem eventos |
| **Semanas** | Não existe | — | — |

O nosso loop é hoje uma passadeira de XP sem economia e sem objetivo depois do nível. A Fase 2 do
ROADMAP (trocas, refinação, quests, dungeons) e os sistemas do client (`sistemas-do-client.md`)
preenchem o meio. Este estudo dá os números para que esse preenchimento não infle a economia nem
encurte a progressão.

### 1.3 Diagrama

```mermaid
flowchart LR
  subgraph Sessao["Sessão (1 h)"]
    C[Caçar mobs e metins] --> D[XP + yang + drops]
    D --> V[Vender ao NPC / loja privada]
    V --> P[Comprar poções e pergaminhos]
    P --> C
  end
  subgraph Dia["Dia"]
    D --> R[Refinar / encantar equipamento]
    R --> DG[Dungeon / biólogo / evento]
    DG --> D
  end
  subgraph Semanas["Semanas"]
    R --> E[Equipamento final: +9, sash, pedras do Dragão]
    E --> PVP[PvP: duelos, guilda, reinos, arena]
    PVP -->|ranking, prestígio| E
    E -->|novo mapa de nível| C
  end
```

As caixas de "Dia" e de "Semanas" ainda não existem no nosso servidor. Cada sistema da Fase 2
acrescenta uma seta, e cada seta é uma fonte ou um sumidouro que a secção 3 tem de medir.

---

## 2. Progressão

### 2.1 Curva de XP do original

A tabela usada pelo locale inglês é a "comum" de 120 níveis. Os agregados por faixa (XP para
passar todos os níveis da faixa):

| Faixa | XP da faixa | XP acumulado | % do total até ao 99 |
|---|---:|---:|---:|
| 1–9 | 68 600 | 68 600 | 0,0 % |
| 10–19 | 1,48 M | 1,54 M | 0,0 % |
| 20–29 | 10,8 M | 12,3 M | 0,1 % |
| 30–39 | 39,9 M | 52,2 M | 0,2 % |
| 40–49 | 103 M | 155 M | 0,5 % |
| 50–59 | 224 M | 379 M | 1,1 % |
| 60–69 | 523 M | 902 M | 2,7 % |
| 70–79 | 1,47 mil M | 2,37 mil M | 7,5 % |
| 80–89 | 4,57 mil M | 6,94 mil M | 23,3 % |
| 90–98 | 12,65 mil M | **19,59 mil M** | 64,6 % |
| 99–104 | 13,25 mil M | 32,84 mil M | — |
| 105–109 | 11,84 mil M | 44,68 mil M | — |
| 110–114 | 12,15 mil M | 56,83 mil M | — |
| 115–119 | 12,39 mil M | 69,22 mil M | — |

O XP de cada morte segue estas regras do original (por palavras):
- XP do mob × percentagem pela diferença de nível. A tabela vai de 1 % (o mob está 15 ou mais
  níveis abaixo) a 180 % (15 ou mais acima); vale 100 % no mesmo nível e nos dois níveis
  imediatamente abaixo. Os chefes têm uma tabela própria, mais dura abaixo do nível do jogador.
- Multiplicadores de premium, de anel e de evento, e depois a taxa do servidor (100 % por omissão).
- **Teto por morte:** no máximo 1/10 do XP que falta para o próximo nível.
- Repartido pelos atacantes conforme o dano e pela party (tabela de distribuição por nível).
- Morrer tira uma percentagem do XP do nível (tabela por nível).
- Pontos de estado: 1 a cada quarto do nível, 3 por nível, **só até ao 90**.

### 2.2 Modelo de horas até ao 99

**Suposições** (todas são parâmetros do script):
- O jogador é um guerreiro de referência: ST = 6 + 2 por nível até 90, a melhor arma de duas mãos
  ou espada +5 disponível ao seu nível no `item_proto`, golpe normal com a fórmula original (secção
  4.1) contra a defesa de cada mob, a 1,5 golpes por segundo.
- As skills multiplicam o DPS dos golpes normais por 1,5. É o rácio que o modelo de PvP dá ao
  guerreiro corporal (1 176 / 817).
- O jogador caça em grupos de mobs com skills de área (fator AoE) e gasta 3 s por morte (andar,
  apanhar). As mortes por minuto têm um teto (o ritmo de spawn e de pull).
- Para cada nível, o modelo escolhe o mapa de campo ou a dungeon aberta com mais XP por hora, só
  entre os mapas cuja média de nível dos mobs não passa do nível do jogador + 8. Os spawns vêm dos
  ficheiros de regen do original, com os grupos resolvidos.
- Taxas a ×1, sem premium, sem anéis de XP, sem party e sem mortes.

Dois perfis:

| | Casual (teto de 10 mortes/min, AoE ×2) | Dedicado (teto de 30 mortes/min, AoE ×5) |
|---|---:|---:|
| Até ao 30 | 31 h | 18 h |
| Até ao 50 | 140 h | 89 h |
| Até ao 75 | 586 h | 374 h |
| Até ao 90 | 1 924 h | 1 162 h |
| **Até ao 99** | **4 490 h** | **2 646 h** |
| Até ao 105 | 10 225 h | 5 953 h |
| Até ao 120 | > 240 000 h | > 139 000 h |

Primeira versão deste estudo: 4 650 h e 8 577 h até ao 99. O script lia os tipos de regen trocados
(`g` e `r`); a revisão do PR #73 corrigiu isso. No original, `m` é um mob, `g`/`ga` um grupo de
`group.txt` (todos os membros) e `r` um grupo de grupos de `group_group.txt` (um grupo sorteado; o
original sorteia-o de forma uniforme e ignora o peso, `mob_manager.cpp` ~297, o que muda as contas em
cerca de 1,3 %). As linhas comentadas não contam. Nos níveis 1 e 2 nenhum mapa passa o filtro de nível; aí o
modelo usa o mapa com a média de nível mais baixa.

**Mapas que o modelo escolhe:** b1/a1 (mobs de nível ~12) até ao ~25; a3 no 30; vale de Seungryong no
40; caverna das aranhas 1 no 50; caverna das aranhas 2 (mobs de nível ~64) do 60 ao 77; grutas do
Exílio 1 (~85) do 78 ao 84 e grutas 2 (~90) do 85 ao 104; floresta da névoa e Monte Trovão a partir
do 105. **Há um buraco de conteúdo entre o 70 e o 78:** as aranhas 2 ficam abaixo do jogador e as
grutas 1 estão ainda 8 ou mais níveis acima. A faixa 71–80 leva 456 h, contra 110 h na 61–70. É o
sítio certo para uma dungeon ou um mapa novo de nível ~75 (a passar ao `quest-designer` e ao
`game-designer`). Do 99 para cima, os mobs ficam abaixo do jogador e a percentagem cai a cada
nível (92 % no 105, 50 % no 110, 1 % do 115 em diante).

### 2.3 Comparação com o "old-school" que queremos

O ROADMAP pede progressão clássica, mas o público alvo (lusófonos, comunidade pequena, a competir
com servidores privados que se vendem pela qualidade de vida) não vai dar 2 650 h ao 99. Proponho
estas metas para o jogador dedicado (~4 h por dia):

| Marco | Meta | Original ×1 (modelo) | Com a taxa decidida (secção 5.1) |
|---|---:|---:|---:|
| 30 (fim do tutorial e das primeiras quests) | 5–10 h | 18 h | ~7 h |
| 75 (PvP médio, grutas) | 150–200 h (~6 semanas) | 374 h | ~163 h |
| 90 (fim da maior parte do conteúdo) | 450–550 h (~4 meses) | 1 162 h | ~557 h |
| 99 (topo, **nível máximo decidido**) | 1 200–1 300 h (~10 meses) | 2 646 h | ~1 299 h |

No perfil casual, a proposta dá ~254 h até ao 75 e ~2 206 h até ao 99. Alternativas que o script
também calcula (`--exp-rates`): ×2 em tudo dá 187 h e 1 323 h; ×2,5 até ao 79 e ×2 a seguir dá
150 h e 1 256 h.

Continua old-school: o 99 é raro e o 90–99 é a fase mais longa, mas cabe num ano de jogo.

---

## 3. Economia

### 3.1 Fontes de yang

**Ouro dos monstros (original):** em cada morte há uma probabilidade de cair ouro, que depende do
rank do mob (20 % peão, 25 % cavaleiro, 30 % cavaleiro forte, 50 % chefe, 100 % rei/metin) × a
percentagem de diferença de nível (a mesma tabela do XP) × a taxa do servidor. A quantidade é
uniforme entre `GOLD_MIN` e `GOLD_MAX` do `mob_proto`. Há 1 % de hipótese de cair 10 montes com a
quantidade inteira cada (×10), e raros ×5/×10 (1/10 000 e 1/50 000). Os chefes partem o ouro em 25 a
35 montes.

**Ouro por hora** (modelo dedicado, ×1, só caça; os metins dão ainda 100 a 5 000 por pedra):

| Faixa | Yang/h (dedicado) | Yang/h (casual) |
|---|---:|---:|
| 1–10 | 25 000 | 15 000 |
| 11–20 | 20 000 | 11 000 |
| 21–30 | 48 000 | 29 000 |
| 31–40 | 72 000 | 48 000 |
| 41–50 | 93 000 | 58 000 |
| 51–60 | 141 000 | 83 000 |
| 61–70 | 160 000 | 102 000 |
| 71–80 | 135 000 | 84 000 |
| 81–90 | 215 000 | 123 000 |
| 91–99 | 180 000 | 104 000 |

Somado até ao 99, um jogador cria cerca de **450 milhões de yang** só com a caça (~190 M até ao 90),
nos dois perfis: o perfil muda as horas, mas não o ouro por morte. Com as taxas de XP propostas, o
jogador passa menos horas em cada nível e cria ~220 M até ao 99. O limite
do yang no client é `u32` (4,29 mil milhões): é por isso que o Ulthar tem o won (1 won = 100 M de
yang, F2-12).

**Venda a NPC (original):** o preço de compra do proto × a quantidade (ou a quantidade dividida pelo
preço, nos itens contados à unidade), **÷ 5**, menos **3 % de taxa**. Uma arma +0 do 61–90 rende
~112 000 yang.

### 3.2 Sumidouros

| Sumidouro | Original | Ordem de grandeza |
|---|---|---|
| Poções | Lojas de NPC (o preço está na tabela `shop` da BD, não extraída). No proto, a vermelha pequena/média/grande custa 32/96/160 e a azul 96/288/480 | 200 a 400 poções por hora a partir do 60: 30 000 a 60 000 yang/h, cerca de 1/3 do ouro da caça |
| Refinação +0 → +9 | Custos na `refine_proto` (BD, não extraída). Pergaminho da bênção a 5 000 no proto, pérolas a 12 000–24 000 | O maior sumidouro do meio do jogo; a medir quando tivermos os dados (BAL-08) |
| Sash | Combinação a 100 000 / 200 000 / 300 000 / 500 000 por tentativa, cobrada mesmo quando falha | **Primeira sash de grau 4: ~16 sashes de grau 1 e ~2,4 M de yang. Sash de 20 % (teto decidido): ~139 sashes de grau 1 e ~24 M de yang; a de 25 % custaria ~230 e ~40 M** (modelo de valor esperado com as taxas da spec) |
| Livros de skill | Livro genérico a 1 000 no proto; o custo real é o tempo (atraso de 18 a 30 h entre leituras) | Pequeno em yang |
| Lojas privadas / offline | Custo da loja (`shop_cost`) e taxa do won (3 %) | Pequeno; útil como taxa de transação |
| Reparação | Não existe no Metin2 (sem durabilidade) | — |
| Guilda | Investimento de XP e de yang da guilda | Médio, só no fim do jogo |

**Risco de inflação no original:** no meio do jogo a caça dá 140 000 a 215 000 yang por hora e as
poções levam ~1/3. Sem refinação cara nem sash, sobra mais de 100 000 yang por hora e por jogador
ativo. Com 200 jogadores ativos 3 h por dia, são ~60 M de yang novos por dia na economia. Nos
servidores privados, os sumidouros que seguram isto são a refinação (+7 → +9) e a sash. Se esses
sistemas entrarem tarde, os preços nas lojas privadas sobem em poucas semanas.

### 3.3 Drops de itens (pedras, livros e upp)

**Fórmula do original, por palavras:** em cada morte calcula-se um "delta" (a percentagem por
diferença de nível; tabela de chefe para chefes que não são metins), com raros +500 e +1000, × a
taxa de itens. Cada entrada de drop passa se `percentagem do ficheiro × 10 000 × delta / 100` for
maior ou igual a um número aleatório de 1 a 4 000 000. Com delta 100, **1 % no ficheiro dá 1/400 por
morte** (0,25 %). Os grupos "kill" dão um item a cada N mortes em média. As pedras espirituais dos
metins: `percentagem da pedra × delta × 400` contra os mesmos 4 000 000, isto é, a percentagem da
pedra é a probabilidade direta com delta 100.

**O que há nos dados do Ulthar v2:**

| Fonte | Conteúdo |
|---|---|
| `common_drop_item`, `etc_drop_item`, `drop_item_group` | **Vazios (0 bytes)** |
| `mob_drop_item` | Um grupo só (um chefe de evento) |
| Pedras espirituais dos metins | Metins do 25 ao 70: **60 % por metin**. A distribuição do grau sobe com o nível do metin: no nível 25, +0/+1/+2 a 30 % cada, +3 a 9 % e +4 a 1 %; no nível 70, 0 % de +0, 26 % de +1, 41 % de +2, 30 % de +3 e 3 % de +4. Os metins do 5 ao 20 e do 75 ao 105 não dão pedra |
| Livros de skill, pergaminhos da bênção, pérolas e materiais de refinação | **Sem fonte nos ficheiros** (talvez em quests ou na BD) |

A tabela de drops tem de ser desenhada por nós (BAL-09). Metas na secção 5.2.

### 3.4 O que o nosso servidor já implementa e o que falta

A revisão do PR #73 confirmou os sete bugs desta secção e da 4.3 (taxa de itens e transbordo,
`Delta` vazio, `ATTACK_BONUS`, taxa de acerto, crítico dos golpes, venda a NPC e ouro dos mobs). A
correção vai num PR à parte; os itens BAL-01 a BAL-06 ficam com o resto (configuração e decisões).

| Peça | Estado no `main` |
|---|---|
| Ouro dos monstros | **Não existe.** `MonsterData.MinGold`/`MaxGold` são carregados e nunca usados |
| Venda a NPC | `Shop.SellAsync` paga `proto.SellPrice` (a coluna do preço da loja) uma vez por pilha: **5,15 vezes o original** nos itens únicos (arma +0 do 61–90: 576 000 contra 112 000) e **quantidade ignorada** nas pilhas (200 poções valem uma) |
| Compra a NPC | `BuyPrice × count` ou o preço da loja: certo |
| Fórmula de drops | Igual ao original na estrutura (`DropProvider`), mas `PlayerEntity.GetMobItemRate()` devolve **100 000 000** sem premium (e 100 com premium, ao contrário). `delta × 100 000 000` transborda o `int`: com delta 100 dá ~14 M (passa sempre); com delta 85 dá um número negativo (nunca passa). As tabelas `Game:Drops:Delta` vêm vazias por omissão e nenhuma configuração do repo as define: `MinMax(0, x, -1)` dá −1 e cada morte de mob lança `ArgumentOutOfRangeException` em `CalculateDrops` |
| Pedras dos metins | Implementado como o original; `MetinStones`/`SpiritStones` vazios por omissão |
| Taxas do servidor (XP, ouro, itens) | Não existem (`// todo: implement server rates`) |
| Tabela de XP | `exp.csv` fora do repo; o nível máximo é o número de linhas |
| % de XP por diferença de nível | `ExperienceConstants` usa **a tabela dos chefes** para todos os mobs (do −5 ao −15 dá menos do que o original para mobs normais, por exemplo 30 % em vez de 50 % a −10) |
| Teto de XP por morte (1/10 do nível) | Não existe |
| Partilha de XP (dano, party) | Não existe: o último atacante leva tudo |
| Pontos de estado | 3 por nível **sem o teto do 90** |
| Refinação, sash, trocas, lojas privadas | Não existem (Fase 2, F2-04, F2-10) |

---

## 4. Combate e PvP

### 4.1 Fórmulas do original (por palavras)

**Ataque base (ATT_GRADE):** 2 × nível + bónus de stat da classe. O guerreiro e o sura somam 2 × ST,
o ninja (4 × ST + 2 × DX) / 3 e o xamã (4 × ST + 2 × IQ) / 3. Montado, o bónus de stat nunca fica
abaixo de 2 × ST e o ataque sobe com o nível do cavalo. Somam-se os bónus de ATT_GRADE (affects,
sash).

**Defesa (DEF_GRADE):** nível + HT / 1,25 + soma das armaduras (corpo, elmo, botas e escudo: valor
base + 2 × refinação) + bónus. **Defesa mágica:** nível + (3 × IQ + HT) / 3 + metade da armadura.

**Taxa de acerto (AR):** a do atacante é (mín(90, (4 × DX + 2 × nível) / 6) + 210) / 300, de 0,7 a
1,0. A da vítima é mín(90, (4 × DX + 2 × nível) / 6), usada como (2·E + 5) / (E + 95) × 0,3. **Bug do
original: o nível usado na parte da vítima é o do atacante.** AR = a do atacante menos a da vítima.

**Golpe normal:** dano da arma = aleatório entre o mín. e o máx. da arma, × 2. Ataque =
(ATT_GRADE + dano da arma − 2 × nível) × AR + 2 × nível + 2 × bónus de refinação da arma. Depois:
× (100 + ATT_BONUS + bónus mágico/corpo-a-corpo %) / 100, bónus de raça/elemento/classe (contra mobs
há uma cadeia de "senão", ver `sistemas-do-client.md` §1), resistência da vítima à classe do
atacante, e −DEF_GRADE × (100 + DEF_BONUS) / 100. Abaixo de 3 passa a um valor de 1 a 5.

**Skills:** a fórmula de cada skill usa `atk` (o golpe normal contra a vítima **sem** a defesa),
`mwep` (o ataque mágico da arma + a refinação), `ar`, os stats, `lv` e `k` = potência do nível da
skill / 100. Depois:
- **Corpo a corpo:** − resistência à arma, **− DEF_GRADE**.
- **Arco:** − resistência ao arco, **sem defesa**.
- **Magia:** bónus de raça/classe, − RESIST_MAGIC, **sem defesa**.
- Por fim × (100 + SKILL_DAMAGE_BONUS) % × (100 − SKILL_DEFEND_BONUS, máx. 99) %; nos golpes normais o
  par equivalente é NORMAL_HIT_DAMAGE / NORMAL_HIT_DEFEND.

**Crítico:** dano × 2. Nas **skills** a percentagem passa por um teto suave (abaixo de 10 fica a
metade; de 10 para cima, 5 + (x − 10) / 4: 50 dá 15 %). Nos **golpes normais** usa-se a percentagem
crua. Nos dois casos subtrai-se a resistência ao crítico da vítima.

**Penetração:** soma ao dano a defesa da vítima (DEF_GRADE × (100 + DEF_BONUS) / 100), ou seja, anula
a defesa. Teto suave igual ao do crítico nas skills e percentagem crua nos golpes normais;
subtraem-se a passiva de resistência e a resistência à penetração da vítima.

**Outros:** bloqueio (só golpes normais corpo a corpo) e esquiva (só golpes normais à distância) em
%; reflexo de corpo a corpo; Hosin (resistência a golpes normais); escudo de mana (1/3 do dano para
o SP); bónus de item shop limitados (+300 de ataque e −200 de dano no máximo).

**Elementos (F2-03):** só contra NPC. O bónus de elemento do jogador conta contra mobs `ATT_x`, e a
resistência do jogador vale 0,3 % por ponto contra mobs desse elemento. **Em PvP não entra nada.**
**Sash (F2-04):** dá uma percentagem (1 % a 25 %) do ataque ou da defesa e dos bónus do item
absorvido. **Entra em PvP por inteiro.**

### 4.2 Comparação das 8 builds

**Suposições:** os dois jogadores ao mesmo nível; a melhor arma +7 da classe e a melhor armadura de
corpo +7 do `item_proto` até esse nível; sem acessórios, sem bónus de itens, sem crítico nem
penetração. Os stats somam o que o nível dá (por exemplo, o guerreiro corporal a ST 90, DX 45,
HT 85). Buffs próprios só os de ataque e defesa planos (Aura da Espada, Corpo Forte, Lâmina
Encantada, Armadura Encantada, Proteção Sombria, Ataque+). Cada skill de ataque é usada sempre que
o cooldown deixa, com 1 s de lançamento; o resto do tempo são golpes normais (1,5 por segundo, 3
com adagas). Ficam de fora o controlo (atordoar, abrandar, veneno), o movimento e os buffs de
party. HP com o sorteio por nível na média (40).

**Nível 75, skills em G1 (k = 0,82):**

| Build | HP | DEF | ATT | DPS médio | Só golpes | Tempo médio até morrer |
|---|---:|---:|---:|---:|---:|---:|
| Guerreiro corporal | 6 960 | 275 | 670 | **1 176** | 817 | 7,5 s |
| Guerreiro mental | 7 560 | **507** | 330 | 887 | 381 | **11,5 s** |
| Ninja adaga | 5 810 | 251 | 316 | 993 | 749 | **6,5 s** |
| Ninja arqueiro | 6 810 | 271 | 283 | 1 021 | 685 | 7,8 s |
| Sura armas | 6 210 | 325 | 576 | 958 | 588 | 6,8 s |
| Sura magia negra | 7 210 | 328 | 200 | 853 | 253 | 7,9 s |
| Xamã dragão | 7 060 | 275 | 236 | 734 | 189 | 7,4 s |
| Xamã cura | 7 060 | 275 | 268 | **690** | 304 | 7,4 s |

Tempo para matar, em segundos (a linha ataca a coluna):

| | G. corp. | G. ment. | N. adaga | N. arco | S. armas | S. MN | X. dragão | X. cura |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| Guerreiro corporal | 5,7 | 8,1 | 5,0 | 6,0 | 5,1 | 5,9 | 5,6 | 5,6 |
| Guerreiro mental | 7,4 | 11,9 | 6,4 | 7,7 | 6,8 | 8,0 | 7,4 | 7,4 |
| Ninja adaga | 6,4 | 14,9 | 5,3 | 6,6 | 6,2 | 7,3 | 6,3 | 6,3 |
| Ninja arqueiro | 6,6 | 9,3 | 5,7 | 6,8 | 5,9 | 6,9 | 6,5 | 6,5 |
| Sura armas | 7,0 | 10,3 | 6,0 | 7,3 | 6,3 | 7,3 | 6,9 | 6,9 |
| Sura magia negra | 7,9 | 10,7 | 6,8 | 8,2 | 7,1 | 8,3 | 7,8 | 7,8 |
| Xamã dragão | 9,2 | 12,1 | 8,1 | 9,8 | 8,2 | 9,6 | 9,0 | 9,0 |
| Xamã cura | 9,6 | 14,9 | 8,4 | 10,2 | 8,7 | 10,1 | 9,4 | 9,4 |

**Nível 99, skills em P (k = 1,25):** o leque aperta. DPS de 1 124 (xamã de cura) a 1 608 (sura de
armas); tempo até morrer de 4,8 s (ninja de adaga) a 8,2 s (guerreiro mental).

**O que se lê:**
- Sem bónus de itens, as classes ficam a ±25 % do DPS médio. O xamã é suporte (os buffs de party
  não estão no modelo), e o guerreiro mental é o tanque (+55 % de tempo até morrer).
- Os magos (sura de magia negra, xamãs) quase não dependem dos golpes. Como as skills deles ignoram
  a defesa, **a armadura +9 não os trava**: só a resistência à magia e os bónus contra classes.
- O ninja de adaga contra o guerreiro mental (14,9 s) é a pior combinação: a defesa do Corpo Forte
  tira quase todo o dano dos golpes rápidos.
- O tempo para matar (5 a 15 s) já é curto. Com 30 % de bónus contra classe, 20 % de crítico nos
  golpes e uma sash de 19 %, cai para 2 a 6 s, e o PvP passa a ser de quem acerta primeiro.

### 4.3 Desequilíbrios conhecidos do original e divergências do nosso servidor

**No original (a não copiar sem decidir):**
1. As skills mágicas e de arco ignoram a defesa (no original, a subtração da defesa está comentada
   nesses dois casos). Os magos escalam com o IQ e a arma, e a defesa não os trava.
2. A taxa de acerto usa o nível do atacante na parte da vítima: o nível da vítima não conta.
3. Crítico e penetração sem teto nos golpes normais e com teto nas skills. Os itens com 20 % ou mais
   de crítico dão mais aos builds de golpes (ninja de adaga, guerreiro corporal).
4. A penetração soma a defesa da vítima: quanto mais tanque, mais a penetração dói. Num tanque
   com 500 de defesa, 20 % de penetração vale +100 de dano médio por golpe.
5. Bónus contra classe e resistência a classe empilham sem teto (contra humano, contra guerreiro,
   resistência a guerreiro). O PvP decide-se pelo equipamento.
6. Atordoamento e abrandamento sem rendimento decrescente: cadeias de controlo do sura de MN e do
   xamã de cura.
7. Sash e pedras do Dragão: a sash a 25 % dá um quarto de uma segunda arma com os bónus. É o maior
   salto de poder do fim do jogo.

**No nosso `main` (para alinhar ou decidir já):**
- **Crítico nos golpes normais com o teto das skills** (`Entity.Damage`): um jogador com 30 % de
  crítico tem 10 % em vez de 30 %. Como `Damage` só trata golpes normais, o teto nunca é o certo.
- **`ATTACK_BONUS` em divisão inteira:** `attack *= (int)((100 + bónus) / 100)` ignora qualquer bónus
  abaixo de 100 % (30 % de ataque não faz nada) e dobra o ataque quando chega aos 100 %.
- **Taxa de acerto com o nível da vítima:** está mais "certo" do que o original, mas não é igual.
  Proponho seguir o original e registar a decisão no teste (secção 5.3).
- Já no backlog: `ATTACK_GRADE` igual para todos os jobs (S1-39); `CalculateAttackBonus` vazio
  (F2-03); skills de ataque sem dano (`NotImplementedException` em `Damage`).

### 4.4 O que queremos para o "PvP exigente"

Metas mensuráveis (no simulador do script e, depois, nos testes de fidelidade):
- **Tempo para matar 1v1 com equipamento "de servidor" (+9, bónus médios, sash de 19 %): 6 a 12 s.**
  Nunca abaixo de 3 s, mesmo com o melhor equipamento: ninguém morre sem poder reagir.
- **DPS médio de cada build a ±15 % da média** com o mesmo equipamento, à parte o tanque (mental:
  −30 % de DPS, +40 % de tempo até morrer) e o suporte (xamãs: −20 % de DPS e buffs de party).
- **Nenhuma skill tira mais de 35 % do HP de uma vítima do mesmo nível** sem bónus de classe.
- Rendimento decrescente no controlo: o segundo atordoamento em 10 s dura metade, o terceiro
  falha.

Para lá chegar, quando os sistemas forem implementados:
- **Elementos (F2-03):** manter fora do PvP (como no original e como a spec propõe). Os elementos
  são progressão de PvE, e o PvP fica legível.
- **Sash (F2-04), decisão aceite pelo dono a 2026-12-20:** teto de absorção de 20 % no lançamento
  (sem as melhorias do grau 4 de 20 % a 25 %). O servidor aplica o teto na criação, na combinação e
  ao ler o socket da absorção (regra 3: um item com mais de 20 % vindo da BD ou de um bug fica a
  20 %). Uma sash de 25 % só se a telemetria mostrar que o fim do jogo precisa de mais um degrau.
  Os bónus absorvidos contam em PvP, mas o bónus contra classe absorvido é limitado ao mesmo teto
  dos itens (abaixo).
- **Bónus contra classe e contra humano:** teto somado de 30 % no ataque e de 30 % de resistência a
  cada classe. O teto aplica-se na leitura do ponto, como o `GetLimitPoint` do S2-05.
- **Crítico e penetração:** teto suave também nos golpes normais (o mesmo das skills). Este é o
  único ponto em que me afasto do original de propósito: corta o pico dos builds de golpes sem
  mexer nas skills.
- **Magia sem defesa:** manter (é o balanço de 15 anos do jogo), mas dar à defesa mágica um papel:
  −1 % de dano mágico por cada 10 de defesa mágica acima de 100, com teto de 30 %. Decisão do
  `game-designer`, ficha no BAL-06.

---

## 5. Recomendações

### 5.1 Taxas de XP, de ouro e de drop (número antigo → novo e porquê)

| Taxa | Original | Proposta | Razão |
|---|---|---|---|
| XP, níveis 1–69 | ×1 | **×2,5: decisão aceite pelo dono a 2026-12-20** ("Sim, aceito a taxa de XP") | 75 em ~163 h (meta 150–200 h); compensa o buraco de conteúdo do 70–78 |
| XP, níveis 70–98 | ×1 | **×2: decisão aceite pelo dono a 2026-12-20** | Põe o 99 em ~1 299 h de jogo dedicado (meta: menos de 1 300 h) |
| Nível máximo | 120 (Ulthar) | **99 no lançamento: decisão aceite pelo dono a 2026-12-20** ("Sim, aceito nível 99 e teto de 20% na sash"); 105 só com conteúdo novo | Não há mobs acima do 100; o 99–120 custa 50 mil milhões de XP e não tem onde ser ganho |
| Absorção da sash | até 25 % | **20 %: decisão aceite pelo dono a 2026-12-20**, aplicada no servidor | Corta o maior salto de poder do PvP (secção 4.4) e baixa o custo de ~40 M para ~24 M de yang |
| Teto de XP por morte | 1/10 do nível | **1/10 do nível** | Corta o "power leveling" em mobs muito acima, sem efeito na caça normal |
| Ouro dos mobs (probabilidade e quantidade) | ×1 | **×1** | Escassez old-school; só sobe com telemetria (inflação semanal < 3 %) |
| Venda a NPC | preço ÷ 5 − 3 % | **igual ao original** | É hoje a única fonte no nosso servidor, e a 5× infla antes de existirem sumidouros |
| Drops de itens | ×1 (sem dados) | **×1 sobre a tabela nova** (5.2) | A tabela nova já é desenhada para o ritmo pretendido |
| Pedras dos metins | 60 % do 25 ao 70 | **60 %, estendido aos metins do 75 ao 105** (grau +2 a +4) | Os metins de nível alto não dão nada no Ulthar; são o melhor sítio para pôr a fonte de pedras do fim do jogo |
| Penalização de XP ao morrer | tabela por nível | **igual, e 0 em PvP consentido** (`/pvp`, duelo, arena) | Ninguém deve recusar um duelo por medo de perder XP |

### 5.2 Metas de drop por hora (para a tabela nova, BAL-09)

Calculadas para o perfil dedicado (~700 a 1 000 mortes por hora até ao 60, ~600 do 60 ao 90). A
probabilidade por morte é a meta por hora a dividir pelas mortes por hora. Na nossa fórmula, com
delta 100, uma entrada de x % no ficheiro dá x/400 por morte.

| Item | Faixa | Meta | Por morte (normal) | Chefes / metins |
|---|---|---|---|---|
| Livro de skill (da classe) | 20–60 | 1 a cada 2 h | ~1/1 800 | 1/40 no chefe do mapa |
| Livro de skill | 60–90 | 1 a cada 1,5 h | ~1/1 000 | 1/25 |
| Pedra da alma (G → P) | 75+ | 1 a cada 25 h | ~1/17 500 | 1/200 no chefe de dungeon |
| Pergaminho da bênção | 30+ | 1 a cada 3 h | ~1/2 500 | 1/50 |
| Materiais de refinação (partes de mob) | por mapa | 4 a 6 por hora | ~1/180 | 3 por chefe |
| Pedras espirituais | metins 25–105 | 1 a cada ~6 metins | — | 60 % por metin (o grau sobe com o nível) |

Ao implementar cada sistema:
- **Refinação (Fase 2 item 2):** o custo em yang de +0 → +9 de uma arma do 75 deve somar ~8–12 h de
  ouro da caça da faixa (1,1 a 1,6 M a 135 000/h), mais os pergaminhos e os materiais acima. O
  +7 → +9 com falha que destrói é o sumidouro principal do meio do jogo.
- **Sash (F2-04):** manter os preços do original. A primeira sash de grau 4, de 12 % a 19 %, custa
  ~16 sashes de grau 1 e ~2,4 M de yang, cerca de 11 h de ouro da faixa 81–90. **Com o teto de 20 %
  decidido**, a sash no máximo custa ~139 sashes de grau 1 e ~24 M de yang (a de 25 % custaria ~230
  e ~40 M). A fonte das sashes de grau 1 (quest, drop de chefe ou NPC) tem de existir antes: sem ela
  o sistema não arranca.
- **Lojas privadas e offline (F2-10):** taxa de 3 % sobre as vendas, a destruir (não vai para
  ninguém). É o único sumidouro que cresce com a economia.
- **Trocas (Fase 2 item 1):** sem taxa, mas com registo (auditoria).
- **Won (F2-12):** só depois de a massa monetária por jogador ativo passar os 500 M (ver as métricas).

### 5.3 Combate: o que alinhar no código já

1. Crítico dos golpes normais com a percentagem crua, como o original (a penetração dos golpes já é
   crua no nosso código, `Entity.cs`; falta-lhe só a passiva de resistência à penetração). Depois, se o
   `game-designer` aceitar, o teto suave da secção 4.4 com um interruptor
   (`Game:Combat:SoftCapNormalHits`).
2. `ATTACK_BONUS` e `MAGIC_ATTACK_BONUS` em percentagem real (multiplicar e depois dividir).
3. A taxa de acerto da vítima com o nível do atacante, como o original, com teste e um comentário
   a explicar a escolha.
4. XP: a tabela dos mobs normais para os normais e a dos chefes para os chefes; o teto de 1/10.

### 5.4 Métricas de economia (telemetria, ligada ao S0-06)

No `Meter` "QuantumCore:Game", que já existe (`GameServer.Meter`) e que o LoadTest do S0-06 já lê:

| Métrica | Tipo | Etiquetas | Para quê |
|---|---|---|---|
| `YangCreated` | Counter (long) | `source` = mob, npc_sell, quest, event, gm | Entrada de yang |
| `YangDestroyed` | Counter (long) | `sink` = npc_buy, refine, sash, shop_tax, guild, death_drop | Saída de yang |
| `YangSupply` | ObservableGauge | — | Soma do yang dos jogadores online (e um snapshot diário de todos, da BD, fora do tick) |
| `ItemsCreated` / `ItemsDestroyed` | Counter | `category` = stone, book, upp, equip, potion, sash; `source` / `sink` | Itens por fonte e por sumidouro |
| `ExpGained` | Counter | `band` = 1-29, 30-59, 60-89, 90-99; `source` = mob, quest | XP por faixa |
| `LevelReached` | Histogram (h de jogo) | `level` em marcos (30, 50, 75, 90, 99) | Tempo real até cada marco, contra as metas da 2.3 |
| `Kills` | Counter | `map`, `rank` | Mortes por hora e por mapa (valida o modelo) |
| `PvpFightDuration` | Histogram (s) | `attacker_job`, `victim_job` | Tempo para matar real, contra as metas da 4.4 |

Regras: os contadores incrementam-se no tick (sem alocar: etiquetas de um conjunto fixo, como os
`TagList` pré-criados), e os nomes de jogador nunca entram nas etiquetas. Os alertas do
`devops-sre`: inflação semanal (`YangCreated − YangDestroyed`) / `YangSupply` > 5 %; uma fonte com
mais de 50 % do yang criado (sinal de exploit ou de bot); um jogador com mais de 1 % da massa
monetária num dia (auditoria).

---

## 6. Itens propostos para o `producer`

Ids provisórios (BAL-xx). O `producer` atribui os definitivos e a sprint.

| ID | Título | Dono | Est. | Critério de aceitação |
|---|---|---|---|---|
| BAL-01 | Taxas do servidor configuráveis (`Game:Rates`, em %, documentadas em `game.md`): XP **por faixa de nível** (lista de pares nível inicial → taxa, por exemplo `Exp: [{From: 1, Rate: 250}, {From: 70, Rate: 200}]`), `GoldDrop`, `GoldAmount` e `Item`. O default do código é 100 (×1) em tudo; o perfil de lançamento (`appsettings` do `Game`) leva a taxa de XP decidida a 2026-12-20 (×2,5 do 1 ao 69, ×2 do 70 ao 98). Junta-se a correção de `GetMobItemRate` (100 sem premium; contas em `long`, sem transbordo); tabelas `Game:Drops:Delta` com valores por omissão para não indexar −1 | gameplay-engineer | S | Testes: com delta 85 e 100 a probabilidade de drop é a da fórmula (sem transbordo); premium não reduz a taxa; sem `Delta` configurado a morte não lança; sem configuração o XP de uma morte é o do ×1; com o perfil de lançamento, uma morte no nível 69 dá ×2,5 e no 70 dá ×2 (o teto de 1/10 do nível aplica-se depois da taxa) |
| BAL-02 | Ouro dos monstros como o original: probabilidade por rank × diferença de nível × taxa, quantidade entre `GOLD_MIN` e `GOLD_MAX`, montes de chefe, 1 % de ×10; ouro sem dono, como já está no `AddGroundItem`. Depende do BAL-01 | gameplay-engineer | S | Testes por tabela (rank, diferença de nível) com aleatório fixo; 10 000 mortes de um peão do mesmo nível dão 20 % ± 1 % de drops de ouro e a média de quantidade certa; cenário E2E: matar mobs faz cair yang que se apanha |
| BAL-03 | Venda a NPC como o original: preço da loja × quantidade (ou quantidade ÷ preço nos itens contados à unidade), ÷ 5, − 3 % | gameplay-engineer | S | Testes: vender uma arma de preço 1 000 dá 194; vender uma pilha de 200 paga as 200; o caminho do S1-42 (falha da BD) continua verde |
| BAL-04 | XP como o original: tabela normal vs chefe, teto de 1/10 do nível, pontos de estado só até ao 90, penalização de XP ao morrer, 0 em PvP consentido | gameplay-engineer | S | Testes por tabela: −10 níveis dá 50 % num mob normal e 30 % num chefe; uma morte nunca dá mais de 1/10 do nível; no nível 91 não há pontos novos; morrer em `/pvp` não tira XP |
| BAL-05 | Repartição do XP por dano e pela party (bónus de party por número de membros e distribuição por nível), com o spec do `game-designer` | gameplay-engineer (com game-designer) | M | Spec no PR; testes: dois atacantes a 50/50 de dano levam metade cada; party de 3 do mesmo nível recebe o bónus do spec; quem não está perto (fora do campo de visão) não recebe; cenário E2E com 2 bots em party |
| BAL-06 | Combate alinhado com o original: crítico cru nos golpes normais (a penetração já é crua; junta-se a passiva de resistência à penetração), `ATTACK_BONUS` em percentagem real, taxa de acerto com o nível do atacante (decisão escrita); teto suave dos golpes e defesa mágica atrás de opções (`Game:Combat`), desligadas por omissão. Junto do S1-39 | gameplay-engineer (com game-designer) | M | Testes por tabela com valores calculados pela fórmula do original: 30 % de crítico dá 30 % nos golpes normais; +30 % de ataque sobe o dano 30 %; com as opções ligadas, o teto e a redução mágica dão os valores da secção 4.4 |
| BAL-07 | Telemetria da economia (tabela da secção 5.4) no `GameServer.Meter`, sem alocações no tick, e alertas de inflação e de concentração | devops-sre (com gameplay-engineer) | M | As métricas aparecem no Prometheus/Aspire; um benchmark do tick com as métricas não regride mais de 5 %; teste: comprar, vender e apanhar ouro mexe nos contadores certos; os alertas estão documentados |
| BAL-08 | Extrair os dados em falta do Ulthar v2 para a pasta de recursos (fora do repo): tabelas `shop`, `shop_item`, `refine_proto` e `skill_proto` do dump MySQL (parte 002) e os ficheiros de drop do servidor da VM, se lá estiverem cheios | persistence-engineer | S | Ficheiros em `quantum-core-x-recursos/ulthar-sf-v2/extracted/db/` com nota no `README` dos recursos; nada no repo; o script de análise passa a ler a `refine_proto` e a `shop` e o estudo é atualizado com os custos de refinação e das poções |
| BAL-09 | Tabela de drops própria (escrita por nós, não copiada): livros, pedra da alma, pergaminhos, materiais por mapa e pedras dos metins do 75 ao 105, com as metas da secção 5.2, nos formatos que o `DropProvider` lê. Depende do BAL-01 | balance-designer (com gameplay-engineer) | M | Os ficheiros carregam sem avisos; uma simulação de 100 000 mortes por faixa (script ou teste) fica a ±10 % das metas por hora; nenhuma linha copiada do original |
| BAL-10 | `exp.csv` do servidor para o lançamento: 99 níveis com a curva do original (os números são uma curva de jogo, mas ficam gerados por fórmula nossa que a aproxima a ±2 % por faixa) e as taxas da secção 5.1 por configuração. Nível máximo 99 e taxa de XP decididos pelo dono a 2026-12-20 (registar no ROADMAP) | balance-designer (com game-designer) | S | `exp.csv` com 99 linhas gerado por script em `tools/analysis/`; o total por faixa fica a ±2 % da tabela da secção 2.1; com as taxas, o modelo dá 75/90/99 dentro das metas da secção 2.3 |
| BAL-11 | Teto da sash no F2-04: absorção máxima de 20 % (decisão do dono, 2026-12-20) aplicada **no servidor** (regra 3): na criação do grau 4, na combinação (sem melhorias acima de 20 %) e ao carregar o item (um socket com mais de 20 % passa a 20 %, com aviso no log). O valor fica em configuração (`Game:Sash:MaxAbsorption`, 20 por omissão). Entra no critério do F2-04 | gameplay-engineer (com game-designer) | S | Testes: o grau 4 criado nunca passa de 20 %; combinar uma sash de 20 % é recusado sem cobrar yang; um item com 25 % na BD carrega a 20 %; o client recebe o valor com teto; cenário E2E da sash com a combinação a parar nos 20 % |
| BAL-12 | Buraco de conteúdo do 70–78 (secção 2.2): as aranhas 2 (mobs de nível ~64) ficam abaixo do jogador e as grutas do Exílio 1 (~85) ainda 8 ou mais níveis acima; a faixa 71–80 leva 456 h contra 110 h na 61–70. Um mapa ou uma dungeon à volta do nível 75 (mobs de 72 a 78), com spec do `game-designer` e missões do `quest-designer` | game-designer (com quest-designer e balance-designer) | M | Spec com mapa ou dungeon, mobs e níveis; com os spawns propostos, o modelo do script dá à faixa 71–80 no máximo 1,5 vezes as horas da faixa 61–70 (hoje 4,1 vezes) |

**Notas para o `game-designer`** (decisões de 2026-12-20, palavras do dono: "Sim, aceito nível 99
e teto de 20% na sash"):
- Nível máximo 99 no lançamento: o conteúdo e as quests até ao 99 bastam; o buraco do 70–78 (secção
  2.2) pede um mapa ou uma dungeon de nível ~75.
- Sash: a spec do F2-04 (`sistemas-do-client.md`, §2) tem de passar a dizer que a absorção máxima é
  20 % e que o servidor aplica o teto (não o client), como no BAL-11. A tabela da combinação no grau 4
  passa a "aleatório entre atual + 1 e mín(atual + 5, 20)".
- Taxa de XP de lançamento aceite pelo dono a 2026-12-20 ("Sim, aceito a taxa de XP"): ×2,5 do 1 ao
  69 e ×2 do 70 ao 98, no perfil de lançamento do `Game:Rates` (BAL-01).
- O buraco de conteúdo do 70–78 está no BAL-12 (mapa ou dungeon à volta do nível 75).

### Dependências e ordem

```
BAL-01 ─┬─ BAL-02 ─┐
        ├─ BAL-03 ─┼─ BAL-07 (medir) ─ beta
        └─ BAL-09 ─┘
BAL-04 ─ BAL-05
BAL-06 (com S1-39) ─ F2-03 elementos ─ F2-04 sash (com BAL-11)
BAL-08 ─ atualização deste estudo (refinação, lojas)
BAL-10 (antes do beta fechado)
BAL-12 (mapa ou dungeon do ~75, antes do beta aberto)
```

## Anexo: limites deste estudo

- O modelo de caça é de um só jogador de referência (guerreiro) e escolhe sempre o melhor mapa.
  Na prática, as parties caçam mais depressa e os jogadores casuais mais devagar: os dois perfis
  dão o intervalo. A métrica `LevelReached` (5.4) substitui o modelo assim que houver jogadores.
- O modelo de PvP não tem bónus de itens, crítico, controlo, movimento nem buffs de party. Serve
  para comparar regras e classes entre si, não para prever duelos reais.
- Custos de refinação e preços das lojas de NPC: por extrair (BAL-08).
- As fórmulas das skills vêm da tabela de skills do client (só leitura, avaliadas por um avaliador
  com lista branca no script). O `skill_proto` do servidor pode ter cooldowns diferentes (ver a nota
  do Berserk em `docs/qa/validacao-ulthar-v2.md`).
