---
description: Full review of the current branch by the code-reviewer and the security-engineer.
---

Use the `code-reviewer` agent on `git diff main...HEAD` and, if the diff touches packet handlers,
authentication, items or chat commands, also the `security-engineer`. Merge the findings into a single list
ordered by severity, in Portuguese. Extra context: $ARGUMENTS
