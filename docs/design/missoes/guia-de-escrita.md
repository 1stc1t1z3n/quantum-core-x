# Guia de escrita de missões

Para quem escreve quests do QuantumCore PT (`quest-designer`) e para quem as implementa
(`gameplay-engineer`). Todo o texto é original (regra 9 do `CLAUDE.md`): não se copiam falas, nomes
de quests nem scripts do original, nem traduzidos. Pode dizer-se numa spec que o original tem uma
missão parecida, sem a citar.

## 1. Tom

- **PT-PT, por "tu".** O locale português oficial do Metin2 trata o jogador por tu ("Ganhaste
  %d Yang.") e é o que os jogadores conhecem. Os NPCs mais velhos ou de patente podem usar "vós" ou
  um tom mais formal numa fala ou outra, para dar cor, sem passar a "você".
- Fantasia oriental sóbria, sem humor de internet nem referências ao mundo real. Os NPCs falam como
  gente de aldeia: frases curtas, concretas, com um pormenor do sítio onde estão.
- Cada fala diz uma coisa. A ordem que o jogador tem de seguir aparece na última linha da página.
- Nada de "Olá, aventureiro!" em todas as missões. Quem fala já conhece o jogador do passo anterior.
- Ortografia do Acordo de 1990 no texto novo ("atual", "direção"). **Os nomes de itens, monstros e
  NPCs escrevem-se como o client os mostra**, mesmo na ortografia antiga ("Pêlo de Lobo").

## 2. Vocabulário

Termos que os jogadores lusófonos já usam e que mantemos tal e qual: **Yang**, **Metin** (pedra
Metin), **Reino** (Shinsoo, Chunjo, Jinno), **Guild**, **Biólogo**, **Grupo** (party), **Duelo**,
**Habilidade**, **Grão-Mestre**, **Poção Vermelha / Azul**, **Armazém**, **Pedra de Espírito**,
**Dungeon** (ou "masmorra" no texto narrativo), **XP** só nas recompensas ("Experiência" no texto).

| Evita (PT-BR ou calão) | Usa (PT-PT) |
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

"Quest" e "drop" podem aparecer nos documentos de design e no Discord; no jogo, não.

Os brasileiros leem PT-PT sem dificuldade, desde que se evitem os termos que só se usam em Portugal
sem necessidade ("bué", "fixe", "miúdo" no sentido de criança). Quando houver PT-BR no futuro, é
outro ficheiro de textos (ver QM-10), não uma mistura.

## 3. Comprimento das falas

O client não parte as linhas sozinho: cada linha acaba onde o servidor põe `[ENTER]` (no nosso
motor, cada chamada a `Text(...)`). Medimos as falas do original em inglês: mediana de 43
caracteres por linha, 90 % até 49, 99 % até 60. O português ocupa mais espaço do que o inglês.

| Coisa | Limite | Porquê |
|---|---|---|
| Linha de diálogo | **até 50 caracteres**, de preferência 45 | Cabe na largura da janela normal sem cortar |
| Linhas por página | **até 6**, depois `[NEXT]` | A janela mostra o resto com barra de scroll, e ninguém a usa |
| Páginas por conversa | até 3; 4 só na conversa que abre ou fecha a cadeia | O jogador quer jogar |
| Opção de escolha | até 30 caracteres, no máximo 5 opções | Os botões são estreitos |
| Título da missão (carta) | **até 28 caracteres** | O `QuestInfo` tem 31 bytes; o client trata 28 como máximo útil |
| Nome do contador ou do relógio | **até 16 caracteres** | 17 bytes no `QuestInfo` |
| Nome de um alvo (seta) | até 32 caracteres | 33 bytes no `TargetCreate` |

Caracteres: só os da página de código **1252** (letras acentuadas portuguesas, "ç", "«»", "…" e "–"
cabem). Nada de emoji. Não usar `[`, `]`, `;` nem `|` no texto: são as marcas das tags e das escolhas
(o motor faz `Debug.Assert` contra `;` e `|` nas opções). Até haver o QM-01, os acentos chegam como
"?": as specs escrevem-se com acentos na mesma.

As cores (`[COLOR]`) só para o nome de um item ou de um sítio, nunca para frases inteiras.

## 4. Formato de uma spec

Cada missão tem uma secção com estes campos, por esta ordem. Uma cadeia vive num ficheiro
(`cadeia-NN-<nome>.md`); uma missão solta, em `<nome>.md`.

```markdown
### M<n> — <Título (≤ 28)>

| Campo | Valor |
|---|---|
| Id | `<id estável, ex.: sino_03>` |
| Nível | mínimo e recomendado |
| Pré-requisitos | missões anteriores, classe, reino, itens |
| Ensina | o sistema do jogo que o jogador aprende |
| NPCs | vnum, nome no client e mapa |
| Repetição | uma vez / diária / semanal |

**Objetivo.** Uma frase, do ponto de vista do jogador.

**Passos.** Lista numerada. Cada passo diz o evento que o faz avançar (clique no NPC, kill, entrega,
local, nível…) e o que aparece na carta (título, contador).

**Diálogos.** Blocos de texto, uma linha por linha do client. `[NEXT]` separa páginas; as escolhas
escrevem-se `> 1. texto`. Indicar quem fala. A última opção de uma escolha é sempre a neutra (por
exemplo "Agora não"), porque é essa que o Esc escolhe.

**Recompensas (provisórias).** XP, Yang e itens (vnum e nome no client), por classe quando for o
caso. O `balance-designer` acerta os números.

**Falha e repetição.** O que acontece se o jogador morre, sai, perde o item, tem o inventário cheio
ou faz os passos fora de ordem.

**O servidor valida.** Distância ao NPC, itens e contagens, quem conta para o kill, limites.

**Cenário E2E.** O teste headless que prova a missão, em passos (`docs/plan/TESTES-HEADLESS.md`).
```

Regras para as recompensas:

- A XP escreve-se também como percentagem da XP que falta para o nível seguinte, no nível
  recomendado (tabela clássica: nível 1 → 300, 5 → 4 300, 10 → 33 000, 15 → 130 000, 19 → 365 000).
- Itens só se o client os tiver e o jogador os puder usar no nível em que os recebe.
- Nada de itens da loja (anéis de XP, elixires premium): o ROADMAP promete "loja sem poder".
- Inventário cheio: a missão não acaba e o NPC diz porquê. Nunca se perde a recompensa.
