# Backlog

Estados: `por fazer` · `em curso` · `em revisão` · `feito`. Estimativa: S (≤1 dia), M (2–3 dias), L (1 semana).

## Sprint 0 — "Compila, testa e mede" (objetivo: build verde + primeira linha de base)

| ID | Título | Dono | Est. | Critério de aceitação | Estado |
|---|---|---|---|---|---|
| S0-01 | Compilar o branch `merge/upstream-2026-12` e corrigir os erros do merge | tech-lead | M | `dotnet build -warnaserror` e `dotnet test` verdes; nenhuma funcionalidade do fork perdida (lista no commit do merge) | em curso: build verde e testes sem Docker verdes (`19d20753`); faltam os 25 testes com Testcontainers, que precisam de Docker (MySQL/PostgreSQL/Redis) |
| S0-02 | Confirmar no client real: login, inventário (4 páginas + equipamento), skills/affects, party, whisper, target com HP | client-engineer | S | Checklist em `docs/qa/` com screenshots | por fazer |
| S0-03 | Ativar GitHub Actions no fork e pôr o pipeline a correr em PRs e em branches `merge/**` | devops-sre | S | Pipeline verde no PR do merge | por fazer |
| S0-04 | Biblioteca `Tools/QuantumCore.HeadlessClient`: handshake, auth com XTEA, token login, seleção, entrar no jogo, ping | protocol-engineer | L | Um bot entra no jogo contra o `Single` local | por fazer |
| S0-05 | Projeto `Tests/E2E` com host de servidor isolado (SQLite temporário, cache em memória, portas aleatórias) | qa-automation | M | Cenário "login completo" verde, em paralelo, sem Docker | por fazer |
| S0-06 | Ferramenta `Tools/QuantumCore.LoadTest` e linha de base com 50/100/250 bots | qa-performance | M | Relatório em `docs/qa/desempenho-*.md` com tick p99, desligamentos e erros | por fazer |
| S0-07 | Decidir o merge para `main` após S0-01..S0-03 | tech-lead | S | PR revisto pelo `code-reviewer` e aprovado pelo Hélder | por fazer |

## Sprint 1 — "Sem corridas" (ADR-001 passos 1 e 2)

| ID | Título | Dono | Est. | Critério de aceitação | Estado |
|---|---|---|---|---|---|
| S1-01 | Fila de entrada por ligação (`Channel<T>` limitado) e execução dos handlers dentro do tick | server-core-engineer | L | Nenhum handler corre fora da thread de simulação (assert em debug); cenário "250 bots a entrar e sair do campo de visão 30 min" sem desligamentos | por fazer |
| S1-02 | Remover `.Wait()`/`.Result`/`GetResult()` de `PlayerEntity`, `World` e plugins | server-core-engineer | M | `grep` limpo em `World/`; teste de arquitetura que falha se voltarem | por fazer |
| S1-03 | Persistência write-behind (snapshots + gravação em lote + flush no shutdown) | persistence-engineer | L | Matar o processo a meio de 10 000 operações não perde mais que o último lote; nenhum dupe | por fazer |
| S1-04 | Cenários E2E: movimento chega aos vizinhos, ataque dá dano e XP, drop/pickup, reconectar mantém estado | qa-automation | M | 4 cenários verdes no CI | por fazer |
| S1-05 | Validação de movimento no servidor (distância máxima por tempo, atributos de bloqueio) | security-engineer | M | Bot "speed hack" corrigido/desligado; bot normal sem falsos positivos em 1 h | por fazer |

## Sprint 2 — "Rápido" (ADR-001 passos 3 a 5)

| ID | Título | Dono | Est. | Critério | Estado |
|---|---|---|---|---|---|
| S2-01 | Envio em lote por tick e fim da thread de envio por ligação | server-core-engineer | M | Bytes/CPU por jogador medidos antes e depois | por fazer |
| S2-02 | Dicionário por VID e sectree; IA e regen só perto de jogadores; tick a 25 Hz configurável | server-core-engineer | L | 500 bots, tick p99 < 20 ms | por fazer |
| S2-03 | Despacho de pacotes gerado (sem reflection por pacote) | protocol-engineer | M | Benchmark de despacho; zero alocações por pacote | por fazer |
| S2-04 | Validação de ataque (alcance, cadência por arma/classe) e de cooldowns | security-engineer | M | Bots batoteiros apanhados; normais não | por fazer |

## Depois (por especificar)
- Specs da Fase 2 pelo `game-designer`, começando por trocas, lojas privadas e melhorar itens.
- Painel de GM e logs de auditoria (Fase 3).
