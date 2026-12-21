---
description: Warning-free build, unit tests, headless E2E scenarios and a short benchmark. Use before declaring any task done.
---

Run, from `src/`, and stop at the first step that fails:

1. `dotnet build QuantumCore.slnx -warnaserror`
2. `dotnet test --solution QuantumCore.slnx` (or `dotnet test QuantumCore.slnx` if the SDK does not accept `--solution`)
3. If `Tests/E2E` exists: `dotnet test Tests/E2E` (headless scenarios, isolated server in the background)
4. If the change touches `World/`, `Networking/` or `PacketHandlers/`: run the relevant benchmark
   in `Game.Benchmarks` with `--job short` and compare it with the last result in `docs/qa/`.

At the end, summarize in Portuguese: what passed, what failed (with the error and file:line) and the
likely cause. Do not fix anything without an explicit request: $ARGUMENTS
