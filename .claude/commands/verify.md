---
description: Build sem avisos, testes unitários, cenários E2E headless e benchmark curto. Usa antes de dar qualquer tarefa por terminada.
---

Corre, a partir de `src/`, e para no primeiro passo que falhar:

1. `dotnet build QuantumCore.slnx -warnaserror`
2. `dotnet test --solution QuantumCore.slnx` (ou `dotnet test QuantumCore.slnx` se o SDK não aceitar `--solution`)
3. Se existir `Tests/E2E`: `dotnet test Tests/E2E` (cenários headless, servidor isolado em background)
4. Se a alteração tocar em `World/`, `Networking/` ou `PacketHandlers/`: corre o benchmark relevante
   em `Game.Benchmarks` com `--job short` e compara com o último resultado em `docs/qa/`.

No fim, resume em português: o que passou, o que falhou (com o erro e o ficheiro:linha) e a
causa provável. Não corrijas nada sem o pedido explícito: $ARGUMENTS
