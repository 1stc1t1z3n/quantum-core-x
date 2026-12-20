---
description: Planeia e arranca o próximo sprint com a equipa de agentes.
---

1. Usa o agente `producer` para ler `docs/plan/ROADMAP.md` e `docs/plan/BACKLOG.md` e propor o
   objetivo e os itens do próximo sprint (1 semana), respeitando as dependências.
2. Usa o agente `tech-lead` para validar a proposta, partir os itens em tarefas com dono e
   critério de aceitação. O `producer` escreve as tarefas no BACKLOG num PR `docs/...` (`CLAUDE.md`,
   ponto 4); os PRs de código não mexem no BACKLOG.
3. Mostra-me o plano do sprint e espera pela minha aprovação antes de começar a implementar.
4. Depois de aprovado, o `tech-lead` distribui as tarefas pelos engenheiros, cada uma num branch
   próprio, e no fim passa tudo pelo `code-reviewer`, `qa-automation` e `/verify`.

Notas extra do Hélder: $ARGUMENTS
