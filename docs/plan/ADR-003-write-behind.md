# ADR-003 — Persistência write-behind

Estado: **aceite** (dezembro 2026; revisão do PR #39). Item S1-03; passo 2 do plano de migração do ADR-001.
A sessão, a saída e o warp que usam esta fila estão no [ADR-004](ADR-004-session-and-saving.md).

## Contexto

- Cada operação de item (`IItemRepository.SaveItemAsync`/`DeleteItemAsync`) faz I/O na BD no handler,
  à espera da resposta. Com o S1-01 os handlers passam a correr no tick: esse I/O não pode lá ficar (regra 2).
- O jogador (`players`: posição, ouro, nível...) só é gravado ao sair (`PlayerEntity.OnDespawnAsync`).
  Um crash perde a sessão inteira.
- A cache (Valkey) é escrita antes ou depois da BD conforme o sítio: depois de um crash pode ficar à frente
  ou atrás da BD, e o login lê a cache primeiro.

## Decisão

1. **O que é gravado:** linhas de `items` (por instância, `Guid`), de `players`, os affects, as skills e a barra
   rápida (`SaveAffects`, `SaveSkill`, `SaveQuickSlotsCommittedAsync`) e o estado das missões (`SaveQuestState`, QM-03). Fora: guildas e permissões (ver "Fora").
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
   item: cada mudança de ouro põe logo o snapshot do jogador na fila (`AddPoint`/`SetPoint`). Repetir um lote
   (retry) dá o mesmo resultado: os valores são absolutos e as chaves são o `Guid`/PID.
5a. **Unidade composta:** o que move valor entre o item e o ouro (compra e venda na loja) é **uma unidade**
   (`WriteBehindQueue.BeginUnit`, em `Shop.BuyAsync`/`SellAsync`): as alterações feitas até ao fim do `using`,
   também através de `await`, entram na fila juntas e o lote nunca as parte (o limite de 256 só corta entre
   unidades, por isso um lote pode ter 257). Item e ouro entram na mesma transação ou nenhum: nem "perde",
   nem "duplica". Mantém-se a regra do #43 "o ouro segue o item" para o estado em memória.
5b. **Visível aos outros = BD primeiro:** o que outro jogador vê logo (um item no chão) só aparece depois do
   commit. `DeleteItemAsync` e `SaveItemToDatabaseAsync` põem na fila e esperam pelo commit da sua alteração
   (falham se for para a dead letter); o drop só põe o item no chão depois disso (#43). Dentro de uma
   unidade só se juntam à unidade. O ouro segue a mesma regra (`SavePlayerCommittedAsync`, S1-48):
   - o `DropGoldAsync` espera pelo commit do ouro mais baixo antes de pôr o ouro no chão; se for recusado,
     não larga nada;
   - o pickup de ouro espera pelo commit do ouro mais alto antes de o tirar do chão; se for recusado, o
     ouro fica no chão para quem o apanhar.
   Uma `DeadLetterException` quer dizer que nada foi escrito, por isso o pickup de um item que a recebe
   liberta o item no chão. As outras exceções (a cache depois do commit) mantêm-no preso.
5c. **Warp:** o core de destino lê o jogador da BD quando o client volta a ligar. A saída do mundo
   (`World.DespawnPlayerAsync`) grava o jogador (com o tempo de jogo), os affects e as skills e espera pelo commit,
   que vem depois dos itens já na fila; a barra rápida grava-se a seguir e, se falhar, não impede o warp. Depois o
   `Warp` espera pelo `FlushAsync` e só então emite a chave de sessão e envia o pacote. Se a gravação do personagem
   falhar, a sessão fecha sem `Warp` (ADR-004).
6. **Falhas (lote envenenado):** o lote falhado é repetido inteiro até 5 vezes, com espera a dobrar de 1 s
   até 30 s. Depois, `SELECT 1` com 5 s de limite:
   - **A BD responde:** o lote é partido nas suas unidades e cada uma é tentada sozinha até 3 vezes (200 ms,
     1 s, 2 s), para um timeout passageiro não desligar ninguém; um erro de restrição ou de trigger
     (`DbUpdateException`) não espera. A que continua a falhar com a BD a responder vai para a **dead letter**: log de erro com as alterações (ids, vnum, quantidade,
     janela/posição, ouro, nível, posição; nada secreto), contador `WriteBehindDeadLetters` (meter
     `QuantumCore:Persistence`). Os jogadores afetados são desligados (`PlayerDeadLettered`) e nada mais
     dessa sessão é gravado, porque a memória tem a alteração recusada:
     - à entrada da fila (`SavePlayer`/`SaveItem`);
     - no consumidor, que descarta o que esses jogadores já tinham na fila (também apagar itens deles: o
       delete leva o dono). Uma unidade com um deles é descartada inteira e os outros jogadores dela vão
       também para a dead letter;
     - na sessão antiga: a `PlayerEntity` liga um flag e deixa de gravar (`PersistAsync`, snapshots).
     O próximo login faz `FlushAsync` (descarta o que a sessão antiga ainda tinha na fila) e só depois
     `ForgetDeadLetter`, e lê o jogador da BD. As outras unidades seguem.
   - **A BD não responde:** está em baixo, não é veneno. O lote espera (backoff até 30 s) sem desligar
     ninguém e sem largar nada.
   Apagar um personagem ou os seus itens espera primeiro que a fila se esvazie (`FlushAsync`).
7. **Ler o que se escreveu:** as leituras da BD nos repositórios (`GetItemIdsForPlayerAsync`, `GetItemAsync`,
   `GetPlayersAsync`, `GetPlayerAsync`) esperam primeiro pelo `FlushAsync`, que acaba quando tudo o que entrou
   antes está gravado. Sem alterações pendentes, não espera nada.
8. **Jogador:** snapshot no tick a cada `Game:PlayerSnapshotSeconds` (30 s por omissão; sem I/O: só põe na
   fila) e a cada mudança de ouro. Ao sair,
   `SetPlayerAsync` põe na fila e espera pelo commit, como hoje (a transição entre cores não fica pior).
9. **Cache (melhor esforço):** o consumidor apaga as chaves (`item:{id}`, `player:{pid}`,
   `players:{conta}:{slot}`) **antes** da transação e volta a escrevê-las **depois** do commit. Se o processo
   morrer pelo meio, a chave falta e a leitura vai à BD. Uma falha da cache é registada como aviso e nunca
   repete nem desfaz o lote, nem para a fila: a BD é a verdade (#43). O `PlayerManager.SetPlayerAsync` deixou
   de escrever a cache do jogador (fá-lo a fila depois do commit), por isso a cache nunca fica à frente da BD,
   também numa alteração que foi para a dead letter. A seleção de personagem lê o jogador da BD (depois da
   fila), não da cache: uma cache atrasada não traz rollback nem dupe.
10. **Shutdown:** a fila é um `IHostedService` registado antes dos servidores, por isso para depois deles.
    O `StopAsync` fecha a entrada e espera que a fila se esvazie, até ao fim do tempo de shutdown do host.
    O que ficar (BD em baixo) é registado como crítico. `Dispose` sem `StopAsync` corta logo, como um crash.
11. **O que fica igual:** os callers chamam os mesmos métodos (`SaveItemAsync`, `DeleteItemAsync`,
    `PersistAsync`, `SetAsync`, `DestroyAsync`, `SetPlayerAsync`). Só a implementação passa a pôr na fila.
    `SaveItemAsync` dá o `Guid` ao item logo no pedido (antes era depois do `INSERT`).
12. **Número de sessão (vários cores):** `players.SessionNumber` (bigint, 0 por omissão) conta as seleções do
    personagem e só o `SelectGameCharacterHandler` o altera. A seleção faz `FlushAsync`, depois, numa transação,
    `UPDATE ... SET SessionNumber = SessionNumber + 1` e lê o número; o personagem, os itens, os affects, as skills
    e a barra leem-se a seguir. O login não o altera. O número vive fora do `PlayerData`: o `PlayerEntity` liga-o ao
    `PlayerSession` (serviço `scoped` do scope que ele já cria) e o `ItemRepository`, o `DbPlayerRepository` e a
    `QuickSlotBar` entregam-no à fila em cada alteração, que o guarda no campo `Row` do `Op` (o tamanho do `Op`
    não muda). Sem sessão no scope (um comando de GM), vale a última sessão do dono neste core, ou 0, que só
    passa num personagem nunca selecionado; um número "atual" global não serviria, porque uma escrita atrasada da
    entidade antiga levaria o número da nova. O `WriteBatchAsync` verifica uma só vez, no início da transação: um
    `UPDATE` sem efeito às linhas dos personagens do lote (ordenadas por id) bloqueia-as e as seleções de outros
    cores esperam por este commit; depois lê os números. As operações com número antigo saem antes da
    coalescência. Só sai a unidade antiga (uma unidade com dois jogadores é tudo ou nada; o outro jogador da unidade
    vai para a dead letter, como em 6) e o resto do lote segue. Registo de aviso com o id e os dois números, contador
    `WriteBehindStaleSessionWrites`, separado da dead letter. A sessão antiga é desligada (`SessionSuperseded`, que
    conta também depois do commit do personagem, ao contrário de uma barra recusada: impede o `Warp`) e sai do
    mundo sem gravar. O estado "morto" e os eventos têm como chave (jogador, número): a recusa da antiga não bloqueia
    a nova. Se uma tentativa do lote chegou ao commit e falhou, a repetição pode ser recusada sem se saber se a
    primeira gravou: `WriteOutcomeUnknownException`, que ninguém apanha para desfazer em memória (o item fica preso).
    A saída (`PersistAsync`, `WarpAsync`) esquece a unidade de escrita do fluxo que a chamou. O warp entre cores e o
    `/phase_select` seguidos de nova seleção gravam normalmente: a origem grava tudo antes de o destino selecionar.
    Um personagem sem linha (apagado) não tem sessão: o que um core ainda tem dele conta como sessão antiga e é
    recusado como as outras (sem esperar pela dead letter da chave estrangeira), e essa sessão sai do mundo.
    Apagar um personagem (`DeletePlayerAsync`) é recusado enquanto houver uma sessão dele neste core (da seleção até ao
    fim do scope); noutro core a base de dados não sabe se está em jogo, mas há uma ligação por conta, por isso a
    sessão de lá já acabou. O client recebe só o `DeleteCharacterFail`.
    Custo: um `UPDATE` e um `SELECT` por lote. Medido num contentor local (MySQL 9.7 e PostgreSQL 18, mediana de 66
    lotes por caso, uma unidade com 1 ou 100 snapshots de jogador): MySQL 18,4 para 20,5 ms (1 jogador) e 27,3 para
    32,2 ms (100); PostgreSQL 4,3 para 5,8 ms (1) e 11,8 para 15,2 ms (100). `ponytail:` se pesar, um `SELECT ... FOR
    UPDATE` num só passo.

## Garantia

Matar o processo perde as alterações ainda não gravadas: o lote em curso (rollback) e as que estão na fila.
Enquanto a BD acompanha o jogo, são no máximo um lote (256 alterações; o consumidor grava assim que há alterações, sem esperar por um intervalo). Se a BD não
acompanhar, a fila cresce (aviso no log) e a perda num crash cresce com ela. Nunca há dupe nem meio lote.

## Fora (por agora)

- Guildas e permissões continuam com I/O direto, fora da fila; os handlers esperam por ele sem parar o tick. A
  doação de experiência grava primeiro o jogador pela fila (ADR-004, ponto 8).
- Os jogadores online no shutdown são gravados pelo fecho de cada ligação, que o `StopAsync` do servidor espera até
  10 s; o que passar disso fica registado como aviso.
- A lista `items:{pid}:{janela}` na cache foi removida (S1-79): o login refazia-a sempre a partir da BD, por
  isso só era escrita.
- A troca entre jogadores (quando existir) tem de ser uma unidade com os dois jogadores, para o descarte da
  dead letter a apanhar inteira.
- `ponytail:` recusar logins e trocas acima de um limite de alterações pendentes (hoje só há o aviso).
- O upsert também atualiza o `ItemId` (vnum), para o refine que muda o vnum da mesma instância.
- `ponytail:` o snapshot periódico e os handlers correm os dois no tick, mas um handler cede o tick nos seus
  `await`; um snapshot pedido a meio de uma unidade entra na fila antes dela.
- `ponytail:` o `Warp` esvazia a fila toda, não só a do jogador; flush por jogador se os warps esperarem demais.
- `ponytail:` os movimentos no inventário (`SetPositionAsync`) esperam pelo commit, como no #43; passar para
  `SaveItemAsync` (sem esperar) se a latência pesar.
- O caso "BD em baixo" (espera sem desligar) não tem teste automático (SQLite não cai); o veneno tem.
- Sem log de auditoria das trocas (agente `persistence-engineer`); vem com a troca entre jogadores.
- Lote de 256 fixo no código.
- O pipeline da cache (uma ida ao Redis por chave, duas vezes por lote).
