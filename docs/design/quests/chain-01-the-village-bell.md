# Cadeia 01 — O Sino da Aldeia

Dono: `quest-designer`. Estado: proposta, para revisão do `game-designer` e do `balance-designer`.
Implementação: `gameplay-engineer`, depois das peças do motor em `README.md` (secção 3).

Sete missões de história para os níveis 1 a 20 e uma diária que fica aberta no fim. Ensinam o jogo
pela ordem em que o jogador precisa dele: andar e lutar, lojas e inventário, habilidades, drops e
entregas, grupo e pedras Metin, duelo. Todo o texto é original. As recompensas são **provisórias**.

## A história

Na praça de cada aldeia dos três reinos há um sino de bronze. Ao fim do dia, o Capitão toca-o, e os
lobos das colinas recuam: é o que os velhos contam, e os lobos parecem acreditar. Há três noites caiu
uma pedra Metin nos campos. O estrondo rachou o badalo e o sino calou-se. Desde então os lobos chegam
mais perto e mais raivosos.

O jogador acabou de chegar à aldeia. O Capitão precisa de quem lute. O Guarda da Cidade põe-no a
caçar, os comerciantes equipam-no, a Idosa ensina-lhe um caminho de combate, o Ferreiro refaz o
badalo com garras de lobo na liga, e um grupo destrói a pedra. Antes de deixar o recruta tocar o
sino, o Capitão quer vê-lo num duelo. No fim o sino volta a tocar e a aldeia inteira ouve-o.

A mesma cadeia corre nas três aldeias com os mesmos vnums de NPC; só muda o mapa e o nome da aldeia.

## NPCs e mapas

O servidor hospeda só os três mapas das aldeias (`Executables/*/appsettings.json`): `metin2_map_a1`
(Shinsoo, aldeia Yongan), `metin2_map_b1` (Chunjo, aldeia Joan) e `metin2_map_c1` (Jinno, aldeia
Pyungmoo). Todos os NPCs abaixo existem nos três `npc.txt` e no client. As coordenadas são as
locais do `npc.txt` (em unidades de mapa, como no ficheiro), para quem implementa encontrar o NPC.
O `gameplay-engineer` confirma que os spawns estão nos nossos dados.

| Vnum | Nome no client | a1 (Shinsoo) | b1 (Chunjo) | c1 (Jinno) | Papel na cadeia |
|---|---|---|---|---|---|
| 20355 | Capitão | 573, 531 | 772, 682 | 286, 639 | Dá a cadeia, M5, M6, fim, diária |
| 20354 | Guarda da Cidade | 605, 663 | 571, 558 | 468, 714 | M1 (já usado pelo `TestQuest`, que não está registado) |
| 9003 | Loja Geral | 678, 565 | 590, 689 | 383, 693 | M2 (também é loja) |
| 9002 | Vendedor de Armaduras | 596, 605 | 676, 617 | 403, 586 | M2 (também é loja) |
| 9006 | Idosa | 633, 622 | 588, 633 | 417, 671 | M3 |
| 20016 | Ferreiro | 672, 556 | 594, 692 | 393, 692 | M4, M7 (também melhora itens no futuro) |

Monstros (nível do `mob_proto`), todos nos `regen.txt` dos três mapas:

| Vnum | Nome no client | Nível | Usado em |
|---|---|---|---|
| 101 | Cão Selvagem | 1 | M1 |
| 102 | Lobo | 3 | M3 |
| 103 | Lobo Alfa | 4 | M4 (drop) |
| 104 | Lobo Azul | 6 | M4 (drop) |
| 105 | Lobo Alfa Azul | 9 | diária |
| 109 | Javali Selvagem Rubro | 10 | diária |
| 106 | Lobo Cinza | 13 | M6, diária |
| 107 | Lobo Alfa Cinza | 16 | M7, diária |
| 8002 | Metin do Combate | 10 | M5 (`stone.txt` dos três mapas) |

## Resumo

| # | Id | Título | Nível | Ensina | Repetição |
|---|---|---|---|---|---|
| M1 | `sino_01` | Recém-Chegado | 1–3 | andar, falar com NPCs, atacar, poções | uma vez |
| M2 | `sino_02` | Bem Equipado | 3–5 | loja, inventário, vestir equipamento | uma vez |
| M3 | `sino_03` | Os Dois Caminhos | 5–6 | caminho de habilidades, pontos de habilidade | uma vez |
| M4 | `sino_04` | O Badalo Rachado | 6–9 | drops, apanhar, entregar itens a um NPC | uma vez |
| M5 | `sino_05` | A Pedra Caída | 10–12 | grupo, pedras Metin | uma vez |
| M6 | `sino_06` | A Prova do Capitão | 12–16 | duelo (`/pvp`) | uma vez |
| M7 | `sino_07` | O Sino Volta a Tocar | 16–20 | fecho da história, mensagem ao mapa | uma vez |
| D1 | `sino_d1` | Ronda ao Anoitecer | 10–20 | missão diária | diária |

Regras comuns a todas:

- O progresso fica guardado (QM-03): sair do jogo, morrer ou mudar de canal não o perde.
- Kills contam para quem dá o último golpe e para os membros do grupo no mesmo mapa a até
  5 000 unidades (50 m) do monstro, se tiverem o passo ativo. Os contadores não passam do total.
- Só um diálogo aberto de cada vez. Fechar a janela a meio não avança nem estraga nada (QM-02).
- Inventário cheio no momento da recompensa: o NPC diz "Arranja espaço no inventário e volta."
  e a missão fica no mesmo passo.
- Com cartas (QM-06), cada passo mostra uma carta com o título e, se houver, o contador. Sem cartas,
  o servidor manda a mesma indicação por mensagem no chat ao entrar e ao mudar de passo.
- Com setas (QM-07), cada passo "fala com X" põe a seta no NPC certo da aldeia do jogador.

---

### M1 — Recém-Chegado

| Campo | Valor |
|---|---|
| Id | `sino_01` |
| Nível | mínimo 1, recomendado 1–3 |
| Pré-requisitos | nenhum; aparece a quem entra com nível ≤ 5 e não tem a cadeia |
| Ensina | andar pela aldeia, falar com NPCs, atacar, usar poções |
| NPCs | 20355 Capitão, 20354 Guarda da Cidade (a1, b1, c1) |
| Repetição | uma vez |

**Objetivo.** Ajudar o Guarda a afastar os Cães Selvagens da orla da aldeia.

**Passos.**

1. Evento `login`: carta "Recém-Chegado" (ou mensagem) a mandar falar com o Capitão.
2. Clique no Capitão (20355): diálogo A. Com "Vou já", passa ao passo 3.
3. Clique no Guarda da Cidade (20354): diálogo B; recebe 5× Poção Vermelha(P) (27001).
4. Evento "chegou ao local" à orla do campo (QM-07): um ponto a escolher pelo `gameplay-engineer`
   ao pé do primeiro grupo de Cães Selvagens de cada mapa. Sem QM-07 este passo salta-se.
5. Kill 10× Cão Selvagem (101). Contador "Cães Selvagens" 0/10.
6. Clique no Guarda: diálogo C e recompensa.

O original tem uma missão de iniciação parecida, que leva o jogador ao guarda da cidade e depois à
loja; esta não reaproveita nada dela além da ideia.

**Diálogos.**

A. Capitão, passo 2:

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

Com "Agora não": `Volta quando quiseres. O sino espera.` e fica no passo 2.

B. Guarda da Cidade, passo 3:

```text
O Capitão mandou-te? Ainda bem.
Os Cães Selvagens já rondam a orla do campo.
Vai até lá e abate dez deles.
Toma cinco Poções Vermelhas. Arrasta-as para
a barra de atalhos e carrega na tecla certa
quando a vida descer.
```

C. Guarda da Cidade, passo 6:

```text
Dez a menos. Os outros vão pensar duas vezes.
Tens jeito para isto, mas essa roupa não
aguenta uma dentada de lobo.
Passa pela Loja Geral antes que a noite caia.
```

**Recompensas (provisórias).**

| Quando | XP | Yang | Itens |
|---|---|---|---|
| Passo 3 | — | — | 5× 27001 Poção Vermelha(P) |
| Passo 6 | 1 000 (67 % do nível 3) | 1 000 | — |

**Falha e repetição.** Morrer não reinicia o contador. Se o jogador sair no passo 5, volta com o
contador onde estava. Se já tiver mais de nível 5 quando entra pela primeira vez (personagem antigo),
a cadeia começa na mesma, mas só se ele clicar no Capitão (sem carta automática).

**O servidor valida.** Alcance ao NPC (o mesmo do S1-14) em cada clique; só os kills de 101
contam; as poções do passo 3 dão-se uma vez (flag `pocoes_dadas`), mesmo que o diálogo se repita.

**Cenário E2E.** Bot novo entra → recebe a carta (ou a mensagem) → clica no 20355 e responde 0
("Vou já") → clica no 20354 e tem 5× 27001 no inventário → o teste põe 10 Cães Selvagens ao lado
(`/mob 101`) e o bot abate-os → clica no 20354 → XP +1 000, Yang +1 000, estado `sino_01` = feito.
Variante: depois do 5.º kill o bot sai e volta a entrar; o contador continua em 5.

---

### M2 — Bem Equipado

| Campo | Valor |
|---|---|
| Id | `sino_02` |
| Nível | mínimo 2, recomendado 3–5 |
| Pré-requisitos | M1 feita |
| Ensina | comprar numa loja, abrir o inventário, vestir equipamento |
| NPCs | 9003 Loja Geral, 9002 Vendedor de Armaduras |
| Repetição | uma vez |

**Objetivo.** Comprar provisões e sair da loja de armaduras com a cabeça protegida.

**Passos.**

1. Clique na Loja Geral (9003). Como o NPC também é loja, aparece a escolha entre a loja e a
   missão (`InternalQuest`). Na missão: diálogo A.
2. Evento "comprou na loja": comprar pelo menos 1× Poção Vermelha(P) (27001) na loja do 9003.
3. Clique no Vendedor de Armaduras (9002): diálogo B; recebe o elmo da sua classe.
4. Evento "equipou": vestir esse elmo.
5. Clique no 9002: diálogo C e recompensa.

**Diálogos.**

A. Loja Geral, passo 1:

```text
Vens da parte do Guarda? Ele manda-me toda
a gente que ainda cheira a estrada.
Compra-me pelo menos uma Poção Vermelha.
Abre a loja, clica na poção e confirma.
O teu Yang está no fundo do inventário (I).
```

B. Vendedor de Armaduras, passo 3 (`{item}` é o nome do elmo no client):

```text
Um elmo não faz um guerreiro, mas ajuda-o
a chegar a velho. Toma, é para ti:
{item}.
Abre o inventário com a tecla I e clica nele
com o botão direito para o pores.
Depois volta a falar comigo.
```

C. Vendedor de Armaduras, passo 5:

```text
Assenta-te bem. Já pareces cá da aldeia.
A Idosa anda a perguntar por ti. Diz que
sabe coisas de combate que eu não sei.
```

Se o jogador ainda não tiver nível 5, junta: `Procura-a quando chegares ao nível 5.`

**Recompensas (provisórias).**

| Quando | XP | Yang | Itens (por classe) |
|---|---|---|---|
| Passo 3 | — | — | Guerreiro 12200 Elmo Tradicional+0; Ninja 12340 Capuz em Pele+0; Sura 12480 Capacete Sangrento+0; Xamã 12620 Chapéu de Monge+0 (todos nível 0) |
| Passo 5 | 1 800 (72 % do nível 4) | 1 500 | — |

O `balance-designer` confirma que estes quatro elmos são os de cada classe (os anti-flags do
`item_proto`).

**Falha e repetição.** Se o jogador vender ou destruir o elmo antes do passo 4, o 9002 dá outro uma
vez (flag `elmo_reposto`); à terceira, diz para comprar um e aceita qualquer elmo da classe. Comprar
a poção noutra Loja Geral do mesmo mapa também conta.

**O servidor valida.** O evento de compra vem do handler da loja depois de o servidor debitar o Yang
(não do pedido do client); o evento de equipar vem do `SetItemAsync` na janela de equipamento com o
vnum do elmo dado.

**Cenário E2E.** Bot com M1 feita e 1 000 Yang → clica no 9003, escolhe a missão → abre a loja e
compra uma 27001 → clica no 9002 e recebe o elmo da classe → move-o para o slot do elmo → clica no
9002 → XP +1 800, Yang +1 500. Variante: bot sem Yang suficiente não consegue comprar e o passo 2 não
avança.

---

### M3 — Os Dois Caminhos

| Campo | Valor |
|---|---|
| Id | `sino_03` |
| Nível | mínimo 5, recomendado 5–6 |
| Pré-requisitos | M2 feita |
| Ensina | escolher o caminho de habilidades, pôr pontos, usar habilidades |
| NPCs | 9006 Idosa |
| Repetição | uma vez |

**Objetivo.** Escolher um caminho de combate e prová-lo nos Lobos.

**Passos.**

1. Evento `levelup` para 5 (ou login com nível ≥ 5): carta a mandar falar com a Idosa.
2. Clique na Idosa (9006): diálogo A. Se o jogador já escolheu o caminho (por `/skillgroup`),
   salta a escolha e vai para o diálogo C.
3. Escolha do caminho (diálogo B), com confirmação. Chama `PlayerSkills.SetSkillGroup`.
4. Evento "subiu habilidade": pôr pelo menos 1 ponto numa habilidade.
5. Kill 15× Lobo (102). Contador "Lobos" 0/15.
6. Clique na Idosa: diálogo D e recompensa.

O original escolhe o caminho em NPCs professores, um por caminho. Aqui é a Idosa, numa conversa só,
e o `/skillgroup` continua a funcionar.

**Diálogos.**

A. Idosa, passo 2:

```text
Então és tu que o Capitão anda a gabar.
Os lobos não têm medo de músculos.
Têm medo de quem sabe o que faz.
Cada arte tem dois caminhos. Escolhe um,
e escolhe bem: não há volta atrás.
```

B. Escolha (as opções dependem da classe; os nomes têm de coincidir com os da janela de
habilidades do client, que o `client-engineer` confirma):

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

| Classe | Caminho 1 | Caminho 2 |
|---|---|---|
| Guerreiro | Corpo | Mente |
| Ninja | Lâmina | Arco |
| Sura | Arma Encantada | Magia Negra |
| Xamã | Dragão | Cura |

"Ainda não sei" e "Deixa-me pensar" fecham com `Pensa com calma. Eu não saio daqui.`

C. Idosa, depois da escolha:

```text
Abre a janela das habilidades com a tecla K
e põe um ponto na primeira que te agradar.
Depois vai à caça de Lobos e usa-a.
Quero ver que aprendeste alguma coisa.
```

D. Idosa, passo 6:

```text
Vi-te da janela. Ainda bates como um
carroceiro, mas já não bates às cegas.
O Ferreiro quer falar contigo.
Coisa do sino, diz ele.
```

**Recompensas (provisórias).** XP 3 000 (70 % do nível 5), 3 000 Yang, 5× 27004 Poção Azul(P).

**Falha e repetição.** A escolha do caminho não se desfaz por esta missão. Os kills de Lobo só contam
depois do passo 4, para o jogador experimentar a habilidade.

**O servidor valida.** Nível ≥ 5 antes de chamar `SetSkillGroup` (o próprio método já recusa abaixo
de 5); a opção da escolha está no intervalo; o evento "subiu habilidade" vem do servidor depois de
gastar o ponto.

**Cenário E2E.** Bot nível 5 com M2 feita → clica na 9006 → escolhe 0 e confirma 0 → recebe o
`ChangeSkillGroup` com o grupo 1 → sobe uma habilidade → abate 15 Lobos (`/mob 102`) → clica na 9006
→ XP +3 000. Variante: bot que já fez `/skillgroup 2` não vê a escolha.

---

### M4 — O Badalo Rachado

| Campo | Valor |
|---|---|
| Id | `sino_04` |
| Nível | mínimo 6, recomendado 6–9 |
| Pré-requisitos | M3 feita |
| Ensina | drops, apanhar itens, entregar itens a um NPC (arrastar para cima dele) |
| NPCs | 20016 Ferreiro |
| Repetição | uma vez |

**Objetivo.** Juntar cinco Garras de Lobo para o Ferreiro fundir um badalo novo.

**Passos.**

1. Clique no Ferreiro (20016): diálogo A.
2. Drop de missão (QM-05): 30028 Garra de Lobo cai de 103 Lobo Alfa e 104 Lobo Azul, com 20 % de
   probabilidade, só para quem tem este passo ativo e enquanto não tiver entregado as 5.
3. Entrega (`ItemGive` no 20016): aceita 1 a 5 garras de cada vez. Contador "Garras de Lobo" 0/5.
4. Com as 5 entregues: diálogo C e recompensa.

**Diálogos.**

A. Ferreiro, passo 1:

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

B. Ferreiro, entrega parcial: `Faltam {n}. Não te demores.`

C. Ferreiro, passo 4:

```text
Chegam. Mas há outra coisa que me rói.
Enquanto aquela pedra estiver nos campos,
o metal sai baço e quebradiço.
Sinto-o no malho. Fala com o Capitão:
isto já não é trabalho para um só.
```

**Recompensas (provisórias).** XP 8 000 (47 % do nível 8), 5 000 Yang e uma arma de nível 5:

| Classe | Item |
|---|---|
| Guerreiro, Sura | 20 Espada Longa+0 |
| Ninja (Lâmina) | 20 Espada Longa+0 |
| Ninja (Arco) | 2010 Arco Longo+0 |
| Xamã | 7010 Leque de Ferro+0 |

O `balance-designer` confirma que o ninja pode usar a Espada Longa (anti-flags) ou troca por outra.

**Falha e repetição.** Se o jogador deitar fora ou vender as garras, voltam a cair. Garras a mais
ficam no inventário: o Ferreiro só aceita as que faltam e devolve o resto da pilha. Fora deste passo
a 30028 não cai destes monstros por causa da missão.

**O servidor valida.** Alcance ao Ferreiro na entrega; a contagem é a do item no inventário do
servidor (não a do pacote); tirar as garras e somar ao contador é uma só operação (sem dupes, como no
S1-14); o drop de missão tem dono (o jogador que matou), como os outros drops.

**Cenário E2E.** Bot com M3 feita → clica no 20016 → o teste força o drop a 100 % e põe 5 Lobos Alfa
ao lado → o bot abate-os e apanha 5× 30028 → arrasta 3 para o Ferreiro (contador 3/5) → arrasta uma
pilha de 4 (contador 5/5, fica 1 no inventário) → recebe a arma da classe. Variante: duas entregas
iguais no mesmo instante só descontam uma vez.

---

### M5 — A Pedra Caída

| Campo | Valor |
|---|---|
| Id | `sino_05` |
| Nível | mínimo 10, recomendado 10–12 |
| Pré-requisitos | M4 feita |
| Ensina | formar um grupo, destruir uma pedra Metin |
| NPCs | 20355 Capitão |
| Repetição | uma vez |

**Objetivo.** Destruir com um grupo a Metin do Combate que caiu nos campos.

**Passos.**

1. Clique no Capitão (20355): diálogo A. Se o jogador tiver nível < 10, diz
   `Ainda és verde para isto. Volta no nível 10.` e não avança.
2. Evento "entrou num grupo" (ou já está num grupo de 2 ou mais).
3. Kill 1× Metin do Combate (8002) com o grupo: conta para todos os membros do grupo no mesmo mapa a
   até 5 000 unidades da pedra quando ela é destruída e que tenham este passo ativo.
4. Clique no Capitão: diálogo B e recompensa.

**Diálogos.**

A. Capitão, passo 1:

```text
O Ferreiro tem razão. A pedra é uma Metin,
e uma Metin envenena tudo à volta dela.
Sozinho não lhe fazes mossa. Junta um grupo
de pelo menos duas pessoas e destruam-na.
Para convidar alguém, clica no jogador e
escolhe «Convidar» na janela do alvo.
```

B. Capitão, passo 4:

```text
Ouvi-a rebentar daqui. A terra já respira.
Leva isto, que bem o ganhaste.
Quando fores mais forte, volta. Quero ver
do que és capaz frente a outra pessoa.
```

**Recompensas (provisórias).** XP 15 000 (35 % do nível 11), 8 000 Yang e a armadura de nível 9 da
classe: Guerreiro 11210 Armadura de Ferro+0, Ninja 11410 Quimono Marfim+0, Sura 11610 Armadura
Tempestade+0, Xamã 11810 Robe Turquesa+0.

**Falha e repetição.** Sozinho a pedra não conta. Se o grupo se desfizer antes de a pedra cair, não
conta para ninguém. Com pouca gente online (beta fechado), o `producer` pode decidir aceitar 2 pedras
destruídas sozinho; fica como opção de configuração, desligada.

**O servidor valida.** O grupo tem 2 ou mais membros no momento da destruição; a distância de cada
membro à pedra; cada membro só conta uma vez.

**Cenário E2E.** Dois bots nível 10 com M4 feita → ambos clicam no 20355 → o bot A convida o B e o B
aceita → o teste põe uma 8002 ao lado → os dois atacam até ela cair → ambos estão no passo 4 → ambos
clicam no Capitão e recebem a armadura. Variante: um terceiro bot com M4 feita, fora do grupo, que
também bate na pedra, não avança.

---

### M6 — A Prova do Capitão

| Campo | Valor |
|---|---|
| Id | `sino_06` |
| Nível | mínimo 12, recomendado 12–16 |
| Pré-requisitos | M5 feita |
| Ensina | duelo com `/pvp`; caça a monstros mais fortes |
| NPCs | 20355 Capitão |
| Repetição | uma vez |

**Objetivo.** Acabar um duelo contra outro jogador e limpar o vale dos Lobos Cinza.

**Passos.**

1. Clique no Capitão: diálogo A.
2. Evento "fim de duelo" (QM-04, a partir do `PvpManager.Died`): um duelo acabado contra outro
   jogador de nível ≥ 10, ganho ou perdido.
3. Kill 20× Lobo Cinza (106). Contador "Lobos Cinza" 0/20. Os passos 2 e 3 fazem-se por qualquer
   ordem.
4. Clique no Capitão: diálogo B e recompensa.

**Diálogos.**

A. Capitão, passo 1:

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

B. Capitão, passo 4:

```text
Não caíste, ou caíste e levantaste-te.
É o que eu queria ver.
Vai ao Ferreiro: o badalo novo
já deve estar a arrefecer.
```

**Recompensas (provisórias).** XP 30 000 (30 % do nível 14), 12 000 Yang, 5× 70038 Capa de Bravura.

**Falha e repetição.** Conta um duelo por personagem. Um duelo cancelado ou que expira (o pedido do
`PvpManager` dura 10 minutos) não conta.

**O servidor valida.** O adversário não é uma personagem da mesma conta (comparar o id da conta) e
tem nível ≥ 10; o duelo acabou por morte de um dos dois dentro do duelo, não por saída; a missão só
dá a recompensa uma vez, por isso combinar duelos com um amigo não rende nada.

**Cenário E2E.** Dois bots nível 12 (contas diferentes), o A com M5 feita → A clica no 20355 → A
escreve `/pvp B`, B escreve `/pvp A` → o teste baixa a vida do B e o A acaba o duelo → A tem o passo 2
feito; B, que não tem a missão, nada → A abate 20 Lobos Cinza → clica no Capitão → recompensa.
Variante: duelo entre duas personagens da mesma conta não conta.

---

### M7 — O Sino Volta a Tocar

| Campo | Valor |
|---|---|
| Id | `sino_07` |
| Nível | mínimo 16, recomendado 16–20 |
| Pré-requisitos | M6 feita |
| Ensina | fecho da história; flag de servidor (contador por reino) |
| NPCs | 20016 Ferreiro, 20355 Capitão |
| Repetição | uma vez |

**Objetivo.** Levar o badalo novo ao Capitão, afastar os Lobos Alfa Cinza e voltar a tocar o sino.

**Passos.**

1. Clique no Ferreiro (20016): diálogo A. O badalo não é um item: fica como flag (`badalo_novo`).
2. Kill 15× Lobo Alfa Cinza (107). Contador "Lobos Alfa" 0/15.
3. Clique no Capitão: diálogo B, a mensagem ao mapa, diálogo C e recompensa.
4. Flag de servidor `sino_tocado_<reino>` mais 1 (QM-09). Abre a diária D1.

**Diálogos.**

A. Ferreiro, passo 1:

```text
Aqui está. Ainda quente, cuidado com os dedos.
Leva-o ao Capitão, mas olha: os Lobos Alfa
Cinza juntaram-se à saída da aldeia.
Sentem que o sino vai voltar a tocar.
Abate quinze antes que cheguem às casas.
```

B. Capitão, passo 3:

```text
É este. Pesa como deve pesar.
Afasta-te, que o sino é velho e o som é forte.
```

Mensagem a todos os jogadores do mapa (aviso, uma linha):
`O sino de {aldeia} voltou a tocar.` (`{aldeia}`: Yongan, Joan ou Pyungmoo, como no mapa do client.)

C. Capitão, depois do sino:

```text
Ouviste? Os lobos também ouviram.
A aldeia fica a dever-te. Eu também.
Volta ao anoitecer, quando quiseres:
há sempre uma ronda para fazer.
```

**Recompensas (provisórias).** XP 70 000 (32 % do nível 17), 25 000 Yang, 20× 27002 Poção
Vermelha(M), 10× 27005 Poção Azul(M).

**Falha e repetição.** Uma vez por personagem. A mensagem ao mapa sai uma vez por personagem; se
vários acabarem no mesmo minuto, o servidor junta-as numa só por minuto, para não encher o chat.

**O servidor valida.** Alcance ao Capitão; o limite de uma mensagem por minuto; a flag de servidor
soma sem corridas (no tick).

**Cenário E2E.** Bot nível 16 com M6 feita → clica no 20016 → abate 15 Lobos Alfa Cinza (`/mob 107`)
→ clica no 20355 → um segundo bot no mesmo mapa recebe a mensagem "O sino de … voltou a tocar." →
recompensa → a flag `sino_tocado_<reino>` subiu 1 → a D1 fica disponível.

---

### D1 — Ronda ao Anoitecer

| Campo | Valor |
|---|---|
| Id | `sino_d1` |
| Nível | mínimo 10, recomendado 10–20 |
| Pré-requisitos | M7 feita |
| Ensina | missões diárias |
| NPCs | 20355 Capitão |
| Repetição | diária; reinicia às 06:00 de Lisboa (03:00 de Brasília no horário de inverno de Portugal) |

**Objetivo.** Abater 30 monstros do nível do jogador à volta da aldeia, uma vez por dia.

**Passos.**

1. Clique no Capitão: diálogo A. O monstro é escolhido pelo nível no momento em que aceita:
   10–12 → 105 Lobo Alfa Azul; 13–15 → 106 Lobo Cinza; 16–20 → 107 Lobo Alfa Cinza. A 109 Javali
   Selvagem Rubro conta como alternativa nos 10–12.
2. Kill 30× desse monstro. Contador "Monstros" 0/30.
3. Clique no Capitão: diálogo B e recompensa. Guarda a data da conclusão.

**Diálogos.**

A. Capitão, aceitar:

```text
A ronda de hoje: trinta {monstro}.
Quando voltares, há Yang e poções para ti.
> 1. Aceito.
> 2. Hoje não.
```

B. Capitão, concluir: `Ronda feita. Amanhã há mais.`

C. Já feita hoje: `Já fizeste a ronda de hoje. Volta amanhã.`

**Recompensas (provisórias).** 5 % da XP que falta para o nível seguinte no nível atual, 2 000 Yang,
5× 27002 Poção Vermelha(M).

**Falha e repetição.** Aceitar e não acabar: o contador fica guardado até acabar, mesmo noutro dia, e
só conta como a ronda do dia em que acaba. Não se acumulam dias.

**O servidor valida.** A hora do reset é a do servidor, em `Europe/Lisbon` (QM-08); a data da última
conclusão é guardada, não um contador que o client possa repetir.

**Cenário E2E.** Bot com M7 feita → aceita a ronda → abate 30 → recebe a recompensa → clica outra vez
e recebe "Já fizeste a ronda de hoje" → o teste avança o `TimeProvider` para depois das 06:00 do dia
seguinte → a ronda volta a estar disponível.
