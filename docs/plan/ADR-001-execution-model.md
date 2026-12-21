# ADR-001 — Modelo de execução: uma thread de simulação

Estado: **aceite** (dezembro 2026)
A persistência está no [ADR-003](ADR-003-write-behind.md) e a sessão e a saída do jogador no [ADR-004](ADR-004-session-and-saving.md).

## Contexto

Análise do código em dezembro de 2026 (após o merge do upstream):

- Cada pacote recebido é tratado de imediato na tarefa de leitura da própria ligação
  (`Connection.ExecuteAsync` → `GameConnection.OnReceiveAsync` → `ServerBase.CallListenerAsync`).
  Ao mesmo tempo, o `GameServer` corre o tick que atualiza mapas e entidades.
- Handlers como `CharacterMoveHandler` e `AttackHandler` percorrem `Entity.NearbyEntities`
  e `Map._entities` (`List<T>` simples) enquanto o tick as altera. Resultado: exceções
  `Collection was modified`, que o `ServerBase` converte em `connection.Close()` →
  **jogadores desligados ao acaso**. HP, affects e inventários também sofrem corridas.
- Há I/O bloqueante dentro do tick (`.Wait()`, `.Result`, `GetAwaiter().GetResult()`
  em `PlayerEntity`, `World`), que congela o mundo inteiro enquanto a BD responde.
- O tick corre a 100 Hz e atualiza todos os monstros de todos os mapas, com ou sem jogadores.
- `Map.GetEntity(vid)` é uma procura linear; cada pacote usa reflection e cria um scope de DI;
  cada ligação tem uma thread de envio que acorda de 1 em 1 ms e faz um flush por pacote.

## Decisão

1. **Uma thread de simulação por processo de jogo** (mais tarde, opcionalmente, uma por mapa,
   sem partilha de estado entre elas).
2. **Rede só lê e escreve bytes.** A leitura desserializa, valida limites e põe
   `(ligação, pacote)` num `Channel<T>` limitado por ligação (proteção contra flood).
3. **Início de cada tick:** esvaziar a fila de entrada (com orçamento máximo por ligação por
   tick) e correr os handlers. Depois: timers/eventos, IA, movimento, combate, vizinhança.
4. **Fim de cada tick:** o que o tick enviou a cada ligação sai numa escrita. O `Send` só põe o
   pacote na fila; no fim do tick, cada ligação com pacotes pede o seu escritor, que corre na
   thread pool, serializa a fila para um buffer (`ArrayPool`) e faz um `WriteAsync`. Há um só
   escritor de cada vez por ligação, por isso a ordem é a dos `Send`. Fora do tick (login,
   handshake, auth) o envio é imediato, e pode levar o que o tick já pôs na fila.
   A serialização fica fora do tick. Por isso, um pacote não se altera depois do `Send`: os arrays
   e as listas que leva são cópias ou não mudam mais. Uma ligação com mais de
   `Hosting:MaxQueuedSendBytes` à espera é fechada.
5. **Persistência write-behind:** o tick publica snapshots imutáveis numa fila; um serviço
   em segundo plano grava em lote. Leituras assíncronas (ex.: carregar um jogador) voltam
   ao tick como mensagens.
6. **Frequência:** 25 Hz por omissão (configurável). O movimento é interpolado pelo client.
7. **Espaço:** sectree (grelha de células) por mapa; vizinhança e broadcast por células;
   IA e regeneração só em células com jogadores num raio configurável.
8. **Despacho de pacotes gerado em compile time** (o gerador de serializadores já existe):
   sem reflection nem `Activator` por pacote; handlers singleton sem estado.
9. **Async proibido no tick:** um analisador (Roslyn) assinala `await`, `.Wait()`, `.Result`
   em tipos marcados `[SimulationThread]`.

## Consequências

- Fim das corridas e dos desligamentos aleatórios; o código de gameplay fica simples (sem locks).
- Handlers deixam de poder fazer `await` de BD diretamente: precisam do padrão pedido → resposta.
  É a maior mudança para quem escreve gameplay, e por isso fica documentada com exemplos.
- O desempenho passa a depender de um núcleo por processo de jogo; escalamos com canais e
  mapas em processos separados, como o Metin2 original.
- Precisamos de testes de carga para validar (ver `HEADLESS-TESTS.md`).

## Plano de migração (incremental, sem big bang)

1. Fila de entrada + execução dos handlers dentro do tick (corrige já as corridas).
2. Remover I/O bloqueante do tick; persistência write-behind.
3. Envio em lote por tick; remover a thread de envio por ligação.
4. Dicionário por VID e sectree; IA só perto de jogadores; 25 Hz.
5. Despacho gerado em compile time; analisador anti-async no tick.

Cada passo entra com um teste de carga antes/depois.

## Discussão no upstream

- **19 dez. 2026:** proposta publicada na issue #385 do upstream
  ([comentário](https://github.com/MeikelLP/quantum-core-x/issues/385#issuecomment-7874861419)),
  com referência a #399, #29 e #363. Perguntámos ao maintainer se a direção lhe serve e se prefere
  PRs pequenos ao upstream (passos 1 a 3 do plano de migração) ou que fique no fork.
  Estado: **à espera de resposta**. Nota: em #401 o maintainer disse preferir funcionalidades
  antes de desempenho; por isso o comentário apresenta o passo 1 como correção dos desligamentos.
