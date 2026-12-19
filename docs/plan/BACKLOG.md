# Backlog

Estados: `por fazer` · `em curso` · `em revisão` · `feito`. Estimativa: S (≤1 dia), M (2–3 dias), L (1 semana).

## Sprint 0 — "Compila, testa e mede" (objetivo: build verde + primeira linha de base)

| ID | Título | Dono | Est. | Critério de aceitação | Estado |
|---|---|---|---|---|---|
| S0-01 | Compilar o branch `merge/upstream-2026-12` e corrigir os erros do merge | tech-lead | M | `dotnet build -warnaserror` e `dotnet test` verdes; nenhuma funcionalidade do fork perdida (lista no commit do merge) | em revisão: build `-warnaserror` verde e 240/240 testes verdes com Docker (19 dez. 2026). `CreateCharacterAsync` corrigido: o teste esperava `BodyPart = 0`, mas o fork grava a aparência (`a1c795a0`) |
| S0-02 | Confirmar no client real: login, inventário (4 páginas + equipamento), skills/affects, party, whisper, target com HP, aparência ao tirar a armadura | client-engineer | S | Checklist em `docs/qa/` com screenshots. Atenção: no upstream a party (#244) está aberta e o whisper por marcar (#98); confirmar se o fork os tem mesmo. Ao tirar a armadura, `PlayerEntity` põe `BodyPart = 0` e perde a aparência | por fazer. Inclui **captura de tráfego do client real** para decidir Attack (8 vs 48 bytes), AttackBroadcast 0xDC, HackCheck (256) e preço do ShopItem (4 bytes): ver `docs/qa/validacao-ulthar-v2.md` |
| S0-03 | Ativar GitHub Actions no fork e pôr o pipeline a correr em PRs e em branches `merge/**` | devops-sre | S | Pipeline verde no PR do merge | em revisão: Actions ativo; o pipeline corre em push para `main`/`merge/**` e em PRs, 240/240 testes verdes no CI (run 50527896031). Build com `-warnaserror` e caminho de publish em `net11.0`. Falta o PR do merge (S0-07) |
| S0-04 | Biblioteca `Tools/QuantumCore.HeadlessClient`: handshake, auth com XTEA, token login, seleção, entrar no jogo, ping | protocol-engineer | L | Um bot entra no jogo contra o `Single` local | por fazer |
| S0-05 | Projeto `Tests/E2E` com host de servidor isolado (SQLite temporário, cache em memória, portas aleatórias) | qa-automation | M | Cenário "login completo" verde, em paralelo, sem Docker | por fazer |
| S0-06 | Ferramenta `Tools/QuantumCore.LoadTest` e linha de base com 50/100/250 bots | qa-performance | M | Relatório em `docs/qa/desempenho-*.md` com tick p99, desligamentos e erros | por fazer |
| S0-07 | Decidir o merge para `main` após S0-01..S0-03 | tech-lead | S | PR revisto pelo `code-reviewer` e aprovado pelo Hélder | em curso: PR #1 aberto; revisto pelo `code-reviewer` e pelo `security-engineer` (sem regressões do merge); corrigidos party Pid/Vid, kick entre parties, `/stat`, convite de guilda entre impérios e convite de party por VID. Falta a aprovação do Hélder |
| S0-08 | Matriz de cenários E2E de segurança (inspirada nos testes `*Security` do open-mt2): replay de login, sessão duplicada, pickup idempotente, flood de chat, drop parcial persistido, header desconhecido | qa-automation | M | Matriz em `docs/qa/` com o resultado esperado de cada cenário; os cenários entram no `Tests/E2E` (S0-05) à medida que o client headless os suportar | feito: `docs/qa/matriz-seguranca-e2e.md` com 53 cenários (SEC-01 a SEC-52, o SEC-14 partido em 14a/14b): 20 devem passar já, 33 falham até um item (22 com item no BACKLOG, entre eles o S1-12 para o SEC-23 e o SEC-52; 11 com as propostas P-A a P-D e P-F a P-H, para o `producer` atribuir) |
| S0-09 | Testes de bytes dos pacotes do fork com os tamanhos do original (`docs/qa/validacao-ulthar-v2.md`): SyncPosition, Affect*, Party*, Pvp, ItemDestroy, FlyTargeting, HackCheck, Shoot, TargetInfoLoad, ShopItem | protocol-engineer | M | Um teste por pacote em `Tests/Core.Tests` com o tamanho esperado; o teste do ShopItem deixa de ser tautológico | em curso: `Tests/Core.Tests/OriginalPacketSizeTests.cs` (PR #3) com 27 testes para 26 tipos de pacote (o PartyParameter tem dois testes, entrada e saída), todos verdes, nenhum saltado. Cada teste verifica o tamanho total, o header, o sub-header e a presença do byte de sequência nos CG, comparados com literais do original, e o offset dos campos; os CG também são lidos de volta. Falta HackCheck e ShopItem, que ficam para depois da captura do client real (S0-02); Attack e AttackBroadcast idem |

## Sprint 1 — "Sem corridas" (ADR-001 passos 1 e 2)

| ID | Título | Dono | Est. | Critério de aceitação | Estado |
|---|---|---|---|---|---|
| S1-01 | Fila de entrada por ligação (`Channel<T>` limitado) e execução dos handlers dentro do tick | server-core-engineer | L | Nenhum handler corre fora da thread de simulação (assert em debug); cenário "250 bots a entrar e sair do campo de visão 30 min" sem desligamentos | por fazer |
| S1-02 | Remover `.Wait()`/`.Result`/`GetResult()` de `PlayerEntity`, `World` e plugins | server-core-engineer | M | `grep` limpo em `World/`; teste de arquitetura que falha se voltarem | por fazer |
| S1-03 | Persistência write-behind (snapshots + gravação em lote + flush no shutdown) | persistence-engineer | L | Matar o processo a meio de 10 000 operações não perde mais que o último lote; nenhum dupe | por fazer |
| S1-04 | Cenários E2E: movimento chega aos vizinhos, ataque dá dano e XP, drop/pickup, reconectar mantém estado | qa-automation | M | 4 cenários verdes no CI | por fazer |
| S1-05 | Validação de movimento no servidor (distância máxima por tempo, atributos de bloqueio) | security-engineer | M | Bot "speed hack" corrigido/desligado; bot normal sem falsos positivos em 1 h | por fazer |
| S1-06 | Limite do buffer de receção por ligação e política para pacotes desconhecidos/não implementados (descartar e resincronizar em vez de fechar; exceção num handler não derruba a ligação) | protocol-engineer | S | Teste: buffer acima do limite fecha a ligação; header desconhecido é registado e a ligação continua; exceção num handler é registada e a ligação continua | por fazer |
| S1-07 | Propor o ADR-001 ao upstream (discussão nas issues #385/#399) antes de implementar o S1-01 | tech-lead | S | Comentário publicado (com aprovação do Hélder) e resposta do maintainer registada no ADR | por fazer |
| S1-08 | Avaliador de fórmulas de skill como o original: `k` = potência do nível / 100 (tabela do locale), variáveis do jogador (lv, iq, str, dex, con, atk, def, maxhp...), parênteses, decimais e funções; resultado truncado | gameplay-engineer | M | Testes por tabela com Berserk, Aura da Espada e Hosin a dar os valores do original (`validacao-ulthar-v2.md`) | em revisão |
| S1-09 | Skills: verificar e gastar SP (custo de grão-mestre), toggle, bónus de mestre, drenagem de SP por tick, cooldown ajustado pela velocidade de lançamento e sem cooldown quando o buff falha | gameplay-engineer | M | Testes: sem SP a skill falha; com SP gasta o custo certo; toggle desliga sem custo | por fazer |
| S1-10 | Party como o original: máximo 8, convite bloqueado entre impérios, nível ±30, dungeon e já em party; convite pendente expira em 10 s; dissolver quando o líder sai ou ficam 2; unlink ao desligar; `MemberIds` só alterado no tick ou com lock | gameplay-engineer | M | Testes por regra; desligar e voltar não deixa o jogador "preso" numa party | por fazer |
| S1-11 | `/pvp` com pedido e aceitação e estado no servidor (pedido, luta, vingança; expira após 10 min sem combate) | gameplay-engineer | S | Teste: um só `/pvp` não põe ninguém em luta; os dois `/pvp` sim | por fazer |
| S1-12 | Itens apagados/alterados pela instância e não pelo vnum (achado SEC-23 da matriz de segurança), e largar+apanhar a pilha inteira deixa o item na BD | persistence-engineer | S | Teste: largar uma pilha não apaga outras pilhas do mesmo item; largar a única pilha e apanhá-la deixa a linha na BD com o dono certo | feito: o drop apaga só a instância (por `Guid`, via `DestroyAsync`) e o item no chão passa a instância nova, que o pickup volta a inserir; removido o `DeletePlayerItemAsync` por vnum |

## Sprint 2 — "Rápido" (ADR-001 passos 3 a 5)

| ID | Título | Dono | Est. | Critério | Estado |
|---|---|---|---|---|---|
| S2-01 | Envio em lote por tick, coalescência por VID (só o último estado de cada entidade) e throttling de saída (upstream #363); fim da thread de envio por ligação | server-core-engineer | M | Bytes/CPU por jogador medidos antes e depois; o atraso no client deixa de crescer com o tempo de jogo | por fazer |
| S2-02 | Dicionário por VID e sectree; IA e regen só perto de jogadores; tick a 25 Hz configurável | server-core-engineer | L | 500 bots, tick p99 < 20 ms | por fazer |
| S2-03 | Despacho de pacotes gerado (sem reflection por pacote) | protocol-engineer | M | Benchmark de despacho; zero alocações por pacote | por fazer |
| S2-04 | Validação de ataque (alcance, cadência por arma/classe) e de cooldowns | security-engineer | M | Bots batoteiros apanhados; normais não | por fazer |
| S2-05 | Clamp dos pontos derivados na leitura (velocidade de ataque e de movimento, à maneira do `GetLimitPoint` original) | gameplay-engineer | S | Teste: velocidade acima do máximo não transborda o byte do pacote (caso open-mt2 #257) | por fazer |
| S2-06 | Pontos de estado como o original: máximo 90 por stat, sem limite de 10 por comando, bloqueado em transformação, `/stat-` com contador de resets | gameplay-engineer | S | Testes por regra | por fazer |
| S2-07 | Convites de guilda: expiram em 10 s; bloqueados por quest em curso, penalização de saída recente, guerra e guilda cheia | gameplay-engineer | S | Testes por condição | por fazer |
| S2-08 | Reenviar SyncPosition (GC 0x05) a quem está perto, como o original | server-core-engineer | S | Cenário E2E: knockback visto pelos vizinhos | por fazer |

## Depois (por especificar)
- Specs da Fase 2 pelo `game-designer`, começando por trocas, lojas privadas e melhorar itens.
- Painel de GM e logs de auditoria (Fase 3).
- Testes de fidelidade das fórmulas por tabela (dano, crítico, limites de stats, com valores do comportamento original) antes de começar a Fase 2.
- Skills `.claude` para os agentes (`add-packet`, `add-command`, `add-quest`), como as do open-mt2.
- Resto da revisão do PR #1 (pequenos, pré-existentes): `Warp` grava a posição antes de enviar o pacote; `GetPoint` sem `LogWarning` por ponto não implementado; chaves de cache `items:{id}:{window}` com o byte da janela; teste que fixa `Inventory.Size == CLIENT_EQUIPMENT_START`; validar `Position` em `GuildRankChange`; `NpcTranslationManager` carregado no arranque; aviso quando o `AdvertisedIpAddress` é inválido; convites de party sem auto-convite nem spam.
