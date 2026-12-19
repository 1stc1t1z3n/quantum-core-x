# Roadmap — QuantumCore PT

Última revisão: 19 dez. 2026. Dono: `producer` (com o `tech-lead` e o `game-designer`).

## 1. Onde estamos

- Fork do quantum-core-x atualizado com o upstream (branch `merge/upstream-2026-12`, ainda
  por compilar e testar no PC).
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

## 3. Como ganhamos (posicionamento)

1. **O servidor mais estável e justo da cena:** zero rollbacks, zero dupes, anti-cheat no
   servidor a sério, métricas públicas de uptime e de bans.
2. **Feito para lusófonos:** PT-PT e PT-BR nativos, horários de eventos para Portugal e Brasil,
   staff e Discord em português.
3. **Old-school no conteúdo, moderno na experiência:** progressão clássica e PvP exigente,
   com a qualidade de vida que os jogadores já esperam.
4. **Loja sem poder:** só cosmética e conveniência que não mexe em combate.
5. **Engine própria e aberta:** muda-se depressa, sem depender de sources C++ vazados e frágeis.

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
| Divergência do upstream | Merges cada vez mais caros | Merge mensal; propor ao upstream as melhorias de núcleo |
| Equipa de uma pessoa + agentes | Ritmo e revisão | Sprints pequenos, tudo testado automaticamente, `code-reviewer` obrigatório |
| Client antigo com limitações | Funcionalidades bloqueadas | `client-engineer` mapeia o que o client suporta antes de cada spec |
