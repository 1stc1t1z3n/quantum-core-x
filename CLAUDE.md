# QuantumCore (fork do Hélder) — instruções para o Claude Code

Servidor de Metin2 em C#/.NET, fork de MeikelLP/quantum-core-x. O objetivo é um servidor
para servidores privados que seja **mais rápido, mais estável e mais fácil de manter**
do que os servidores C++ derivados do source original, com foco em jogadores lusófonos,
sensação old-school e PvP exigente.

Lê primeiro: `docs/plan/ROADMAP.md`, `docs/plan/BACKLOG.md`, `docs/plan/ADR-001-modelo-de-execucao.md`
e `docs/plan/TESTES-HEADLESS.md`.

## Comandos

Tudo corre a partir de `src/` (o SDK vem de `src/global.json`, atualmente .NET 11):

```bash
dotnet build QuantumCore.slnx -warnaserror      # build; avisos novos não entram
dotnet test --solution QuantumCore.slnx         # testes unitários (Microsoft.Testing.Platform)
dotnet run --project Executables/Single         # auth+game num só processo, cache em memória
dotnet run AppHost/apphost.cs                   # Aspire: MySQL + Valkey + auth + game
```

Se `dotnet test --solution` não for aceite pela versão do SDK, usa `dotnet test QuantumCore.slnx`.

## Regras técnicas (não negociáveis)

1. **Uma só thread mexe no estado do mundo.** Mapas, entidades, inventários, HP, affects e
   party/guild em memória só são alterados dentro do tick. As ligações de rede apenas
   leem pacotes e põem-nos numa fila; o tick esvazia a fila. Ver ADR-001.
2. **Nada de `.Wait()`, `.Result`, `GetAwaiter().GetResult()` nem I/O dentro do tick.**
   Persistência e Redis vão para uma fila de escrita em segundo plano (write-behind).
3. **O servidor não confia no client.** Posição, velocidade, alcance de ataque, cooldowns,
   quantidades de itens e preços são validados no servidor.
4. **Compatibilidade com o client original:** qualquer alteração a um pacote exige um
   teste de serialização byte a byte em `Tests/Core.Tests` e uma nota no PR com a struct
   C++ correspondente (`TPacketGC...`/`TPacketCG...`).
5. **Sem alocações no caminho quente** (tick, broadcast, serialização): usa pools, `Span`,
   buffers reutilizados. Os benchmarks em `Game.Benchmarks` não podem regredir mais de 5 %.
6. **Testes obrigatórios:** cada correção de bug traz um teste que falhava antes; cada
   funcionalidade de jogo traz um cenário E2E headless (`docs/plan/TESTES-HEADLESS.md`).
7. **Estilo do upstream:** sufixo `Async` em métodos assíncronos, `ArgumentNullException.ThrowIfNull`
   em APIs públicas, pacotes em `src/Libraries/QuantumCore.Protocol/Packets` (namespace `QuantumCore.API.Packets`),
   helpers de envio em `CorePluginAPI/Extensions/PlayerExtensions.cs`.
8. **Logs:** nada de `JsonSerializer.Serialize` ou formatação cara em logs sem
   `logger.IsEnabled(...)`. Nunca registar passwords, tokens ou chaves.
9. **Licença:** o código é MPL-2.0. Ficheiros MPL alterados continuam MPL. Não copiar
   código do source C++ vazado do Metin2 nem assets do client para o repo.

## Fluxo de trabalho

- Branches: `feat/...`, `fix/...`, `perf/...`, `test/...`, `docs/...`. Nunca commitar direto em `main`.
- Cada PR: descrição do problema, solução, como foi testado, impacto em desempenho.
- **Quem faz o quê em cada item do backlog:**
  1. O **dono** do item (coluna "Dono" do BACKLOG) trabalha num branch próprio, faz os commits
     (com a linha `Agent: <papel>` na mensagem) e abre o PR para `main`. Não faz merge.
  2. O `code-reviewer` revê o PR; o `security-engineer` também, se tocar em pacotes, itens,
     autenticação ou comandos. Os achados "bloqueia" e "deve corrigir" voltam ao dono.
  3. O `tech-lead` aprova e faz merge (merge commit) quando a revisão não tem nada a bloquear
     e o CI está verde (ou o PR não tem checks aplicáveis). Como o PR sai da mesma conta do
     GitHub, a aprovação fica num comentário de revisão ("Aprovado pelo tech-lead"), não numa
     aprovação formal.
  4. O dono não mexe no `docs/plan/BACKLOG.md` nos PRs de código; diz o item e o estado na
     descrição do PR. O `producer` atualiza os estados em lote num PR `docs/...` depois dos merges.
- Um PR que parta a API dos plugins acrescenta uma entrada em `docs/plugins/QUEBRAS-API.md`.
- Antes de dizer que algo está feito: build sem avisos, testes verdes e, se tocar em gameplay
  ou rede, o cenário E2E correspondente a passar (`/verify`).
- Mantém o upstream por perto: `git fetch upstream && git merge upstream/main` uma vez por
  mês; as alterações grandes que fazem sentido para todos são propostas lá como PR.

## Carga e rede quando o utilizador não está

- Carga média: builds com `-m:4`; nada de load tests locais.
- Nada que peça UAC (elevação de privilégios).
- Nada que escute fora de `127.0.0.1`.
- Não corras a suite completa: só as classes do PR, com `--filter`; a suite completa fica para o CI.
- Junta o `origin/main` antes de compilar ou correr testes (worktree com `origin/main` + o branch).

## A equipa (subagentes em `.claude/agents/`)

| Agente | Responsabilidade |
|---|---|
| `tech-lead` | Arquitetura, divisão de tarefas, decisões (ADRs), integração final |
| `producer` | Roadmap, backlog, sprints, estado do projeto |
| `game-designer` | Design de sistemas e specs de funcionalidades (números: `balance-designer`; missões: `quest-designer`) |
| `server-core-engineer` | Game loop, modelo de threads, rede, sectree, desempenho do núcleo |
| `protocol-engineer` | Pacotes, compatibilidade com o client, biblioteca do client headless |
| `gameplay-engineer` | Combate, skills, itens, quests, NPCs, dungeons, PvP |
| `persistence-engineer` | EF Core, MySQL, Redis/Valkey, migrações, write-behind |
| `client-engineer` | Client (workspace privado `quantum-core-x-client`): código C++/Python, build, integração |
| `security-engineer` | Anti-cheat no servidor, validação, exploits, rate limiting |
| `qa-automation` | Bots headless, cenários E2E, regressão, relatórios de bugs |
| `qa-performance` | Testes de carga, benchmarks, profiling, metas de desempenho |
| `devops-sre` | CI, Docker/Aspire, observabilidade, deploy, backups |
| `code-reviewer` | Revisão de PRs contra estas regras (só leitura) |
| `tech-scout` | Investiga tecnologias para o servidor e o client e recomenda (só investiga; relatórios em `docs/research/`) |
| `balance-designer` | Game loop, curva de XP, economia, balanço PvP/PvE em números e simulações (`docs/design/`, `tools/analysis/`) |
| `art-director` | Trabalho gráfico do client: UI/UX, modelos 3D, animações, texturas, efeitos, packs (só no workspace privado do client) |
| `quest-designer` | Cadeias de quests, diálogos PT-PT, diárias/semanais, eventos (specs em `docs/design/missoes/`) |

O `tech-lead` coordena: recebe o pedido, consulta o `producer`/`game-designer` quando é
funcionalidade, distribui pelos engenheiros, e no fim passa pelo `code-reviewer` e pelo
`qa-automation`. Comandos úteis: `/sprint`, `/verify`, `/review`.
