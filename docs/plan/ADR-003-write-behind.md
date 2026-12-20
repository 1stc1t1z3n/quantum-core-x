# ADR-003 — Persistência write-behind

Estado: **proposto** (dezembro 2026). Item S1-03; passo 2 do plano de migração do ADR-001.

## Contexto

- Cada operação de item (`IItemRepository.SaveItemAsync`/`DeleteItemAsync`) faz I/O na BD no handler,
  à espera da resposta. Com o S1-01 os handlers passam a correr no tick: esse I/O não pode lá ficar (regra 2).
- O jogador (`players`: posição, ouro, nível...) só é gravado ao sair (`PlayerEntity.OnDespawnAsync`).
  Um crash perde a sessão inteira.
- A cache (Valkey) é escrita antes ou depois da BD conforme o sítio: depois de um crash pode ficar à frente
  ou atrás da BD, e o login lê a cache primeiro.

## Decisão

1. **O que é gravado (agora):** linhas de `items` (por instância, `Guid`) e de `players`. Fora, por agora:
   skills, quickslots, guildas, permissões (continuam como estão, ver "Fora").
2. **Snapshot:** cópia imutável no momento do pedido. Item: `struct` com id, dono, vnum, janela,
   posição e quantidade (sem alocação por operação). Jogador: `PlayerData.Clone()`.
   Sem número de versão: a fila é FIFO com um só consumidor, e a ordem de chegada é a versão.
3. **Fila:** `WriteBehindQueue` (singleton, `Game.Persistence`), um `Channel<T>` com **um consumidor**.
   **Não é limitado**, ao contrário do que se previa: quem escreve não pode esperar (o tick) nem perder a
   escrita (seria um dupe ou uma perda). O tamanho fica controlado à entrada (rate limiting por ligação,
   S1-01/S1-06) e é medido: `Pending` e um aviso a cada 10 000 alterações atrasadas.
4. **Coalescência:** o consumidor tira até 256 alterações; dentro do lote fica a última por `Guid` de item e
   por PID. Um lote, uma transação: `DELETE ... WHERE Id IN`, upsert dos itens (os que já existem são
   atualizados, os outros inseridos), `UPDATE` dos jogadores, `COMMIT`.
5. **Ordem e idempotência:** FIFO e um consumidor, por isso os lotes entram pela ordem das alterações. Um
   crash deixa na BD um **prefixo** das alterações: nunca uma alteração sem as anteriores. Assim não há
   dupe quando um item muda de dono entre lotes: a troca é a mesma linha (`Guid`) com outro dono; o drop
   apaga a linha e o pickup insere uma instância nova (S1-12), sempre depois do `DELETE`. O ouro não é um
   item: cada mudança de ouro põe logo o snapshot do jogador na fila (`AddPoint`/`SetPoint`). Regra para quem
   move valor: **tirar primeiro, dar depois**. Drop e depois pickup; na loja, pagar e depois receber o item
   (`Shop.BuyAsync` passou a cobrar antes de pôr o item e devolve o ouro se não houver espaço). Um crash
   entre os dois perde, nunca duplica. Repetir um lote (retry) dá o mesmo resultado: os
   valores são absolutos e as chaves são o `Guid`/PID.
6. **Falhas:** o lote falhado é repetido inteiro, com espera de 2 s a 30 s, sem largar nada (erro no log,
   sem dados do jogador). Uma linha que nunca entra (restrição) bloqueia a fila: para o evitar, apagar um
   personagem ou os seus itens espera primeiro que a fila se esvazie (`FlushAsync`).
7. **Ler o que se escreveu:** as leituras da BD nos repositórios (`GetItemIdsForPlayerAsync`, `GetItemAsync`,
   `GetPlayersAsync`, `GetPlayerAsync`) esperam primeiro pelo `FlushAsync`, que acaba quando tudo o que entrou
   antes está gravado. Sem alterações pendentes, não espera nada.
8. **Jogador:** snapshot no tick a cada `Game:PlayerSnapshotSeconds` (30 s por omissão; sem I/O: só põe na
   fila) e a cada mudança de ouro. Ao sair,
   `SetPlayerAsync` põe na fila e espera pelo commit, como hoje (a transição entre cores não fica pior).
9. **Cache:** o consumidor apaga as chaves (`item:{id}`, `player:{pid}`, `players:{conta}:{slot}`) **antes**
   da transação e volta a escrevê-las **depois** do commit. Se o processo morrer pelo meio, a chave falta e a
   leitura vai à BD: a cache nunca fica à frente nem atrás da BD. Os callers deixam de escrever `item:{id}`.
10. **Shutdown:** a fila é um `IHostedService` registado antes dos servidores, por isso para depois deles.
    O `StopAsync` fecha a entrada e espera que a fila se esvazie, até ao fim do tempo de shutdown do host.
    O que ficar (BD em baixo) é registado como crítico. `Dispose` sem `StopAsync` corta logo, como um crash.
11. **O que fica igual:** os callers chamam os mesmos métodos (`SaveItemAsync`, `DeleteItemAsync`,
    `PersistAsync`, `SetAsync`, `DestroyAsync`, `SetPlayerAsync`). Só a implementação passa a pôr na fila.
    `SaveItemAsync` dá o `Guid` ao item logo no pedido (antes era depois do `INSERT`).

## Garantia

Matar o processo perde as alterações ainda não gravadas: o lote em curso (rollback) e as que estão na fila.
Enquanto a BD acompanha o jogo, são no máximo um lote (256 alterações; o consumidor grava assim que há alterações, sem esperar por um intervalo). Se a BD não
acompanhar, a fila cresce (aviso no log) e a perda num crash cresce com ela. Nunca há dupe nem meio lote.

## Fora (por agora)

- Skills (`PlayerSkills.PersistAsync`), quickslots e guildas continuam com I/O direto (saem do tick com o S1-01).
- Os jogadores online no shutdown: gravados pelo caminho de desligar que já existe e pelo snapshot periódico;
  falta um snapshot de todos no `StopAsync` do `GameServer`.
- Transição entre cores: o core de destino não espera pela fila do de origem (como hoje). Falta gravar
  e esperar antes de enviar o `Warp`.
- A lista `items:{pid}:{janela}` na cache continua a ser mantida pelos callers e com a chave errada (S1-20).
- Um lote que nunca entra bloqueia a fila (ver 6). Se acontecer, partir o lote por chave e pôr de parte a
  que falha.
- Sem log de auditoria das trocas (agente `persistence-engineer`); vem com a troca entre jogadores.
- Lote de 256 fixo no código.
- O pipeline da cache (uma ida ao Redis por chave, duas vezes por lote).
