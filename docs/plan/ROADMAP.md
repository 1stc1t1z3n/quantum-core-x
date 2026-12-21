# Roadmap — QuantumCore PT

Última revisão: 21 dez. 2026 (princípio de diferenciação; antes, 20 dez. 2026, estados do Sprint 1; antes, 19 dez. 2026, com a investigação ao upstream e ao open-mt2). Dono: `producer` (com o `tech-lead` e o `game-designer`).

## 1. Onde estamos

- Fork do quantum-core-x atualizado com o upstream e no `main` desde 19 dez. 2026 (S0-01, S0-07), com CI
  em cada PR (S0-03).
- Linha de base de carga (S0-06, `docs/qa/desempenho-2026-12-20.md`): 50/100/250 bots sem
  desligamentos, tick p99 de 27 ms com 250 bots, mas o **período** do tick passa dos 50 ms a partir de
  100 bots. O tick já corre numa thread dedicada (S1-01 passo 1); a medição depois disso é o S1-59.
- Sprint 1 (20 dez. 2026): a maior parte das correções de segurança e de estabilidade está no `main`
  (validação de movimento, limites de pacotes, itens no chão, sessão, guildas, lojas). O passo 2 do
  ADR-001 está feito: inbox por ligação e handlers no tick (S1-60) e write-behind (S1-03). O S1-01 só
  espera pela corrida real de 250 bots durante 30 min (S1-59).
- O que já existe: login/auth, seleção de personagem, mapas e spawns, movimento, combate básico,
  skills e affects, itens/inventário/equipamento, lojas de NPC, drops e pickup, party, whisper,
  guildas, PvP por comando, quests simples, comandos de GM, métricas (Prometheus/OpenTelemetry),
  SQLite/MySQL/PostgreSQL, Redis/Valkey ou cache em memória, Aspire.
- O problema principal: o servidor **não está pronto para multiplayer real** (corridas entre a
  rede e o tick, I/O bloqueante no tick, trabalho desnecessário por tick). Ver ADR-001.

## 2. Contra quem competimos

**Metin2 oficial (Gameforge).** Continua ativo: a expansão Tyranny of Aamon (novembro 2025)
trouxe a região Moonshadow Vale, duas dungeons e equipamento novo; há servidores "boosted",
servidores temporários com battle pass, auto-hunt e o 20.º aniversário em janeiro de 2027.
Pontos fracos que os jogadores apontam com insistência: **batota e bots sem resposta**, perceção
de pay-to-win (a própria Gameforge descreve o jogo como entre "pay-for-convenience" e
"ligeiramente P2W") e pouco espaço para comunidades pequenas como a portuguesa.

**Servidores privados de topo.** Vendem-se por qualidade de vida e por "no pay-to-win": switchbot,
procura de lojas, lojas offline, filtro de pickup, painel de teleporte, wiki no jogo, biólogo com
temporizador, inventário especial e stacks grandes, battle pass, arenas 1v1/5v5 e torneios.
Pontos fracos: instabilidade, rollbacks, staff pouco transparente, servidores que fecham ao fim
de meses e anti-cheat fraco (a maior parte corre o mesmo source C++ antigo).

**Outros emuladores abertos** (investigação de 19 dez. 2026):

- **Quantum Core X (upstream).** Roadmap na [issue #98](https://github.com/MeikelLP/quantum-core-x/issues/98):
  v0.2 quests Lua, v0.3 metins/pets/montadas, v0.4 social (amigos, grupos, lojas privadas,
  armazém), v0.5 cavalos e polimorfia, v1.0 dungeons e troca de canal. Trabalho humano lento
  (quase só atualizações de dependências) e poucos PRs externos aceites. As corridas entre rede
  e tick estão diagnosticadas (#385, #399, #400, #363) mas por resolver: o maintainer quer
  domínio primeiro e desempenho depois (#401). O nosso ADR-001 resolve exatamente isto.
- **[open-mt2](https://github.com/willianmarquess/open-mt2)** (Node.js/TypeScript, GPL-3.0).
  Uma só thread com tick a 20 Hz, pacotes em série por ligação; já tem lojas privadas, cavalos e
  metins. Parado desde ago. 2026. O que aproveitamos: os testes de segurança como integração
  (S0-08), o limite do buffer de receção (S1-06) e a auditoria de fórmulas face ao original (S2-05).

## 3. Como ganhamos (posicionamento)

1. **O servidor mais estável e justo da cena:** zero rollbacks, zero dupes, anti-cheat no
   servidor a sério, métricas públicas de uptime e de bans.
2. **Feito para lusófonos:** PT-PT e PT-BR nativos, horários de eventos para Portugal e Brasil,
   staff e Discord em português.
3. **Old-school no conteúdo, moderno na experiência:** progressão clássica e PvP exigente,
   com a qualidade de vida que os jogadores já esperam.
4. **Loja sem poder:** só cosmética e conveniência que não mexe em combate.
5. **Engine própria e aberta:** muda-se depressa, sem depender de sources C++ vazados e frágeis.

**Princípio de diferenciação (decisão do dono do projeto).** Esta versão é melhorada e moderna. Cada spec de um sistema clássico diz o que fica igual e o que fazemos melhor. As melhorias são também técnicas (rapidez, segurança, estabilidade). Uma afirmação de desempenho precisa de números medidos. O ritmo de combate e de progressão não muda sem decisão do dono.

## 4. Fases

### Fase 0 — Fundações (2 semanas)
- Merge do upstream a compilar, testes verdes, CI ativo no fork.
- Client headless + primeiros 8 cenários E2E (`TESTES-HEADLESS.md`).
- Teste de carga com linha de base medida antes de mexer no núcleo.

### Fase 1 — Núcleo multiplayer (4 a 6 semanas)
ADR-001 passos 1–5. **Metas de saída:**
| Métrica | Meta |
|---|---|
| Bots simultâneos num canal, 1 h | 500 sem desligamentos inesperados |
| Tick p99 com 500 bots | < 20 ms (a 25 Hz há 40 ms de orçamento) |
| Alocações por tick em regime | ~0 no caminho quente |
| Perda/duplicação de itens em 10 000 operações aleatórias | 0 |
| Tempo de arranque de um canal | < 10 s |

### Fase 2 — Paridade com o Metin2 clássico (8 a 12 semanas)
O que falta face ao clássico, por prioridade (o `game-designer` especifica, o `gameplay-engineer` implementa):
1. Trocas entre jogadores e lojas privadas (transacionais, com auditoria)
2. Melhorar itens (+0 a +9, ferreiro, pergaminhos) e trocar/adicionar bónus
3. Armazém e lista de amigos (messenger)
4. Motor de quests compatível com o client (missões principais, biólogo, missões diárias)
5. Dungeons/instâncias: Torre dos Demónios, Grutas do Exílio, Ilha do Dragão (Beran-Setaou)
6. Guerras de guilda, guerra de reinos, eventos OX e de hora feliz
7. Cavalos e montadas, pesca e mineração
8. Sistemas da era seguinte, se o design o pedir: faixas (sash), trajes, pedras do dragão

### Fase 3 — Operação e anti-cheat (em paralelo com a Fase 2)
- Validação de movimento, alcance, cadência e cooldowns; deteção de padrões de bot.
- Painel de GM (web) com logs de auditoria, bans, procura de itens e jogadores.
- Backups diários com restauro testado; alertas; deploy com aviso e janela curta.

### Fase 4 — Qualidade de vida competitiva (4 a 6 semanas)
Filtro de pickup, ordenar inventário, procura de lojas, lojas offline, painel de teleporte,
switchbot no servidor (com limites), wiki no jogo, temporizador do biólogo, troca de canal
rápida, arenas 1v1/5v5 e torneios semanais, battle pass sem vantagens de combate.

### Fase 5 — Lançamento
Beta fechado PT (50–100 jogadores) → beta aberto → lançamento com evento de abertura.

## 5. Riscos

| Risco | Impacto | Mitigação |
|---|---|---|
| **Propriedade intelectual.** O Metin2 e todos os seus assets pertencem à Webzen; a Gameforge já mandou fechar servidores privados (ex.: Rubinum, julho 2019). | Fecho do servidor | Não sou advogado: vale a pena falar com um antes do lançamento. Pelo lado técnico: nada de assets nem source vazado no repo, engine genérica o suficiente para no futuro correr conteúdo original. |
| Licença MPL-2.0 do quantum-core-x | Obrigação de publicar alterações aos ficheiros MPL se distribuirmos o servidor | Manter o fork público, contribuir upstream |
| Divergência do upstream | Merges cada vez mais caros | Merge mensal; propor ao upstream as melhorias de núcleo (S1-07, a começar pelo ADR-001 nas issues #385/#399) |
| Equipa de uma pessoa + agentes | Ritmo e revisão | Sprints pequenos, tudo testado automaticamente, `code-reviewer` obrigatório |
| Client antigo com limitações | Funcionalidades bloqueadas | `client-engineer` mapeia o que o client suporta antes de cada spec |
