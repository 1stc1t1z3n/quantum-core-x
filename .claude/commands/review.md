---
description: Revisão completa do branch atual pelo code-reviewer e pelo security-engineer.
---

Usa o agente `code-reviewer` sobre `git diff main...HEAD` e, se o diff tocar em handlers de pacotes,
autenticação, itens ou comandos de chat, também o `security-engineer`. Junta as conclusões numa lista única
ordenada por gravidade, em português. Contexto adicional: $ARGUMENTS
