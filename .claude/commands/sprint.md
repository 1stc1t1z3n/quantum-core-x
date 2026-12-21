---
description: Plans and starts the next sprint with the agent team.
---

1. Use the `producer` agent to read `docs/plan/ROADMAP.md` and `docs/plan/BACKLOG.md` and propose the
   goal and the items of the next sprint (1 week), respecting dependencies.
2. Use the `tech-lead` agent to validate the proposal and split the items into tasks with an owner and
   acceptance criteria. The `producer` writes the tasks in the BACKLOG in a `docs/...` PR (`CLAUDE.md`,
   point 4); code PRs do not touch the BACKLOG.
3. Show me the sprint plan and wait for my approval before starting to implement.
4. Once approved, the `tech-lead` hands out the tasks to the engineers, each on its own branch,
   and at the end runs everything through the `code-reviewer`, `qa-automation` and `/verify`.

Extra notes from Hélder: $ARGUMENTS
