# Itens propostos para o BACKLOG: missões

Do `quest-designer` para o `producer`. Os ids `QM-xx` (motor) e `QC-xx` (cadeia 01) são
provisórios: o `producer` dá os ids do sprint quando os puser no `docs/plan/BACKLOG.md`.
Estimativas: S ≤ 1 dia, M 2–3 dias, L 1 semana. O contexto está em `README.md` e o conteúdo das
missões em `cadeia-01-o-sino-da-aldeia.md`.

## Motor

| ID | Título | Dono | Est. | Critério de aceitação (com o cenário E2E) |
|---|---|---|---|---|
| QM-01 | Strings dos pacotes em CP1252 em vez de ASCII (`Libraries/QuantumCore.Protocol/SerializerExtensions.cs`), nos dois sentidos. Hoje não há validação dos caracteres dos nomes de personagem e de guild: com CP1252 passam a aceitar acentos, e o `security-engineer` decide se os limita a ASCII (nomes parecidos, como "Joao" e "João") | protocol-engineer | M | Teste de bytes em `Tests/Core.Tests`: `QuestScript` com "Missão" tem `4D 69 73 73 E3 6F`; `ChatIncoming` com "ação" lê-se bem; os testes de pacotes existentes continuam verdes. E2E: o bot recebe um `QuestScript` com "ç" e "ã" e lê-o igual ao enviado |
| QM-02 | Diálogo robusto: resposta fora do intervalo fecha o diálogo sem exceção; resposta > 250 é "continuar", como o original; `CurrentQuest` e a tarefa pendente limpam-se ao fechar, sair, morrer ou abrir outro diálogo; só um diálogo de cada vez; alcance ao NPC em cada clique e entrega; o `ItemGive` usa a contagem do servidor e a quest tira o item numa só operação | gameplay-engineer (com security-engineer) | M | Testes: `QuestAnswer` 7 numa escolha de 2 opções não rebenta e fecha a janela; 255 num `[NEXT]` continua; logout a meio de um `ChoiceAsync` não deixa a `PlayerEntity` presa (como o S1-23); entrega a 2 000 unidades ignorada. E2E: o bot abre um diálogo, envia uma resposta inválida e continua ligado |
| QM-03 | Estado persistente das quests: id estável por quest (`[Quest("sino_01")]`), estado com nome, flags inteiras por jogador e quest; tabela nova com migração nos três providers; carregado no `LoadAsync` do jogador e gravado pelo write-behind (S1-03). Substitui o `QuestState` vazio | gameplay-engineer (com persistence-engineer) | M | Testes: pôr estado e flag, novo contexto (relogin), lê-se igual; a gravação não corre no tick. E2E: o bot avança a M1 até ao passo 5 com 5 kills, sai, volta a entrar e o contador está em 5 |
| QM-04 | Eventos do motor, por jogador e com condição: `kill` (vnum do monstro, para o killer e para os membros do grupo no mesmo mapa a até N unidades), `login`, `logout`, `levelup`, `use` (usar item), `equip`, `shop_buy` (depois de o Yang ser debitado), `skill_up`, `duel_end` (do `PvpManager.Died`, com vencedor e perdedor), `party_join` | gameplay-engineer | M | Um teste por evento, com o que dispara e o que não dispara (ex.: kill de outro vnum não conta; compra recusada por falta de Yang não dispara). E2E: o bot abate um 101 e a quest de teste recebe o `kill` com o vnum certo; um membro do grupo ao lado também, um a 10 000 unidades não |
| QM-05 | Drops de missão: tabela por quest e passo (vnum do monstro, item, probabilidade, máximo); só cai para quem tem o passo ativo e com dono, como os outros drops. Fecha o `todo` de `MonsterEntity.Die` | gameplay-engineer | S | Testes: sem a missão a garra nunca cai; com a missão e a probabilidade a 100 % cai sempre; quando o jogador já tem as que precisa deixa de cair. E2E: o passo 2 da M4 com drop forçado |
| QM-06 | Cartas e janela de missões: pacote `QuestInfo` (GC 81, `packet_quest_info`) com começo/fim, título, contador e relógio; handler do `ScriptButton` (CG 66, `TPacketCGScriptButton`) que abre a carta (bit 31 = informação). Sem este handler o clique numa carta fecha a ligação | protocol-engineer (pacotes) e gameplay-engineer (API `SetTitle`, `SetCounter`, `SetClock`, `SendLetter`) | M | Testes de bytes contra as duas structs (regra 4), com cada combinação de flags. E2E: o bot recebe a carta da M1 no login, envia o `ScriptButton` com o índice dela, recebe o `QuestScript` com o texto e continua ligado |
| QM-07 | Setas e locais: `TargetCreate` (GC 125), `TargetUpdate` (GC 123) e `TargetDelete` (GC 124); evento "chegou ao local" (raio à volta de um ponto, verificado no movimento validado do servidor) | protocol-engineer e gameplay-engineer | M | O `client-engineer` confirma antes se o `BL_PRIVATESHOP_SEARCH_SYSTEM` está ligado no build (muda o tamanho do `TargetUpdate`). Testes de bytes das três structs. E2E: o bot recebe a seta da M1, anda até ao ponto e recebe o `TargetDelete` e o passo seguinte |
| QM-08 | Timers no tick: por jogador (cancelados no logout) e de servidor; hora de reset diário configurável (`Game:Quests:DailyResetTime`, 06:00 em `Europe/Lisbon` por omissão), com `TimeProvider` para os testes | gameplay-engineer | M | Depende do S1-60. Testes: timer de 5 s dispara uma vez; logout cancela-o; reset às 06:00 com o `TimeProvider` falso, também na mudança da hora de verão. E2E: o cenário da D1 |
| QM-09 | Flags de servidor e por reino (`game_flag`), com cache, gravação pelo write-behind e comando de GM `/eventflag <nome> [valor]` | gameplay-engineer | S | Testes: somar uma flag em 100 jogadores ao mesmo tempo dá 100; o valor sobrevive a reiniciar o servidor; jogador normal recebe "sem permissão" no comando. E2E: o passo 4 da M7 |
| QM-10 | Textos fora do código: um ficheiro por quest e por língua (por exemplo `data/quests/pt-PT/sino_01.json`), carregado no arranque, com aviso quando falta uma chave e verificação dos limites do `guia-de-escrita.md` (50 caracteres por linha, 28 no título, 16 no contador) | gameplay-engineer (o tech-lead decide o formato) | S | Testes: a quest mostra o texto do ficheiro; linha com 51 caracteres falha no arranque em desenvolvimento e avisa em produção; trocar o ficheiro não obriga a recompilar |
| QM-11 | Client headless para quests: ler `QuestScript` (texto e opções das tags) e `QuestInfo`; `AnswerAsync(opção)`, `ContinueAsync()`, `ClickLetterAsync(índice)`, `GiveItemAsync(npc, item)` | protocol-engineer (com qa-automation) | S | Testes em `Tests/HeadlessClient.Tests` com pacotes gravados. Pronto quando os cenários QC-xx se escrevem só com esta API |

Ordem sugerida: QM-01, QM-02, QM-10 e QM-11 já (não dependem de nada); QM-03 depois do S1-03; QM-04
e QM-05; QM-06 e QM-07 quando o client estiver confirmado; QM-08 depois do S1-60; QM-09.

Ficam de fora até alguém precisar: caixa de texto (`QuestInputString`, CG 30), confirmação
(`QuestConfirm`, CG 31 / GC 46), escolher item (`ScriptSelectItem`, CG 114) e o `NPCPosition`
(GC 115) do minimapa.

## Cadeia 01 — O Sino da Aldeia

Todos com dono `gameplay-engineer`; as recompensas acertam-se com o `balance-designer` antes do merge.
O critério de aceitação de cada um é o "Cenário E2E" da missão em `cadeia-01-o-sino-da-aldeia.md`,
a correr verde em `Tests/E2E`, mais os testes das validações da secção "O servidor valida".

| ID | Missão | Est. | Depende de | Critério de aceitação (resumo do E2E) |
|---|---|---|---|---|
| QC-01 | M1 Recém-Chegado (`sino_01`) | S | QM-01, QM-02, QM-03, QM-04, QM-10, QM-11 | Bot novo: Capitão → Guarda (5× 27001) → 10 Cães Selvagens → Guarda; XP +1 000, Yang +1 000. Sair a meio mantém o contador |
| QC-02 | M2 Bem Equipado (`sino_02`) | S | QC-01 | Compra uma 27001 no 9003, recebe e veste o elmo da classe no 9002; sem Yang o passo não avança |
| QC-03 | M3 Os Dois Caminhos (`sino_03`) | S | QC-02 | Escolhe o caminho na 9006 (recebe `ChangeSkillGroup`), sobe uma habilidade, 15 Lobos; quem já usou `/skillgroup` não vê a escolha |
| QC-04 | M4 O Badalo Rachado (`sino_04`) | S | QC-03, QM-05 | Drop forçado de 30028, entregas de 3 e de 4 (fica 1), arma da classe; duas entregas no mesmo instante descontam uma vez |
| QC-05 | M5 A Pedra Caída (`sino_05`) | S | QC-04 | Dois bots em grupo destroem uma 8002 e avançam os dois; um terceiro fora do grupo não |
| QC-06 | M6 A Prova do Capitão (`sino_06`) | S | QC-05 | Duelo `/pvp` acabado entre contas diferentes conta; entre personagens da mesma conta não; 20 Lobos Cinza |
| QC-07 | M7 O Sino Volta a Tocar (`sino_07`) | S | QC-06, QM-09 | 15 Lobos Alfa Cinza; outro bot no mapa recebe a mensagem do sino; a flag do reino sobe 1 |
| QC-08 | D1 Ronda ao Anoitecer (`sino_d1`) | S | QC-07, QM-08 | Ronda feita uma vez por dia; com o `TimeProvider` depois das 06:00 de Lisboa volta a estar disponível |
| QC-09 | Cartas e setas na cadeia toda | S | QC-01 a QC-08, QM-06, QM-07 | Cada passo mostra a carta com o título e o contador certos e a seta no NPC da aldeia do jogador, nos três mapas |

QC-01 a QC-08 funcionam sem cartas nem setas (indicações por mensagem no chat); o QC-09 junta-as
quando o QM-06 e o QM-07 estiverem feitos.
