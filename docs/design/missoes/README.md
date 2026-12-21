# Missões: estado do sistema

Dono: `quest-designer`. Última revisão: 20 dez. 2026, contra o `main` em `origin/main`.

Ficheiros desta pasta:

- `README.md` (este): o que o motor de quests faz hoje, o que o client espera e o que falta.
- `guia-de-escrita.md`: tom, vocabulário PT-PT, tamanho das falas e o formato de uma spec.
- `cadeia-01-o-sino-da-aldeia.md`: primeira cadeia de missões original, níveis 1 a 20.
- `itens-para-o-producer.md`: os itens propostos para o BACKLOG (motor e missões).
- `estado-persistente.md`: o estado das missões (QM-03): API, limites, gravação e recompensa tudo-ou-nada.

## 1. O motor que temos

As quests são **classes C#** compiladas no `Game.Server`. Não há Lua nem ficheiros de dados de quests.

| Peça | Onde | O que faz |
|---|---|---|
| `IQuest`, `IQuestManager` | `CorePluginAPI/IQuest.cs`, `IQuestManager.cs` | Contrato: `Init()`, `Answer(byte)`, `InitializePlayer`, `RegisterQuest` |
| `QuestManager` | `Game.Server/Quest/QuestManager.cs` | No arranque procura as classes com `[Quest]`. Quando um jogador carrega, cria uma instância de cada uma (`player.Quests[nomeDaClasse]`) e chama `Init()` |
| `Quest` (base) | `Game.Server/Quest/Quest.cs` | API do diálogo: `Text`, `Next`, `ChoiceAsync`, `Done`, `SetSkin`; regista eventos de NPC por jogador (`RegisterNpcClickEvent`, `RegisterNpcGiveEvent`) |
| `GameEventManager` | `Game.Server/GameEventManager.cs` | Junta os eventos partilhados (lojas, registados no arranque em `World.cs`) com os da quest do jogador. Com mais de um evento no mesmo NPC mostra uma escolha (`InternalQuest.SelectQuestAsync`) |
| `InternalQuest` | `Game.Server/Quest/InternalQuest.cs` | A única quest com `[Quest]`: serve para o menu "qual destas conversas?" |
| `TestQuest` | `Game.Server/Quest/TestQuest.cs` | Exemplo sem `[Quest]` (NPC 20354 e 20016). Só corre se for registada à mão |
| `LevelUpQuest`, `QuestState` | `Game.Server/Quest/LevelUpQuest.cs`, `CorePluginAPI/Core/Models/QuestState.cs` | Classes vazias |
| Pacotes | `Libraries/QuantumCore.Protocol/Packets/Game/Quest/` | `QuestScript` (GC 0x2D) e `QuestAnswer` (CG 0x1D) |
| Testes | `Tests/Game.Tests/QuestEventTests.cs` | Loads concorrentes não escrevem os eventos partilhados e o jogador não fica preso depois do logout (S1-23) |

Como corre um diálogo hoje: o client clica num NPC (`ClickNpc`, CG 0x1A) → `ClickNpcHandler` →
`GameEventManager.OnNpcClickAsync(vnum)` → callback da quest → `Text(...)` vai juntando linhas com
`[ENTER]`, e `Next()` ou `ChoiceAsync(...)` envia o `QuestScript` e espera (com um
`TaskCompletionSource`) pelo `QuestAnswer`, que o `QuestAnswerHandler` passa a `player.CurrentQuest`.
Entregar um item é igual, por `ItemGive` (CG 0x53) → `OnNpcGiveAsync`.

As recompensas não têm API própria, mas o que é preciso já existe: `player.AddPoint(EPoint.EXPERIENCE, n)`,
`player.AddPoint(EPoint.GOLD, n)`, `IItemManager.CreateItem(proto, count)` e `player.Inventory.PlaceItemAsync(item)`.
Para escolher o caminho de skills há `PlayerSkills.SetSkillGroup` (o jogador também o faz com `/skillgroup`).

### O que suporta e o que falta, por tipo de quest

| O que uma quest típica do Metin2 precisa | Hoje | Notas |
|---|---|---|
| Diálogo com páginas e escolhas | **sim** | `Text`/`Next`/`ChoiceAsync`. Falta validar a resposta: uma resposta fora do intervalo rebenta em `events[selected]` e o `QuestAnswer` com valor > 250 (o "continuar" do original) só é tratado se for 254 |
| Clicar num NPC, entregar-lhe um item | **sim** | Por vnum do NPC. O `ItemGiveHandler` não verifica o alcance nem a contagem e não tira o item: cada quest tem de o fazer à mão |
| Condições de nível, classe e reino | **sim**, em C# | O `condition` do evento recebe o `IPlayerEntity` (nível, job, reino) |
| Guardar o estado (passo em que vai, contadores) | **sim** (QM-03) | `[Quest("id")]` e `State` (nome e flags), gravados pelo write-behind; ver `estado-persistente.md` |
| Flags por jogador | **sim** (QM-03) | `State.GetFlag`, `SetFlag`, `AddFlag`: até 64 por missão e 256 por jogador |
| Flags de servidor (event flags) e por reino | **não** | Sem tabela, sem comando de GM |
| Kill X de Y | **não** | `MonsterEntity.Die` não avisa ninguém; tem um `todo` para os drops de quest |
| Drop exclusivo de missão | **não** | O mesmo `todo` |
| Ir a um local | **não** | Não há evento de área nem seta no mapa (`TargetCreate`) |
| Carta de missão e janela de missões (título, contador, relógio) | **não** | Falta o `QuestInfo` (GC 81) e o `ScriptButton` (CG 66). **Sem o handler do CG 66, o clique numa carta fecha a ligação** (header desconhecido, como o original) |
| Eventos de login, logout e subida de nível | **não** | Só existe o `Init()` no load. `LevelUpQuest` está vazia |
| Usar item, equipar, comprar na loja, subir skill, fim de duelo, entrar num grupo | **não** | Não há eventos para nada disto |
| Timers (por jogador e de servidor) | **não** | Nada corre no tick para as quests |
| Missões diárias e semanais | **não** | Precisam de estado guardado e de uma hora de reset |
| Eventos de servidor (hora feliz, OX, drops de evento) | **não** | Precisam das flags de servidor e dos timers |
| Texto com acentos | **não** | O serializador escreve as strings em ASCII (`Libraries/QuantumCore.Protocol/SerializerExtensions.cs`): "Missão" chega ao client como "Miss?o". O client europeu usa a página de código 1252 |
| Caixa de texto, confirmação, escolher item do inventário | **não** | `QuestInputString` (CG 30), `QuestConfirm` (CG 31 / GC 46), `ScriptSelectItem` (CG 114). A cadeia 01 não precisa delas |

Riscos a ter em conta:

- O callback do diálogo continua na thread que completa o `TaskCompletionSource`. Com o S1-60 os
  handlers passam a correr no tick, e as quests também: o código de uma quest não pode fazer I/O
  bloqueante. As recompensas passam pelo inventário e pelos pontos, que já usam o write-behind (S1-03).
- `CurrentQuest` não é limpo quando o jogador fecha a janela, sai ou abre outro diálogo. A tarefa à
  espera fica pendurada até ao próximo `ChoiceAsync` a cancelar.
- O nome da quest é o `FullName` da classe. Se guardarmos o estado por esse nome, mudar o namespace
  perde o progresso: o estado deve guardar-se com um id estável (por exemplo `[Quest("sino_01")]`).

### Como o original faz (só como referência)

O original (`questmanager.cpp`, `questlua*.cpp`, ficheiros `.quest`) compila cada quest para Lua, como
uma máquina de estados: `quest X begin`, `state Y begin`, `when <evento> with <condição> begin`.
Os eventos mais usados nas quests do Ulthar (contagem nossa das pastas `default`, `dungeon` e `guild`):
`kill`, `letter`, `button`/`info`, `target.arrive`, `login`, `use`, `chat` (escolha no menu do NPC),
`take` (entregar item), `click`, `enter`, `levelup`, `logout`. O estado de cada jogador fica em
flags (`pc.setqf`, `pc.getqf`) e o do servidor em event flags (`game.set_event_flag`).

Não vamos copiar o formato nem o motor Lua. A proposta é manter as quests em C#, com o mesmo conjunto
de eventos e um estado com nome e flags, e pôr os **textos** fora do código (ver o item QM-10).

## 2. O que o client espera

Structs do client do Ulthar SF v2 (`client_src/source/UserInterface/Packet.h`) e do servidor original
(`server_src/src/game/src/packet.h`). Os campos estão descritos por palavras; nada de código copiado.
Headers em decimal (hexadecimal entre parênteses).

| Header | Sentido | Struct C++ | Campos | Temos? |
|---|---|---|---|---|
| 45 (0x2D) | GC | `TPacketGCScript` (`packet_script`) | header; tamanho total do pacote (2 bytes, inclui os 6 do cabeçalho); skin (1 byte: 0 sem janela, 1 normal, 4 pergaminho, 5 cinemático); tamanho do texto (2 bytes); depois o texto do script com as tags. O client lê o texto pelo tamanho total e ignora o tamanho do texto | sim (`QuestScript`); o `SourceSize` nunca é preenchido, mas o client não o usa |
| 29 (0x1D) | CG | `TPacketCGScriptAnswer` | header; resposta (1 byte): índice da opção a começar em 0; acima de 250 quer dizer "continuar" (botão do `[NEXT]`) | sim (`QuestAnswer`) |
| 66 (0x42) | CG | `TPacketCGScriptButton` | header; índice (4 bytes): com o bit 31 ligado é um pedido de informação da carta, sem ele é o clique na carta; durante uma confirmação é o timeout | **não** |
| 81 (0x51) | GC | `TPacketGCQuestInfo` (`packet_quest_info`) | header; tamanho (2 bytes); índice da quest (2 bytes); flags (1 byte) a dizer que blocos vêm a seguir, por esta ordem: começo/fim (1 byte: 1 cria a carta, 0 apaga-a), título (31 bytes, o client trata 28 como máximo útil), nome do relógio (17 bytes), valor do relógio (4 bytes, segundos), nome do contador (17 bytes), valor do contador (4 bytes), ficheiro do ícone (25 bytes). Sem o bloco de começo/fim é uma atualização | **não** |
| 125 (0x7D) | GC | `TPacketGCTargetCreate` (no client `TPacketGCTargetCreateNew`) | header; id do alvo (4 bytes); nome (33 bytes); VID da entidade (4 bytes); tipo (1 byte: 1 local, 2 personagem). Põe a seta e o marcador no minimapa | **não** |
| 123 (0x7B) | GC | `TPacketGCTargetUpdate` | header; id; x; y (4 bytes cada). **O client do Ulthar junta um booleano quando o `BL_PRIVATESHOP_SEARCH_SYSTEM` está ligado**: o `client-engineer` confirma no build (S0-10) antes de o implementarmos | **não** |
| 124 (0x7C) | GC | `TPacketGCTargetDelete` | header; id do alvo (4 bytes) | **não** |
| 115 (0x73) | GC | `TPacketGCNPCPosition` | header; tamanho; número de entradas; e por entrada: tipo (1 byte), nome (25 bytes), x, y. Os NPCs no minimapa grande; não é só das quests, mas ajuda a encontrá-los | **não** |
| 30 (0x1E) | CG | `TPacketCGQuestInputString` | header; texto (65 bytes) | não (não é preciso já) |
| 31 (0x1F) / 46 (0x2E) | CG / GC | `TPacketCGQuestConfirm` / `TPacketGCQuestConfirm` | CG: header, resposta (1 byte), PID de quem pediu (4 bytes). GC: header, mensagem (65 bytes), timeout (4 bytes), PID (4 bytes) | não (não é preciso já) |
| 114 (0x72) | CG | `TPacketCGScriptSelectItem` | header; seleção (4 bytes) | não (não é preciso já) |
| 26 (0x1A) | CG | `TPacketCGOnClick` | header; VID clicado | sim (`ClickNpc`) |
| 83 (0x53) | CG | `TPacketCGGiveItem` | header; VID do NPC; posição do item (janela e célula); contagem (1 byte) | sim (`ItemGive`) |

Tags do texto do script que o client entende (`PythonEventManager.cpp`): `[ENTER]`, `[NEXT]`, `[DONE]`,
`[QUESTION 1;texto|2;texto]`, `[DELAY]`, `[COLOR]`, `[WAIT]`, `[CLEAR]`, `[IMAGE]`, `[LETTER]`,
`[INPUT]`, `[SELECT_ITEM]`, `[WINDOW_SIZE]`, `[TEXT_HORIZONTAL_ALIGN_CENTER]`, entre outras.
**O client não parte as linhas sozinho**: cada linha acaba onde o servidor põe `[ENTER]`. Daí os
limites do `guia-de-escrita.md`.

## 3. O que falta

Por ordem de dependência. As estimativas seguem o BACKLOG (S ≤ 1 dia, M 2–3 dias, L 1 semana). O
detalhe e os critérios de aceitação estão em `itens-para-o-producer.md`.

| ID proposto | Peça | Dono | Est. | Precisa de |
|---|---|---|---|---|
| QM-01 | Texto com acentos: strings dos pacotes em CP1252 | protocol-engineer | M | — |
| QM-02 | Diálogo robusto: validar respostas, fechar e limpar o diálogo, alcance e entrega de item validados | gameplay-engineer (com security-engineer) | M | — |
| QM-03 | Estado persistente: estado com nome e flags por jogador e por quest, guardados na BD | gameplay-engineer (com persistence-engineer) | M | S1-03 |
| QM-04 | Eventos do motor: kill (com grupo), login, logout, levelup, usar e equipar item, comprar na loja, subir skill, fim de duelo, entrar num grupo | gameplay-engineer | M | — |
| QM-05 | Drops de missão | gameplay-engineer | S | QM-03, QM-04 |
| QM-06 | Cartas e janela de missões: `QuestInfo` (GC 81) e `ScriptButton` (CG 66) | protocol-engineer (pacotes) e gameplay-engineer (API) | M | QM-03 |
| QM-07 | Setas e locais: `TargetCreate/Update/Delete` e o evento "chegou ao local" | protocol-engineer e gameplay-engineer | M | confirmação do client (S0-10) |
| QM-08 | Timers por jogador e de servidor no tick; missões diárias com reset às 06:00 de Lisboa | gameplay-engineer | M | S1-60, QM-03 |
| QM-09 | Flags de servidor e por reino, com comando de GM | gameplay-engineer | S | QM-03 |
| QM-10 | Textos fora do código (um ficheiro por quest e por língua) e um id estável por quest | gameplay-engineer (decisão do tech-lead) | S | — |
| QM-11 | Client headless e E2E: ler `QuestScript`/`QuestInfo`, responder e clicar em cartas | protocol-engineer (com qa-automation) | S | QM-06 |

Somado: cerca de 3 semanas de trabalho do `gameplay-engineer` e 1 a 1,5 do `protocol-engineer`,
algumas em paralelo. Com QM-01 a QM-05 e QM-10 já se faz a cadeia 01 sem cartas nem setas (o
jogador fala com os NPCs pela ordem que o diálogo indica); QM-06 e QM-07 dão a experiência completa;
QM-08 e QM-09 são para as diárias e os eventos.
