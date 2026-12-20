# Tabelas de bónus aleatórios dos itens (bónus 1–5 e 6–7)

Dono: `game-designer` (com o `gameplay-engineer`). Data: 20 dez. 2026. Fase 2: adicionar e trocar bónus.

Não temos o `item_attr` nem o `item_attr_rare` do servidor original: no original vêm de tabelas da
BD e não temos dump. Estas tabelas são **design nosso**. Os valores ficam próximos do clássico e
foram tirados de fontes públicas (abaixo) e da análise de `game-loop-e-balanceamento.md`. Não
copiámos nenhum ficheiro nem dump.

**Ficheiros de dados** (no formato que o `ItemAttributeTables` já lê, F2-17):

- `docs/design/dados/item_attr.txt`: bónus 1 a 5, com 45 linhas.
- `docs/design/dados/item_attr_rare.txt`: bónus 6 e 7, com 21 linhas.

Para usar, copia os dois ficheiros para a pasta de dados do servidor (`item_attr.txt` e
`item_attr_rare.txt`).

Cada linha tem estas colunas:

- `apply`: o nome do `EApplyType`.
- `peso`: a probabilidade relativa do bónus.
- `lv1`–`lv5`: o valor em cada nível.
- O nível máximo em cada tipo de item, por esta ordem: `weapon body wrist foots neck head shield
  ear`. 0 quer dizer que o bónus nunca sai nesse tipo.

## Como as tabelas são usadas (regras que já estão no servidor)

Os pontos seguintes descrevem o código atual (`ItemBonuses`). Não são decisões novas.

- **Adicionar (bónus 1–5):**
  - A probabilidade de sucesso depende de quantos bónus o item já tem: 100/80/60/50/30 %.
  - O nível sai com 40/50/10/0/0 % para os níveis 1 a 5.
  - O bónus é sorteado por peso entre os que podem sair nesse tipo de item. Nunca sai um que o
    item já tenha, incluindo os do proto.
  - O nível sorteado fica limitado ao máximo da coluna desse tipo de item.
- **Trocar (bónus 1–5):** todos os bónus saem de novo. O nível sai com 0/10/40/35/15 %, ou com
  0/10/50/39/1 % com o item 76014.
- **Raros (bónus 6–7):**
  - O sorteio é uniforme. O peso é ignorado, por isso está a 1.
  - O bónus sai sempre ao nível máximo do tipo de item, por isso a coluna do tipo de item escolhe
    o valor. Exemplo: Máx. HP raro dá 500 na armadura e 200 nas outras peças.

## Bónus 1–5

Legenda das colunas de tipo de item: Arma, Arm. (armadura), Pulso (bracelete), Sap. (sapatos),
Col. (colar), Cap. (capacete), Esc. (escudo), Brinc. (brincos). 5 quer dizer que o bónus sai até
ao nível 5 nesse tipo de item e — que não sai.

| Bónus (`EApplyType`) | Peso | Nív. 1–5 | Onde sai |
|---|---|---|---|
| Forte contra animais, orcs, místicos, mortos-vivos e demónios (`ATTACK_BONUS_ANIMAL`/`ORC`/`MILGYO`/`UNDEAD`/`DEVIL`) | 10 cada | 2/4/6/10/20 % | Arma, Pulso, Cap., Esc., Brinc. |
| Forte contra semi-humanos (`ATTACK_BONUS_HUMAN`) | 4 | 1/2/3/5/6 % | Arma, Pulso, Cap., Esc., Brinc. |
| Valor de ataque (`ATT_GRADE_BONUS`) | 6 | 5/10/15/30/50 | Arm. |
| Velocidade de magia (`CAST_SPEED`) | 6 | 2/4/6/10/20 % | Arma, Arm. |
| Velocidade de ataque (`ATTACK_SPEED`) | 4 | 1/2/3/5/8 % | Sap., Cap. |
| Velocidade de movimento (`MOV_SPEED`) | 6 | 2/4/6/10/20 % | Brinc. |
| Golpe crítico (`CRITICAL_PCT`) | 3 | 1/2/3/5/10 % | Arma, Sap., Col. |
| Golpe perfurante (`PENETRATE_PCT`) | 3 | 1/2/3/5/10 % | Arma, Pulso |
| Envenenar, atordoar e abrandar (`POISON_PCT`, `STUN_PCT`, `SLOW_PCT`) | 8, 6, 6 | 1/2/3/5/8 % | Veneno: Arma, Cap. Atordoar: Arma, Sap., Col. Abrandar: Arma, Sap. |
| Resistência ao veneno (`POISON_REDUCE`) | 8 | 1/2/3/4/5 % | Brinc. |
| Defesa contra atordoar e abrandar (`IMMUNE_STUN`, `IMMUNE_SLOW`) | 3 cada | 1 (nível 1) | Esc. |
| FOR, DES, INT e VIT (`STR`, `DEX`, `INT`, `CON`) | 8 cada | 2/4/6/8/12 | Arma, Esc. |
| Máx. HP (`MAX_HP`) | 5 | 500/1000/1500/2000 (máx. nível 4) | Arm., Pulso, Sap., Col. |
| Máx. SP (`MAX_SP`) | 8 | 10/20/30/50/80 | Arm., Pulso, Sap., Col. |
| Regeneração de HP e de SP (`HP_REGEN`, `SP_REGEN`) | 8 cada | 4/8/12/20/30 % | Col., Cap. |
| Dano absorvido em HP (`STEAL_HP`) | 4 | 1/2/3/5/10 % | Arm., Pulso |
| Dano absorvido em SP (`STEAL_SP`) | 6 | 1/2/3/5/10 % | Arm., Col., Cap. |
| Roubar SP (`MANA_BURN_PCT`) | 6 | 1/2/3/5/10 % | Pulso, Brinc. |
| Defesa contra espada, duas mãos, adaga, sino, leque e flecha (`RESIST_SWORD`/`TWO_HAND`/`DAGGER`/`BELL`/`FAN`/`BOW`) | 8 cada | 2/4/6/10/15 % | Arm., Sap., Col., Brinc. |
| Resistência ao fogo, ao relâmpago e ao vento (`RESIST_FIRE`/`ELEC`/`WIND`) | 8 cada | 2/4/6/10/15 % | Arm., Pulso, Cap. |
| Resistência à magia (`RESIST_MAGIC`) | 4 | 2/4/6/10/15 % | Arm., Pulso, Cap. |
| Evitar flechas (`DODGE`) | 6 | 2/4/6/10/15 % | Sap., Cap. |
| Bloquear golpes (`BLOCK`) | 5 | 2/4/6/10/15 % | Esc. |
| Refletir golpes corpo a corpo (`REFLECT_MELEE`) | 5 | 1/2/3/6/10 % | Arm., Esc. |
| Bónus de EXP e yang a dobrar (`EXP_DOUBLE_BONUS`, `GOLD_DOUBLE_BONUS`) | 6 cada | 2/4/6/8/20 % | Sap., Col., Esc. |
| Itens a dobrar (`ITEM_DROP_BONUS`) | 6 | 2/4/6/8/20 % | Pulso, Brinc. |

## Bónus 6–7 (raros)

A coluna "Valor por tipo de item" dá o valor que o bónus tem em cada peça, porque o raro sai sempre
ao nível máximo dessa peça.

| Bónus | Nív. 1–5 | Valor por tipo de item |
|---|---|---|
| Valor de ataque (`ATT_GRADE_BONUS`) | 5/10/20/35/50 | 50 na arma, 20 nas outras peças |
| Máx. HP (`MAX_HP`) | 50/100/200/350/500 | 500 na armadura, 200 nas outras peças |
| Máx. SP (`MAX_SP`) | 5/10/20/40/80 | 80 no colar, 20 nas outras peças |
| Envenenar e resistência ao veneno (`POISON_PCT`, `POISON_REDUCE`) | 1/2/3/4/5 % | 5 % em todas as peças |
| Dano absorvido em SP (`STEAL_SP`) | 1/1/2/2/3 % | 3 % em todas as peças |
| Dano absorvido em HP (`STEAL_HP`) | 1/1/2/2/3 % | 3 %, só nos sapatos |
| Forte contra monstros (`ATTACK_BONUS_MONSTER`) | 2/4/6/8/10 % | 10 %, só na arma |
| Forte contra pedras metin (`ATTACK_BONUS_STONE`) | 3/4/5/6/8 % | 8 %, na arma e no colar |
| Forte contra chefes (`ATTACK_BONUS_BOSS`) | 1/2/3/4/5 % | 5 %, só no colar |
| Força do relâmpago, fogo, gelo, vento, terra e trevas (`ATTACK_BONUS_ELEC`…`DARK`) | 2/4/6/8/10 % | 10 %, só na arma |
| Resistência à magia, ao gelo, à terra e às trevas (`RESIST_MAGIC`, `RESIST_ICE`/`EARTH`/`DARK`) | 1/2/3/5/8 % | 8 %, só na armadura |
| Resistência a quedas (`IMMUNE_FALL`) | 1 | Só na armadura |

## Decisões de balanceamento

1. **Nível máximo 99 e teto de 20 % na sash (decisões do dono, 2026-12-20).**
   - Os níveis das tabelas são níveis de bónus, não de personagem, por isso o teto de 99 não mexe
     nos valores.
   - A sash absorve no máximo 20 % dos bónus da arma ou da armadura. Exemplos: 10 % de crítico
     passam a 2 % e 2000 de HP passam a 400. Nenhum bónus absorvido chega a metade do nível 5 de
     uma peça.
2. **Crítico e perfurante raros no sorteio (peso 3).**
   - Somados, os itens chegam a 30 % de crítico (arma, colar e sapatos ao nível 5) e a 20 % de
     perfurante.
   - O nível 5 é raro: 1 % na troca com o 76014 e 15 % na troca normal. Um conjunto de 30 % de
     crítico custa muito.
   - O teto suave dos golpes normais (BAL-06, secção 4.4) segura o pico.
3. **Bónus contra semi-humanos a 6 % no máximo por peça e com peso baixo (4).**
   - Somado nas cinco peças onde pode sair, dá no máximo 30 %. Não há nenhum raro contra humanos.
   - O teto somado de 30 % contra classe e humano (secção 4.4) **ainda não existe no código**: o
     `CalculateAttackBonus` não limita nenhum ponto. Até lá, quem segura o total é a tabela.
   - Trabalho futuro (BAL-15 no backlog): aplicar o teto de 30 % na leitura do ponto e depois
     subir o máximo para o clássico (1/2/3/5/10 %).
4. **Sem bónus contra classe (`ATTACK_BONUS_WARRIOR`…) nem resistências a classe nos 1–5 e nos
   raros.**
   - No clássico vinham de itens específicos e não do sorteio.
   - Pô-los no sorteio decidiria o PvP pelo equipamento (secção 4.3, ponto 5).
5. **Elementos.**
   - A força contra elementos e as resistências ao gelo, à terra e às trevas só saem nos raros.
   - As resistências ao fogo, ao relâmpago e ao vento estão nos bónus 1–5, como no clássico.
   - Tudo isto só conta contra monstros (F2-03), não em PvP.
   - Na arma, os seis elementos são 6 dos 14 raros possíveis. É de propósito: a arma é a peça de PvE.
6. **Raros contidos.** Fora da peça principal de cada raro, o valor fica em cerca de metade ou
   menos do nível 5 dos bónus 1–5, para não competir com a troca de bónus nem com a sash. As
   exceções são de propósito:
   - 50 de ataque na arma, que não tem esse bónus nos 1–5;
   - 500 de HP na armadura;
   - 80 de SP no colar.
7. **Ficaram de fora** os bónus que não existem no nosso `EApplyType`:
   - garra (lycan) e sangramento;
   - "resistência a semi-humanos";
   - "bloquear perfurante";
   - "bónus 1–5 +";
   - bónus de skills específicas.

   Os valores "em % do total" dos raros recentes passaram a valores fixos.

## Fontes

- Wiki oficial do Metin2 (Gameforge), página "Bonuses", consultada a 20 dez. 2026:
  <https://en-wiki.metin2.gameforge.com/index.php/Bonuses>. Daí vêm os valores por nível, os tipos de
  item de cada bónus 1–5 e os intervalos dos bónus 6/7. A wiki descreve o servidor oficial atual. Os
  bónus recentes (garra, sangramento, zodíaco, etc.) ficaram de fora.
- Valores que mudámos em relação à wiki:
  - `BLOCK` de nível 4 e 5: a wiki dá 6 % e 8 %; nós usamos 10 % e 15 %, porque a própria wiki
    lista 15 % na sequência.
  - `MAX_HP`: a wiki não dá o nível 5, por isso o nível máximo fica 4.
  - `ATTACK_BONUS_HUMAN` de nível 5: a wiki dá 10 %; nós usamos 6 % até haver o teto de 30 % (decisão 3).
- Os pesos e os valores dos raros por tipo de item são nossos. Vêm da análise de
  `docs/design/game-loop-e-balanceamento.md` (secções 4.3 e 4.4) e das probabilidades de
  adicionar e trocar que já estão no código.
