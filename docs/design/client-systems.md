# Sistemas do client Ulthar SF v2 que o servidor ainda não tem

Dono: `game-designer` (com o `producer` para a ordem e o backlog). Data: 20 dez. 2026.

O client que usamos (Ulthar SF v2) foi compilado com sistemas que vieram depois do Metin2 clássico:
elementos, sash, fatos, pedras do Dragão, lojas offline, won, etc. O nosso servidor implementa
quase nenhum. Este documento diz, sistema a sistema, o que o jogador vê, o que o client já faz e
espera do servidor (pacotes), as regras do servidor original, o que já temos, os riscos e o esforço.

**Fontes.** O source do client, o servidor C++ original deste client e os dados do servidor estão
fora do repo, só para leitura (`quantum-core-x-recursos/ulthar-sf-v2/extracted/`). Pela regra 9 do
`CLAUDE.md`, aqui só há descrições por palavras, tabelas de campos e fórmulas escritas por nós.
Nenhum código, trecho ou asset foi copiado.

**Convenções dos pacotes.** Estruturas compactadas a 1 byte (sem padding), little-endian. Os tamanhos
incluem o header. Os pacotes do client para o servidor (CG) levam mais 1 byte de sequência no fim,
salvo onde se diz o contrário. `TItemPos` são 3 bytes: janela (u8) e célula (u16). Yang em 4 bytes
(`FULL_YANG` está desligado nos dois lados). Os headers novos citados aqui (0x3A, 0x3C, 0xCD, 0xD1,
0xD3, 0xD7, 0xD8, 0xD9, 0xDA) estão livres no nosso `Libraries/QuantumCore.Protocol/Packets/Game`.

**Dados.** `item_proto`, `mob_proto`, `item_attr`, `dragon_soul_table.txt`, `blend.txt` e as quests
vêm do servidor do utilizador, não do repo. Quando se citam vnums, são os do Ulthar SF v2, como
exemplo do que os dados do utilizador têm de ter.

## Resumo

| # | Sistema | Prioridade | Esforço | Dono | Dependências |
|---|---|---|---|---|---|
| 0 | Base: sockets e bónus nos itens, motor de bónus do equipamento | P0 (bloqueia 1–8) | L | persistence-engineer + gameplay-engineer | — |
| 1 | Bónus de elementos (ataque e resistência) aplicados ao dano | P1 | M | gameplay-engineer | 0; S1-39 (fórmula de dano) |
| 2 | Sash (faixa): absorção, combinação, limpeza | P1 | L | gameplay-engineer | 0; slots de fato (3) |
| 3 | Fatos, fato de arma, fato de montada | P2 | M + M | gameplay-engineer | 0 |
| 4 | Pedras do Dragão, incluindo o grau Mítico | P2 | L + M | gameplay-engineer | 0; janela 5 |
| 5 | Lojas offline e pesquisa de lojas | P3 | L + M | gameplay-engineer | Fase 2 item 1 (lojas privadas); 11 (gift) |
| 6 | Won (cheque) | P3 | M | gameplay-engineer | trocas (Fase 2 item 1) |
| 7 | Sistema de energia | P4 | M | gameplay-engineer | 0 |
| 8 | Pet antigo | P4 | M | gameplay-engineer | 0; quests |
| 9 | Info do alvo (drops) e HP do alvo | vitória rápida | S | gameplay-engineer | — |
| 10 | Brilho (shining) | só client | S (verificação) | client-engineer | 3 (parts certos) |
| 11 | Gift system (caixa de itens) | com o 5 | M | persistence-engineer | — |

Itens no `docs/plan/BACKLOG.md` (Fase 2): #0 → F2-01 e F2-02; #1 → F2-03; #2 → F2-04; #3 → F2-05 e
F2-06; #4 → F2-07 e F2-08; #5 → F2-10 e F2-11; #6 → F2-12; #7 → F2-13; #8 → F2-14; #9 → F2-15;
#10 → F2-16; #11 → F2-09. Os achados de passagem são o S2-16 e o S2-17.

### A ordem pedida e o que mudo

Mantenho a ordem pedida para os sistemas, com três ajustes:

1. **Ponho primeiro uma base comum (#0).** Hoje o `ItemInstance` não tem sockets nem bónus
   (atributos), e os applies do `item_proto` não entram nos pontos do jogador: o `GetPoint` só soma
   affects. Sem isto, um bónus de elemento numa arma ou numa pedra não faz nada, a sash não tem o que
   absorver e os fatos não dão bónus. Fazer os elementos sem a base seria trabalho deitado fora.
2. **A info do alvo (#9) é uma vitória rápida** e não depende de nada: o HP do alvo já está feito,
   falta só a lista de drops. Pode entrar em qualquer sprint, em paralelo.
3. **O gift (#11) anda com as lojas offline (#5).** No original, o yang das vendas e os itens das
   lojas fechadas vão para o gift. Sem ele, as lojas offline não têm onde pôr o dinheiro.

Um aviso para o raciocínio de PvP: **no servidor original os elementos só contam contra monstros**
(ataque do jogador contra mob com o elemento, resistência do jogador contra mob que ataca com o
elemento). Em PvP não entram. Continuam em primeiro porque são baratos depois da base, as pedras do
Dragão e muitos itens trazem-nos, e o client já os mostra nos tooltips: um bónus visível que não faz
nada é o pior dos mundos.

## 0. Base: sockets, bónus e motor de bónus do equipamento

**O que falta.** `ItemInstance` (`CorePluginAPI/Core/Models/ItemInstance.cs`) só tem id, dono,
vnum, janela, posição e quantidade. O `SetItem` (GC 0x15) já tem espaço para 3 sockets e 7 bónus,
mas vão a zero. O `PlayerEntity.GetPoint` resolve os pontos de combate pelo dicionário
`_pointToApply`, que só soma affects (`GetAffectBonus`); do equipamento só se usam a velocidade de
movimento, a de ataque e o dano da arma.

**O que é preciso.**
- Sockets (3 × i32) e bónus (7 × {tipo u8, valor i16}) no `ItemInstance`, com migração, e enviados
  no `SetItem` e no `ShopItem`.
- Um motor que recalcule os pontos do jogador a partir do estado (applies do proto e bónus de cada
  item equipado, affects), sempre por recálculo completo e nunca por somas e subtrações. O original
  soma e subtrai e tem bugs por isso (energia em dobro, ver #7; pet, ver #8).
- Carregar o `item_attr` (e `item_attr_rare`) do utilizador para gerar bónus aleatórios em drops e
  itens de troca de bónus (a Fase 2 item 2 também precisa disto).

**Riscos.** O client nunca manda bónus nem sockets: tudo vem do servidor. A migração não pode perder
itens (backup e teste de ida e volta).

**Estimativa:** L. **Dono:** `persistence-engineer` (modelo e migração) e `gameplay-engineer` (motor).

## 1. Bónus de elementos

### Para o jogador
Seis elementos: **Relâmpago, Fogo, Gelo, Vento, Terra e Trevas**. Os monstros têm um elemento de
ataque (aparece no client). O jogador junta bónus de "Força contra X" (mais dano contra monstros
desse elemento) e "Resistência a X" (menos dano de monstros que atacam com esse elemento), em
itens, bónus e pedras do Dragão.

### O que o client já faz e espera
Não há pacote novo. O client só precisa dos tipos de apply e dos índices de ponto certos:

| Apply (item/bónus) | N.º | Ponto (no `CharacterPoints`) | N.º |
|---|---|---|---|
| RESIST_FIRE | 35 | RESIST_FIRE | 75 |
| RESIST_ELEC | 36 | RESIST_ELEC | 76 |
| RESIST_WIND | 38 | RESIST_WIND | 78 |
| RESIST_ICE | 87 | RESIST_ICE | 133 |
| RESIST_EARTH | 88 | RESIST_EARTH | 134 |
| RESIST_DARK | 89 | RESIST_DARK | 135 |
| ATTBONUS_STONE | 92 | ATTBONUS_STONE | 138 |
| ATTBONUS_BOSS | 93 | ATTBONUS_BOSS | 139 |
| ATTBONUS_ELEC | 94 | ATTBONUS_ELEC | 140 |
| ATTBONUS_FIRE | 95 | ATTBONUS_FIRE (o antigo, de raça) | 50 |
| ATTBONUS_ICE | 96 | ATTBONUS_ICE (o antigo, de raça) | 51 |
| ATTBONUS_WIND | 97 | ATTBONUS_WIND | 141 |
| ATTBONUS_EARTH | 98 | ATTBONUS_EARTH | 142 |
| ATTBONUS_DARK | 99 | ATTBONUS_DARK | 143 |

- Os pontos vão no `CharacterPoints` (GC 0x10, 255 × u32, já existe) e nas mudanças com o
  `CharacterPointChange` (GC 0x11).
- Os monstros trazem o elemento nas flags de raça do `mob_proto`: bits 11 a 16 (`ATT_ELEC`,
  `ATT_FIRE`, `ATT_ICE`, `ATT_WIND`, `ATT_EARTH`, `ATT_DARK`). Os bits 17 a 20 existem no enum do
  original mas ninguém os usa.
- Nota: no enum de applies do client, 75 a 77 estão por outra ordem (só afeta tooltips desses três,
  que não usamos). De 78 para cima bate com o servidor.

### Regras do servidor original
Tudo no cálculo do bónus de ataque, depois do ataque base e antes da defesa:

1. **Jogador contra monstro.** O original percorre uma cadeia de "senão": se o monstro tem a flag
   `ATT_ELEC`, soma `ataque × ATTBONUS_ELEC / 100`; senão, se tem `ATT_WIND`, usa o vento; senão
   terra; senão trevas; só se não tiver nenhuma destas é que entra o bónus de raça (animal, morto-vivo,
   diabo, humano, orc, esotérico, inseto, fogo, gelo, deserto, árvore). Fogo e Gelo usam os pontos
   antigos 50 e 51 e são acionados pelas flags de **raça** `FIRE`/`ICE` (bits 7 e 8), não por
   `ATT_FIRE`/`ATT_ICE`.
   Depois soma-se sempre o bónus contra monstros (`ATTBONUS_MONSTER`), contra metins (`ATTBONUS_STONE`,
   se é pedra) e contra chefes (`ATTBONUS_BOSS`, se é chefe e não pedra). Cada passo é inteiro e
   multiplica o valor já acumulado.
2. **Monstro contra jogador.** Se o monstro tem uma flag `ATT_x`, o dano baixa
   `dano × 30 × RESIST_x / 10000`, isto é, **cada ponto de resistência vale 0,3 %** (50 % de
   resistência ao fogo tiram 15 % ao dano de um mob de fogo). Também é cadeia de "senão" (um só
   elemento por mob), pela ordem Relâmpago, Fogo, Gelo, Vento, Terra, Trevas.
3. **Skills contra monstros.** Uma skill com a flag de vento, relâmpago ou fogo perde
   `RESIST_x` % do dano contra um NPC, com a resistência do `mob_proto` (11 resistências:
   espada, duas mãos, adaga, sino, leque, arco, fogo, relâmpago, magia, vento, veneno; não há gelo,
   terra nem trevas nos mobs).
4. **PvP:** nenhum bónus nem resistência de elemento entra.

**Decisão (Hélder, 2026-12-20): igual ao original em tudo.** O jogo fica o mais próximo possível
do original, por isso as duas propostas que esta secção fazia (elemento e raça a somar; Fogo e Gelo
pelas flags `ATT_FIRE`/`ATT_ICE`) caíram. O servidor segue as regras 1 a 4 acima à letra:
- **Elemento ou raça, nunca os dois.** Uma só cadeia de "senão", pela ordem Relâmpago, Vento, Terra,
  Trevas, animal, morto-vivo, diabo, humano, orc, esotérico, inseto, fogo, gelo, deserto, árvore. Um
  mob de Relâmpago que também seja animal leva só o bónus de Relâmpago, mesmo que o jogador não tenha
  nenhum. Exemplo: ataque 1000 com 20 % contra Relâmpago e 20 % contra animais dá 1200 contra um
  animal de Relâmpago (antes, a somar, dava 1440).
- **`ATT_FIRE` e `ATT_ICE` não dão bónus de ataque.** Os pontos 50 e 51 só contam contra mobs com
  as flags de raça antigas `FIRE`/`ICE`. As duas flags continuam a valer para a resistência do
  jogador (regra 2). Um mob `ATT_FIRE` que seja animal leva o bónus contra animais.
- **Sem teto no cálculo.** O original não limita nenhum destes pontos no golpe. O
  `Game:Battle:ElementApplyCap` (20 por omissão) só avisa no arranque sobre `item_proto` acima do
  teto (ver Riscos).
- Cada passo é inteiro e trunca como em C, sobre o valor já acumulado.
- PvP sem elementos, como no original (os bónus de PvP continuam a ser classe e humano).
- Ficam de fora só os bónus de casamento do início do `CalcAttBonus`, porque ainda não há casamento.

### O que já existe no QuantumCore
- `EApplyType` vai até 91 (`ANTI_PENETRATE_PCT`): **faltam 92 a 99**.
- `EPoint` tem 133 a 137 e os 43 a 58 de raça, mas **faltam 138 a 143**.
- `_pointToApply` em `PlayerEntity` já liga as resistências 75–78 e 133–135, mas só a affects.
- `ERaceFlags` tem os bits 0 a 16 (inclui `ATTACK_ELEC`…`ATTACK_DARK`); faltam os 17 a 20, que não
  são precisos.
- `Entity.CalculateAttackBonus` é um esqueleto vazio ("todo" para raças, classes e elementos). As
  resistências de classe e de arma também não se aplicam. O S1-39 já mexe na fórmula de dano.

### Riscos (regra 3)
O client não manda nenhum valor de elemento: o servidor calcula tudo a partir do equipamento e do
`mob_proto`. O risco é de dados: um `item_proto` ou `item_attr` com valores absurdos. Limitar os
valores ao máximo do `item_attr` quando se geram bónus e registar avisos no arranque se um proto
tiver um apply de elemento acima de um teto configurado.

### Dados
`item_proto` (applies 92–99 nas armas, armaduras e pedras), `item_attr`/`item_attr_rare` (linhas
dos novos applies, se o utilizador quiser que saiam em bónus aleatórios), `mob_proto` (flags
`ATT_x` e resistências), `dragon_soul_table.txt` (as pedras de Terra, Relâmpago e Trevas dão
`RESIST_x` e `ATTBONUS_x` de 10).

### Estimativa e dono
**M** depois da base (#0). Dono: `gameplay-engineer`. O mesmo item fecha o resto do
`CalculateAttackBonus` (raças, classes, resistências de classe), que é a mesma função.

## 2. Sash (faixa)

### Para o jogador
A faixa é um fato que se veste no slot próprio. Absorve uma percentagem dos valores e dos bónus de
uma arma ou de uma armadura, que é destruída na absorção. Duas faixas do mesmo grau combinam-se para
subir de grau; no grau 4, combinar sobe a percentagem até 25 %. Um pergaminho limpa a absorção.

### O que o client já faz e espera

**Slot e aparência.**
- Slot de fato da sash: **posição de equipamento 21** (célula 180 + 21 = 201). Os fatos ficam em
  19 (corpo), 20 (cabelo), 21 (sash), 22 (arma), 23 (montada); anéis em 24/25 e cinto em 26.
- Subtipo do item: `COSTUME_SASH = 2` (tipo `COSTUME = 28`).
- A aparência vai na **5.ª parte** dos pacotes de personagem (`CharacterInfo` 0x88,
  `CharacterUpdate` 0x13 e lista de personagens). Valor: vnum − 85000, mais 1000 se a absorção for
  19 % ou mais (efeito visual maior); 0 sem sash. O client soma os 85000 de volta.

**Pacote da janela** (o mesmo struct nos dois sentidos): `TPacketSash`, header **CG 211 (0xD3)**
e **GC 215 (0xD7)**, **23 bytes** (o CG leva mais o byte de sequência).

| Offset | Tipo | Tam. | Campo | Significado |
|---|---|---|---|---|
| 0 | u8 | 1 | header | 0xD3 (CG) ou 0xD7 (GC) |
| 1 | u8 | 1 | subheader | ver tabela abaixo |
| 2 | u8 (bool) | 1 | bWindow | 1 = janela de combinação, 0 = de absorção |
| 3 | u32 | 4 | dwPrice | custo em yang mostrado (GC) |
| 7 | u8 | 1 | bPos | slot da janela: 0 ou 1; 255 = "primeiro livre" (CG ADD) |
| 8 | u8 | 1 | tPos.window | janela do item no inventário |
| 9 | u16 | 2 | tPos.cell | célula do item |
| 11 | u32 | 4 | dwItemVnum | vnum do resultado previsto (GC ADDED) |
| 15 | u32 | 4 | dwMinAbs | absorção mínima do resultado |
| 19 | u32 | 4 | dwMaxAbs | absorção máxima; no REFINED, 100 = sucesso e 0 = falha (combinação), 1 = absorção feita |

| Sentido | Sub | Nome | Uso |
|---|---|---|---|
| GC | 0 | OPEN | abre a janela (bWindow diz qual) |
| GC | 1 | CLOSE | fecha |
| GC | 2 | ADDED | material aceite: bPos, tPos, preço e resultado previsto |
| GC | 3 | REMOVED | material retirado; se bPos = 0, saem os dois |
| GC | 4 | REFINED | resultado da operação |
| CG | 0 | CLOSE | o jogador fecha |
| CG | 1 | ADD | põe o item de tPos no slot bPos |
| CG | 2 | REMOVE | tira o slot bPos |
| CG | 3 | REFINE | executa |

A janela abre-se pelo servidor (no original, uma quest do NPC 20406 chama "abrir sash" com
combinação ou absorção). O client não abre a janela sozinho.

### Regras do servidor original

**Graus e absorção inicial** (o grau está no VALUE0 do proto; no Ulthar, vnums 85001–85019).
A absorção fica no socket 0 e o vnum do item absorvido no socket 1.

| Grau | Absorção ao criar | Preço da combinação | Sucesso da combinação | Resultado |
|---|---|---|---|---|
| 1 | 1 % | 100 000 | 80 % | grau 2 (vnum + 1), 5 % |
| 2 | 5 % | 200 000 | 70 % | grau 3, 10 % |
| 3 | 10 % | 300 000 | 50 % | grau 4, aleatório de 12 % a 19 % |
| 4 | 11 % a 19 % (aleatório) | 500 000 | 30 % | mesmo vnum, aleatório entre atual + 1 e min(atual + 5, 25) |

**Combinação.** Dois itens sash do mesmo grau; o segundo tem de ter o grau do primeiro, e nenhum pode
estar já nos 25 %. O preço é cobrado nos dois casos.
- Sucesso: cria o item resultado, copia os bónus e o item absorvido da **primeira** faixa, destrói as
  duas e põe o novo na célula da primeira.
- Falha: destrói só a **segunda**; a primeira fica igual.

**Absorção.** Slot 0: uma sash sem absorção feita (socket 1 a 0). Slot 1: uma arma ou uma armadura de
corpo. Copia os bónus do item para a sash (os negativos ficam a 0), guarda o vnum do item no socket 1
e destrói o item. **No original não custa yang** (o preço vai no pacote, mas não é cobrado).

**O que a sash dá** (calculado a partir do proto do item absorvido, cada valor
arredondado a meio e, se o original era positivo, nunca abaixo de 1):
- Arma absorvida: ataque = (maior dos danos mín./máx. + bónus de refinação) × absorção %, mais 1;
  ataque mágico = (maior dos mágicos + refinação) × absorção %, mais 1.
- Armadura absorvida: defesa = (defesa base + 2 × refinação) × absorção %, mais 1; defesa mágica =
  base mágica × absorção %, mais 1.
- Cada apply positivo do proto absorvido × absorção % (os negativos não passam).
- Cada bónus guardado na sash × absorção %.
- Os applies do proto da própria sash não contam.

**Limpeza.** Um item de uso do subtipo "detachment" com VALUE0 = 7 (no Ulthar, vnum 85009, subtipo `USE_DETACHMENT`), usado
sobre a sash, apaga os 7 bónus e o item absorvido; gasta 1 pergaminho. A absorção % mantém-se.

**Bloqueios.** Com a janela aberta não se mexe em itens (sem troca, loja, armazém), não se abre a
outra janela, e a janela fecha ao morrer. Itens trancados, equipados, no cinto ou pedras do Dragão
não entram. Os pedidos são ignorados enquanto o jogador está numa quest.

### O que já existe no QuantumCore
- `CharacterInfo` e `CharacterUpdate` já têm 5 partes; o `Character` (lista) tem `SashPart`. A 5.ª
  parte vai sempre a 0.
- Faltam o slot 21 em `EquipmentSlot`, o subtipo `COSTUME_SASH` em `EItemSubtype`, os pacotes
  0xD3/0xD7 e toda a lógica. Os sockets e os bónus dependem da base (#0).

### Riscos (regra 3) e bugs do original a não copiar
- **Validar tudo no REFINE, não só no ADD.** Entre o ADD e o REFINE o item pode ter mudado. Guardar o
  id do item (não a célula) e, no REFINE, confirmar que continua no inventário do jogador, na mesma
  célula, sem estar equipado, trancado nem em troca.
- No original, a verificação "o slot 0 é uma sash" na absorção é sobrescrita pela seguinte (só conta
  a do slot 1). Verificar os dois.
- No original, a limpeza aceita qualquer item cujo **subtipo** seja 2 (por exemplo um arco, que é
  arma de subtipo 2) se o socket 1 não for 0, e apaga-lhe os bónus e a pedra. Exigir tipo fato **e**
  subtipo sash.
- Yang: verificar e cobrar na mesma operação do tick, antes de criar o item; o sorteio é do servidor.
- Um jogador com a janela aberta não pode largar, vender, trocar nem equipar os materiais (o item
  fica trancado até fechar).
- Registar cada combinação e absorção (auditoria da Fase 3): itens destruídos, criados, yang.

### Dados
`item_proto`: as sashes (`COSTUME`/`COSTUME_SASH`, grau em VALUE0), a cadeia vnum → vnum + 1 entre
graus, o pergaminho de limpeza (VALUE0 = 7). Quest/NPC que abre a janela (no Ulthar, 20406).

### Estimativa e dono
**L.** Dono: `gameplay-engineer` (o `protocol-engineer` revê os testes de bytes). Depende de #0 e do
slot de fato.

## 3. Fatos, fato de arma e fato de montada

### Para o jogador
O fato muda a aparência do corpo, do cabelo ou da arma sem tirar o equipamento verdadeiro. Os fatos
também dão bónus (applies do proto e bónus aleatórios). O fato de montada põe um animal a seguir o
jogador e, com `/ride`, monta-o com os bónus do item.

### O que o client já faz e espera
Não há pacotes próprios: só as partes e o vnum da montada.

| Parte (`awPart`) | Valor |
|---|---|
| 0 corpo | vnum do fato de corpo, se houver; senão o da armadura |
| 1 arma | vnum do fato de arma, se houver; senão o da arma |
| 2 cabeça | 0 |
| 3 cabelo | **VALUE3 do proto do cabelo** (a forma), não o vnum |
| 4 sash | ver #2 |

- `CharacterInfo` (0x88, 56 bytes) e `CharacterUpdate` (0x13, 41 bytes) acabam com
  `dwMountVnum` (u32): vnum do mob montado ou 0. Já existem no nosso repo.
- Slots: corpo 19, cabelo 20, arma 22, montada 23 (células 199, 200, 202, 203). Subtipos: corpo 0,
  cabelo 1, arma 3, montada 4.
- O client decide a mão da arma de fato pelo VALUE3 (arco na esquerda, adaga e leque nas duas).

### Regras do servidor original
- **Bónus:** applies do proto e bónus do item contam como em qualquer equipamento. Ao criar, um fato
  de corpo, cabelo ou arma pode receber bónus aleatórios dos conjuntos de corpo, cabeça e arma; a
  montada não recebe. O apply 84 (`COSTUME_ATTR_BONUS`) dá N % sobre a soma dos bónus dos fatos de
  corpo, cabelo, arma e montada.
- **Trocar bónus dos fatos está bloqueado** (os itens de troca e de adição de bónus recusam fatos).
- **Duração:** pelos limites do proto: tempo real desde a criação, tempo real desde o primeiro uso
  (socket 0 = fim, socket 1 = n.º de usos) ou só enquanto vestido. Ao expirar, o item é destruído.
- **Fato de arma:** só se veste com uma arma equipada **do mesmo subtipo** (VALUE3 do fato = subtipo
  da arma: espada 0, adaga 1, arco 2, duas mãos 3, sino 4, leque 5). Com o fato vestido não se troca
  nem tira a arma (exceto flechas). Assim a aparência nunca fica errada.
- **Montada:** VALUE1 do proto = vnum do mob. Ao vestir, aparece um mob seguidor ("Dono - Nome") que
  segue o dono (a 4500 teletransporta, acima de 300 aproxima-se até 200). `/ride` desaparece com o
  seguidor e aplica dois affects (221 montada, com o ponto 109 = vnum do mob, e 533 bónus de
  montada, um por apply do proto), com a duração restante do item. Montar e desmontar volta a mandar
  a personagem inteira aos vizinhos com o `dwMountVnum`. Bloqueado no mapa do OX (113), em arena e
  polimorfado; no login os affects de montada são limpos e o seguidor volta.
- `/costume` lista os fatos; `/costume b` tira o de corpo e `/costume m` o de montada.

### O que já existe no QuantumCore
- Fatos de corpo e cabelo: slots 19 e 20, por subtipo (`ItemExtensions.GetWearSlot`, `Equipment`).
- As partes enviadas usam só a armadura e a arma verdadeiras: **o fato de corpo não aparece**, a
  arma de fato não existe e o cabelo é calculado pelo vnum com desvios fixos
  (`GetHairPartOffsetForClient`), não pelo VALUE3 (a confirmar com o `item_proto` do utilizador: os
  cabelos de fato 45xxx dão 0). `MountVnum` nunca é preenchido.
- Faltam os slots 21–26, os subtipos 2–4, as regras da arma de fato, a montada, a duração por socket
  e os bónus (dependem de #0).

### Riscos (regra 3) e bugs do original
- O vnum do mob da montada vem do proto, nunca do client.
- No original o evento de uso do item de montada dispara também com sinos e sapatos (testa só o
  subtipo 4, não o tipo) e algumas guardas de `/ride` usam a condição errada. Testar tipo e subtipo.
- Expiração no tick, não num temporizador à parte (regra 1).
- Rate limit de `/ride` (respawn completo aos vizinhos é caro).

### Dados
`item_proto` (fatos tipo 28 com subtipos 0–4, VALUE3 do cabelo e da arma, VALUE1 da montada,
limites de tempo), `item_attr` (conjuntos de corpo, cabeça e arma), `mob_proto` (mobs das montadas).

### Estimativa e dono
**M** (fatos e arma) + **M** (montada). Dono: `gameplay-engineer`.

## 4. Pedras do Dragão (Dragon Soul), com o grau Mítico

### Para o jogador
Seis tipos de pedra (Diamante, Rubi, Jade, Safira, Granada, Ónix), cada uma com grau (Normal,
Brilhante, Rara, Antiga, Lendária, **Mítica**), passo (1 a 5) e refinação (+0 a +6). Encaixam-se num
de dois decks de 6 slots; o deck ativo dá os bónus e gasta o tempo das pedras. Um alquimista refina
grau, passo e força.

### O que o client já faz e espera

**Células.**

| Zona | Janela | Células |
|---|---|---|
| Deck 0 equipado | equipamento | 212–217 (posição de equipamento 32–37) |
| Deck 1 equipado | equipamento | 218–223 (38–43) |
| Inventário de pedras | `DRAGON_SOUL_INVENTORY` = 5 | 0–1151 (6 tipos × 6 graus × 32; sem Mítico seriam 960) |

A célula do slot equipado é 212 + 6 × deck + subtipo (0 a 5); uma pedra só entra no slot do seu
subtipo. No inventário, cada (tipo, grau) tem uma caixa de 32 células (8 × 4).

**Refinação** — CG **205 (0xCD)** `TPacketCGDragonSoulRefine`, **47 bytes, sem byte de sequência**
(a confirmar na captura do S0-02):

| Offset | Tipo | Tam. | Campo |
|---|---|---|---|
| 0 | u8 | 1 | header 0xCD |
| 1 | u8 | 1 | subtipo: 1 fechar, 2 grau, 3 passo, 4 força |
| 2 | TItemPos × 15 | 45 | grelha de materiais; vazias = (1, 0xFFFF) |

GC **209 (0xD1)** `TPacketGCDragonSoulRefine`, **5 bytes**:

| Offset | Tipo | Tam. | Campo |
|---|---|---|---|
| 0 | u8 | 1 | header 0xD1 |
| 1 | u8 | 1 | subtipo: 0 abrir, 5 falhou, 6 já no máximo, 7 material inválido, 8 sem yang, 9 material a menos, 10 material a mais, 11 sucesso |
| 2 | u8 | 1 | janela do resultado |
| 3 | u16 | 2 | célula do resultado |

Pacotes que já existem e servem: `ItemMove` (equipar e tirar), `ItemUse`, `SetItem` (com janela 5),
`AffectAdd`/`AffectRemove`. Falta o **`ItemUseToItem` CG 60 (0x3C)**, 7 bytes (header, célula do item
usado, célula do alvo), para recarregar e extrair. Ativar e desativar o deck é por comando de chat:
`/dragon_soul a 0|1` e `/dragon_soul d`.

### Regras do servidor original
- **Vnum:** tipo × 10000 + grau × 1000 + passo × 100 + força × 10 (tipos 11 a 16). O proto cobre
  intervalos de 100 vnums.
- **Bónus:** os slots 0–2 são bónus básicos (quantidade pelo grau) e 3–5 adicionais (aleatórios),
  com valor = base da tabela × peso(grau, passo, força) / 100. Ao subir a força, os tipos mantêm-se e
  só os valores mudam. As pedras não usam applies do proto: os bónus são os atributos.
- **Qualificação:** affect 540 (infinito), dado por uma quest no alquimista (NPC 20001), nível 30 e
  10 pedras 30270. Deck ativo: affect 541 ou 542.
- **Tempo:** socket 0 = segundos restantes; só gasta com a pedra no deck ativo; a 0 desativa (não
  destrói). Duração cheia: Normal 24 h, Brilhante 12 h, Rara 8 h, Antiga 6 h, Lendária 4 h,
  **Mítica 24 h** (está assim nos dados). Recarga com os corações do Dragão (100000 a 100002: uma
  percentagem do socket, 50 % ou 30 000 s), sem passar a duração cheia.
- **Refinar grau:** 2 pedras iguais (tipo e grau), taxa de 30 000 a 150 000; 50 % de subir. A
  Lendária pode subir a **Mítica**; a Mítica não sobe. O resultado é uma pedra nova (passo 0, força
  0, tempo cheio).
- **Refinar passo:** 2 pedras iguais, taxa de 20 000 a 50 000, 50 %.
- **Refinar força:** 1 pedra + 1 material (100300, 100400, 100500), taxa de 10 000 a 30 000.
  Hipótese de +0 → +1 de 100 %, descendo até 20/22/30 % para +5 → +6 conforme o material. Falhar
  baixa 1 nível, ou destrói a pedra se estava a +0.
- **Tirar uma pedra do deck:** pode destruí-la (manter: Normal 50 %, Brilhante 40 %, Rara e Antiga
  30 %, Lendária e Mítica 100 %); o extrator 100100 melhora 10 %. A falha dá o subproduto 30270.
- **Mítico:** só acrescenta um grau (inventário de 1152 células) e as linhas/colunas Míticas nas
  tabelas; o peso máximo passa de 120 (Lendária) para 160.

### O que já existe no QuantumCore
Nada do sistema. `WindowType` só tem 0, 1 e 2 (falta o 5); `EItemType` não tem `DS` (29),
`SPECIAL_DS` (30) nem `EXTRACT` (31); `EquipmentSlot` não tem 32–43; não há `ItemUseToItem`.

### Riscos (regra 3) e bugs do original
- **Distância ao alquimista em cada pedido** e janela fechada em warp, morte e logout: no original,
  depois de aberta uma vez, refina-se em qualquer sítio.
- **Validar cada célula da grelha:** janela 5, intervalo certo, pedra não equipada, sem repetidos
  (contar itens distintos). No original uma pedra equipada pode ser consumida e as células 212–223
  do inventário de pedras confundem-se com as do equipamento (testar sempre janela e célula).
- Cobrar a taxa só depois de saber que o item novo foi criado.
- Rate limit em `/dragon_soul` (o original aceita-o até com o jogador morto).
- Os bónus das pedras passam pelo motor de #0 (recalcular, não somar e subtrair).

### Dados
`item_proto` (as pedras tipo 29 em intervalos, as linhas Míticas, os itens 100000–100500, 30270),
`dragon_soul_table.txt` (tabelas de tipos, bónus, pesos, refinação, extração), as quests do
alquimista. No `item_proto.txt` do Ulthar as 30 linhas Míticas têm duas colunas a mais do que o
cabeçalho; o nosso servidor lê o `item_proto` binário do client, por isso é preciso confirmar que os
vnums Míticos estão lá.

### Estimativa e dono
**L** (inventário, decks, ativação, tempo, bónus) + **M** (refinação, recarga, extração). Dono:
`gameplay-engineer`.

## 5. Lojas offline e pesquisa de lojas

### Para o jogador
A loja fica aberta depois de o jogador sair do jogo, com prazo; o dinheiro das vendas vai para a
caixa de itens (#11). Com uma lupa, pesquisa-se o que está à venda e compra-se à distância.

### O que o client já faz e espera

**Criar a loja** — CG **55 (0x37)** `TPacketCGMyShop`, 36 bytes + N × 17:

| Offset | Tipo | Tam. | Campo |
|---|---|---|---|
| 0 | u8 | 1 | header 0x37 |
| 1 | char[33] | 33 | nome da loja |
| 34 | u8 | 1 | n.º de itens N |
| 35 | u8 | 1 | id da tabela de custos (`shop_cost`), não dias |

Cada item `TShopItemTable` (17 bytes com won):

| Offset | Tipo | Tam. | Campo |
|---|---|---|---|
| 0 | u32 | 4 | vnum (o servidor ignora) |
| 4 | u8 | 1 | quantidade (ignora) |
| 5 | u8 | 1 | janela do item |
| 6 | u16 | 2 | célula do item |
| 8 | u32 | 4 | preço em yang |
| 12 | u32 | 4 | preço em won |
| 16 | u8 | 1 | posição na grelha 5 × 8 da loja |

**Loja** — o GC 38 (0x26) `TPacketGCShop` já existe para as lojas de NPC: header, tamanho u16,
subheader. Subheaders novos com o won: 12 "won insuficiente" e 13 "yang e won insuficientes". Cada
item da loja (`packet_shop_item`) tem **47 bytes**: vnum u32, preço u32, won u32, quantidade u8,
posição u8, 3 sockets i32, 7 bónus de 3 bytes. A placa por cima do NPC é o GC 39 (0x27), 38 bytes
(header, VID, nome char[33]). A gestão (abrir, editar preços, tirar itens, recolher) é toda por
comandos de chat (`/shop_open`, `/update_shop_item ...`, `/close_shop`, `/shop_cheque`, e o
servidor responde com `shop_add`, `shop_item`, `shop_cost`, etc. como comandos de chat).

**Pesquisa:**

| Pacote | Header | Struct | Tamanho |
|---|---|---|---|
| CG pesquisar | 216 (0xD8) | `TPacketCGPrivateShopSearch` | 64 |
| CG fechar | 217 (0xD9) | `TPacketCGPrivateShopSearchClose` | 1 |
| CG comprar | 218 (0xDA) | `TPacketCGPrivateShopSearchBuyItem` | 6: header, posição u8, VID da loja u32 |
| GC resultados | 216 (0xD8) | `TPacketGCPrivateShopSearch` | 3 (header, tamanho u16) + N × 76 |
| GC abrir | 217 (0xD9) | `TPacketGCPrivateShopSearchOpen` | 1 |

Pedido de pesquisa (64 bytes):

| Offset | Tipo | Campo |
|---|---|---|
| 0 | u8 | header |
| 1 | u8 | classe (0–3) |
| 2 | u8 | tipo de item (0 = todos) |
| 3 | i32 | subtipo (−1 = todos) |
| 7 / 11 | i32 / i32 | refinação mín. / máx. |
| 15 / 19 | i32 / i32 | nível mín. / máx. |
| 23 / 27 | i32 / i32 | yang mín. / máx. |
| 31 | char[25] | nome (prefixo, sem maiúsculas) |
| 56 / 60 | i32 / i32 | won mín. / máx. |

Cada resultado: os 47 bytes do item, o nome do vendedor (char[25]) e o VID do NPC da loja (u32).

### Regras do servidor original
- A loja offline é um NPC 30000 com o nome do dono, posto perto do sítio onde o dono a abriu. Máximo
  40 itens, 2 lojas por jogador (configurável), custo e prazo pela tabela `shop_cost`, limite por
  mapa e canal pela `shop_limit`, bloqueada no canal 99. Fecha sozinha quando vende o último item;
  ao fechar ou expirar, os itens que sobram vão para a caixa de itens.
- Yang das vendas: vai para a caixa de itens como uma linha "yang". Won: acumula na loja e
  recolhe-se, ou vai para a caixa ao fechar.
- Pesquisa: precisa da lupa (60004, 1 h, só marca a loja no minimapa no mesmo mapa) ou do vidro de
  comércio (60005, 7 dias, compra à distância). Só vê as lojas do mesmo core.

### O que já existe no QuantumCore
Loja de NPC (`World/Shop.cs`, pacotes `Shop/`). Não há trocas entre jogadores, lojas privadas,
lojas offline, pesquisa nem gift. A Fase 2 item 1 (trocas e lojas privadas) vem antes.

### Riscos (regra 3) e bugs do original a não copiar
O original tem uma lista longa; os que mais importam:
1. Recolher o won de **qualquer** loja só pelo id (sem verificar o dono).
2. A validação dos itens na criação salta metade das entradas (dá para pôr à venda itens equipados,
   trancados ou não comerciáveis) e não limita N a 40 (itens presos, custo cobrado).
3. Duas entradas com a mesma célula de inventário → dupe na compra.
4. Modo de edição guardado na BD e nunca reposto: se um core cai a meio, o dono tira o item noutro
   core enquanto a loja o continua a vender (dupe entre cores).
5. Preços sem teto (overflow para negativo) e o won sem limite na edição.
6. Pesquisa sem verificar a lupa, sem limite de resultados (o tamanho u16 dá a volta acima de 862
   resultados) e sem rate limit; a compra à distância não confirma preço nem vnum (o dono pode trocar
   o item na posição e o comprador paga o novo preço).
7. SQL montado com texto do jogador (nomes) e o imposto aplicado ao comprador em vez do vendedor.

Para nós: uma loja tem **um só dono de estado** (o core onde está o NPC), com trinco em Redis e
versão da linha; a compra leva o vnum e o preço que o comprador viu e falha se mudaram; todos os
limites (40 itens, preço ≤ máximo de yang, won ≤ máximo) validados no servidor.

### Dados
Tabelas novas nossas (`player_shop`, `player_shop_items`, `shop_cost`, `shop_limit`), `item_proto`
(lupa e vidro de comércio, NPC 30000), locale das mensagens.

### Estimativa e dono
Lojas offline **L** (mais o gift, #11); pesquisa **M**. Dono: `gameplay-engineer`, com revisão do
`security-engineer` obrigatória (itens e dinheiro).

## 6. Won (cheque)

### Para o jogador
Uma segunda moeda para valores altos: no Ulthar, **1 won = 100 000 000 yang**. Troca-se no NPC e
usa-se em lojas e trocas.

### O que o client já faz e espera
- Ponto **145** (`POINT_CHEQUE`) no `CharacterPoints` e no `CharacterPointChange`.
- **`ItemDrop2` CG 20 (0x14): leva um campo won (u32) entre o yang e a quantidade**; o pacote tem
  13 bytes (mais a sequência). O `ItemDrop` CG 12 (0x0C) idem, sem a quantidade (12 bytes).
- Trocas (CG 27 / GC 42): subheader para pôr won (CG 6, GC 8) e "won insuficiente" (GC 9).
- Lojas: o campo won em cada item e os subheaders 12 e 13 (ver #5).
- Item 80020 "Won" (tipo 35): o won largado no chão.

### Regras do servidor original
- Máximo incoerente no original: o código recusa a partir de 1000, as mensagens falam de 999 e a quest
  de troca limita a 100. **Proposta: máximo de 999.**
- Troca no NPC 9005: won → yang de 1 a 19 por vez sem taxa (desde que o yang não passe de 2 000 000
  000); yang → won de 1 a 19 com 3 % de taxa.
- Largar won cria o item 80020 sem dono (qualquer um apanha), que desaparece em 60 s.
- Na troca, se o recetor passa do máximo, o won perde-se (é debitado e não creditado).

### O que já existe no QuantumCore
`ShopItem` tem o campo `Cheque`. Falta o `EPoint.CHEQUE = 145`, a coluna no jogador, o campo won no
`ItemDrop` (ver "Achados"), as trocas e o NPC de câmbio.

### Riscos (regra 3)
- Débito e crédito na mesma operação, com o máximo verificado **antes** de debitar.
- Yang e won como inteiros com verificação de overflow em todas as somas.
- Câmbio do lado do servidor (comando ou NPC), sem valores do client.

### Dados
Quest do câmbio (NPC 9005), `item_proto` (80020).

### Estimativa e dono
**M.** Dono: `gameplay-engineer`. Depende das trocas (Fase 2 item 1) para a parte das trocas.

## 7. Sistema de energia

### Para o jogador
Entregam-se itens velhos (nível 35+) ao alquimista em troca de fragmentos de energia; 30 fragmentos
fazem um cristal. Usar o cristal dá, por 30 minutos, mais N % de todos os bónus do equipamento.

### O que o client já faz e espera
Sem pacotes novos: `ItemUse`, `AffectAdd` com o affect **531** e o ponto **128** (`ENERGY`), e o
`CharacterPointChange` do ponto 128. O ponto 129 (fim da energia) é calculado pelo client a partir do
affect; o servidor não o envia.

### Regras do servidor original
- Quest no NPC 20001: item de nível ≥ 35 → 0 a 15 fragmentos 51001 (três tabelas por nível).
- Cristal 51002: 30 fragmentos + 1000 yang, garantido da primeira vez, 30 % depois. Ao criar, sorteia
  o valor (1, 3, 5, 7 ou 10 %) e a duração (1800 s) pelos dados do `blend.txt`.
- Efeito: mais v % de cada tipo de bónus somado nos itens equipados em corpo, cabeça, pés, pulso,
  arma, colar, brinco e escudo, arredondado para baixo; acompanha o equipar e desequipar.
- Não acumula: recusa se já houver o mesmo affect.

### O que já existe no QuantumCore
`EApplyType.ENERGY = 82` e os pacotes de affect. Falta o ponto 128, o tipo de item `BLEND` (27), o
carregamento do `blend.txt`, o affect 531 e o "bónus sobre bónus" no motor de #0.

### Riscos (regra 3) e bugs do original
- **No original o bónus fica em dobro** depois de qualquer recálculo de pontos (aplicado duas vezes) e
  sobra +v % quando o affect acaba. Com o motor de #0 (recálculo completo) não acontece.
- Limitar o valor do socket aos valores do `blend.txt` (um item forjado não pode dar 200 %).
- A quest recusa itens equipados, trancados ou em troca.

### Dados
`blend.txt`, quest da energia, `item_proto` (51001, 51002).

### Estimativa e dono
**M.** Dono: `gameplay-engineer`.

## 8. Pet antigo

### Para o jogador
Um item invoca um animal que segue o jogador e, enquanto está invocado, dá os bónus do item.

### O que o client já faz e espera
Nada de próprio: o pet é um mob normal (`SpawnCharacter` com o vnum do mob, `CharacterInfo` com o
nome, movimento e remoção).

### Regras do servidor original
- Itens de quest (no Ulthar, 53001–53017, 38200/38201) e uma quest que liga item → mob e alterna
  invocar/desinvocar. Um pet de cada vez.
- O pet segue com as mesmas distâncias da montada. Dá os applies e os bónus **do item** enquanto está
  invocado (alguns só em dungeon); desaparece se o item sair do inventário.

### O que já existe no QuantumCore
Spawn de mobs e quests simples. Não há seguidores.

### Riscos (regra 3)
O mapa item → mob fica no servidor. Verificar a cada tick que o item continua no inventário do dono
(no original há uma janela de ~400 ms depois de trocar o item). Os bónus passam pelo motor de #0.

### Dados
Quest dos pets, `item_proto` (itens de pet), `mob_proto` (mobs dos pets).

### Estimativa e dono
**M** (partilha o "seguidor" com a montada de #3). Dono: `gameplay-engineer`.

## 9. Info do alvo e HP do alvo

### Para o jogador
Ao selecionar um monstro, vê-se o HP com números e a lista do que ele pode deixar cair. Ao selecionar
um jogador, também se vê o HP.

### O que o client já faz e espera

`SetTarget` GC 63 (0x3F) `TPacketGCTarget`, **14 bytes** (já existe):

| Offset | Tipo | Tam. | Campo |
|---|---|---|---|
| 0 | u8 | 1 | header 0x3F |
| 1 | u32 | 4 | VID do alvo (0 limpa) |
| 5 | u8 | 1 | HP % |
| 6 | i32 | 4 | HP atual |
| 10 | i32 | 4 | HP máximo |

`TargetInfoLoad` CG 59 (0x3B) `TPacketCGTargetInfoLoad`, 5 bytes (header, VID u32) + sequência (já
existe, handler vazio).

`TargetInfo` GC **58 (0x3A)** `TPacketGCTargetInfo`, **14 bytes**, um pacote **por item** da lista:

| Offset | Tipo | Tam. | Campo |
|---|---|---|---|
| 0 | u8 | 1 | header 0x3A |
| 1 | u32 | 4 | VID do alvo |
| 5 | u32 | 4 | raça (vnum do mob) |
| 9 | u32 | 4 | vnum do item |
| 13 | u8 | 1 | quantidade |

`SpawnCharacter` já leva o nível e a flag de IA (info do mob).

### Regras do servidor original
- HP de jogadores visível (exceto polimorfados, que aparecem como o mob); cavalos com o HP do cavalo
  do dono. O HP é reenviado a todos os que têm o alvo selecionado a cada mudança.
- Info do alvo: só para monstros e metins; a lista vem das mesmas tabelas de drops que se usam ao
  matar, calculada para o jogador que pede.

### O que já existe no QuantumCore
`SetTarget` com o HP decimal, envio do HP para jogadores e reenvio a quem tem o alvo
(`TargetedBy`), nível e IA no spawn. Falta o GC 0x3A e o handler do `TargetInfoLoad`.

### Riscos (regra 3)
- **No original, um VID inexistente derruba o servidor** (não verifica o alvo) e o limite de 3 s
  está comentado. Verificar que o VID existe, é monstro ou metin e está à vista do jogador; uma
  resposta por alvo a cada 3 s.
- Não revelar drops de eventos escondidos (só as tabelas normais).

### Dados
As tabelas de drops que já carregamos (`mob_drop_item`, `common_drop_item`, `etc_drop_item`).

### Estimativa e dono
**S.** Dono: `gameplay-engineer`.

## 10. Brilho (shining)

É **só do client**: o client lê uma tabela própria (vnum → até 3 efeitos) e cola os efeitos ao
modelo quando a parte do corpo ou da arma muda. O servidor não tem nada; só tem de mandar os vnums
certos nas partes (o do fato, se houver), o que vem com #3. Tarefa: o `client-engineer` confirma que
a tabela está no pack do client e que os itens que o servidor envia aparecem com brilho.
**S** (verificação). Dono: `client-engineer`.

## 11. Gift system (caixa de itens)

### Para o jogador
Uma caixa onde chegam o yang e os won das vendas, e os itens de lojas fechadas. Abre-se e
recolhe-se um item ou tudo.

### O que o client já faz e espera
Sem pacotes binários, só comandos de chat:

| Sentido | Comando | Campos |
|---|---|---|
| servidor → client | `gift_info N` | n.º de páginas |
| servidor → client | `gift_clear` | — |
| servidor → client | `gift_item id vnum qtd pos data de motivo sockets bónus` | célula numa grelha 15 × 8; sockets `a\|b\|c`; bónus `t,v\|…` |
| servidor → client | `gift_load` | fim da página |
| client → servidor | `/gift_refresh [página]` | — |
| client → servidor | `/gift_get <id>` ou `/gift_get all` | — |

### Regras do servidor original
Tabela `player_gift` (dono, vnum — 1 = yang, 80020 = won —, quantidade, motivo, origem, estado
espera/entregue, datas, sockets, bónus). Atualiza a cada 5 minutos por jogador. Recolher: recusa se
passar o máximo de yang ou de won, ou se não há espaço no inventário.

### O que já existe no QuantumCore
Nada. Há `SendChatCommand` e os comandos `[Command]`, que chegam para o protocolo.

### Riscos (regra 3)
- **No original a recolha não é atómica** (marca como entregue sem verificar que ainda estava em
  espera): dois cores podem entregar a mesma linha. Para nós: marcar `entregue` só se estava em
  espera e é do jogador, numa transação, e só entregar se afetou 1 linha.
- Parâmetros na SQL (o original concatena nomes).
- Ordem: o item entra no inventário e na fila de escrita no mesmo passo em que a linha muda de
  estado (write-behind, ADR-003).
- Em vez de 5 minutos por jogador, avisar o dono quando uma linha nova é criada.

### Estimativa e dono
**M.** Dono: `persistence-engineer`.

## Achados de passagem (bugs atuais, fora destes sistemas)

1. **`ItemDrop` (CG 0x14) sem o campo won.** O client manda header, posição (3), yang (4), won (4),
   quantidade (1); o nosso lê sem o won. Com este client, largar um item pode dessincronizar a
   ligação. Correção pequena, com teste de bytes (S2-16).
2. **`ShopNotEnoughMoney` e `ShopNoSpaceLeft` (GC 0x26) com o layout errado.** O client lê sempre
   header, tamanho u16 e subheader (4 bytes); os nossos põem o subheader antes do tamanho (e o
   `NoSpaceLeft` nem tem tamanho) (S2-17).
3. O preço do `ShopItem` já está no S0-02 (4 bytes no original).

## Cenários E2E (para o `qa-automation`)

| Sistema | Cenário |
|---|---|
| 0 | Um item com 2 bónus é largado, apanhado, guardado e relido: os bónus e os sockets mantêm-se; equipá-lo muda os pontos no `CharacterPoints`; tirá-lo repõe-nos |
| 1 | Bot com arma de "Força contra Relâmpago 20" bate num mob `ATT_ELEC`: dano 20 % acima do bot sem o bónus (mesma semente); mob de fogo contra bot com 50 % de resistência ao fogo: −15 % |
| 2 | Bot abre a janela, combina duas sashes de grau 1 com a semente que dá sucesso: recebe o grau 2 com 5 %, perde 100 000 yang; absorve uma arma: a arma desaparece, a sash fica com o vnum dela e os pontos sobem pela fórmula; ADD de um item equipado é recusado |
| 3 | Fato de corpo vestido: os vizinhos recebem a parte 0 com o vnum do fato; arma de fato com subtipo diferente é recusada; montada vestida aparece como seguidor e `/ride` manda o `MountVnum` |
| 4 | Pedra equipada no deck 0, `/dragon_soul a 0`: affect 541 e bónus; 60 s depois o socket 0 desceu 60; refinação de grau com 2 pedras diferentes devolve "material inválido" |
| 5 | Loja offline com 2 itens; o dono sai; outro bot compra 1: o yang aparece na caixa do dono quando volta; criar com 41 itens é recusado |
| 6 | Câmbio de 1 won: yang −103 000 000, won +1; largar 1 won e outro bot apanha |
| 7 | Cristal de 5 %: os bónus do equipamento sobem 5 % e voltam ao valor depois de 1800 s; um recálculo a meio não os dobra |
| 8 | Item de pet usado: aparece o mob seguidor e os pontos sobem; o item é largado e o pet desaparece |
| 9 | `TargetInfoLoad` de um mob: chegam N pacotes 0x3A com os drops; VID inexistente: nada e a ligação continua |
| 11 | Duas recolhas do mesmo gift em simultâneo (dois cores): só uma entrega |
