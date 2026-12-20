# Desempenho — linha de base com 50/100/250 bots (S0-06)

Data: 20 dez. 2026 · Autor: `qa-performance` · Código: `main` em `1fa16f4a` + este PR (ferramenta e histograma `TickDuration`); repetição parcial em `241b82db`

É a referência para o S1-01 (fila de entrada e handlers dentro do tick) e para os passos seguintes do
ADR-001. Os números são de **um mapa vazio** (sem monstros nem NPCs: os protos e os mapas do client não estão
no repo) com **todos os bots no mesmo sítio**, ou seja, cada bot vê os outros todos (pior caso de broadcast).

## Máquina

| | |
|---|---|
| CPU | AMD Ryzen AI 9 365 (10 núcleos, 20 threads) |
| Memória | 31 GB |
| SO | Windows 11 Pro 10.0.26300 |
| .NET | SDK 11.0.101, runtime 11.0.1, build Release, Server GC (como o `Single`, que usa o SDK Web) |
| Rede | loopback (bots e servidor na mesma máquina, em processos separados) |

## Como repetir

A partir de `src/`:

```bash
dotnet build Tools/QuantumCore.LoadTest -c Release
dotnet run -c Release --no-build --project Tools/QuantumCore.LoadTest -- --bots 50  --minutes 5 --concurrent-logins 1
dotnet run -c Release --no-build --project Tools/QuantumCore.LoadTest -- --bots 100 --minutes 5 --concurrent-logins 1
dotnet run -c Release --no-build --project Tools/QuantumCore.LoadTest -- --bots 250 --minutes 5 --concurrent-logins 1
```

O que a ferramenta faz (`src/Tools/QuantumCore.LoadTest`):

- Sem `--host`, arranca o `Single` num **processo filho** (`QuantumCore.LoadTest serve`), como o servidor dos
  E2E: `Development`, SQLite numa pasta temporária, cache em memória, portas livres, mapa `metin2_map_a1`
  vazio. Cria as contas `lt0..ltN-1` pelo `IAccountManager`, como os E2E. Processo separado para que os bots
  (e o `PacketLog` deles, que ainda cresce sem limite: S0-11) não partilhem o GC e a CPU do servidor.
- Rampa: um login a cada `1/--ramp` s (10/s por omissão); `--concurrent-logins 1` põe-nos em fila (ver
  "o que partiu primeiro"). O tempo de login conta do início do login até ao `SkillLevels` (jogador no mundo),
  sem a espera na fila.
- Regime: cada bot manda um `CharacterMove` (MOVE) para um ponto aleatório a ±1000 do spawn a cada 0,5–1,5 s
  e um chat normal a cada 10 s, à espera do eco (o `ChatManager.Talk` também o manda ao autor): é a
  **ida e volta do chat** e serve de verificação de que a ligação continua viva. No fim, mais uma ida e volta
  por bot para apanhar ligações fechadas pelo servidor. Aleatório com semente fixa por bot: o mesmo passeio em
  todas as corridas.
- Servidor: um `MeterListener` no meter `QuantumCore:Game` lê o histograma novo **`TickDuration`** (tempo das
  atualizações de um tick, sem o sono) e mede o **período do tick** (tempo entre dois ticks que atualizaram;
  alvo 10 ms a 100 Hz). Também CPU, GC e alocação do processo do servidor, e os avisos/erros dos logs
  agrupados, com a primeira stack de cada grupo. Duas janelas: `rampa` (logins) e `regime` (andar e falar).
- Com `--host`/`--port`/`--game-port` liga-se a um servidor externo (as contas têm de existir; o
  `QuantumCore.LoadTest serve --bots N` cria-as e fica à escuta nas portas do `Single`). Nesse modo não há
  métricas do servidor: usar `dotnet-counters monitor -n QuantumCore.Single --counters QuantumCore:Game`.

## Resultados

Regime de 5 min, `--concurrent-logins 1`, rampa 10/s, movimento 1000 ms, chat 10 000 ms. Tempos em ms.

| | 50 bots | 100 bots | 250 bots |
|---|---|---|---|
| No jogo / desligados / erros nos bots | 50 / 0 / 0 | 100 / 0 / 0 | 250 / 0 / 0 |
| Erros no servidor (log Error) | 0 | 0 | 0 |
| **Tick p50 / p95 / p99 / máx** | 0,02 / 0,18 / **0,57** / 19,4 | 0,11 / 0,54 / **1,48** / 92,4 | 0,63 / 4,73 / **27,3** / 212 |
| Período do tick p50 / p95 / p99 / máx | 15,2 / 29,0 / 42,8 / 1224 | 14,8 / 35,3 / 56,2 / 927 | 12,1 / 49,7 / 100,5 / 1461 |
| Períodos > 50 ms (em ~20 000–25 000) | 89 | 258 | 848 |
| "Server is running slow" (atraso > 500 ms) | 1 | 5 | 5 |
| Ida e volta do chat p50 / p95 / p99 / máx | 17 / 44 / 69 / 3487 | 21 / 79 / 206 / 1496 | 40 / 283 / 826 / 3677 |
| CPU do servidor (% de um núcleo) | 13 % | 36 % | 154 % |
| GC gen0/1/2 (pausa total) | 49/42/9 (375 ms) | 103/54/2 (273 ms) | 167/29/20 (2086 ms) |
| Alocação do servidor | 0,7 MB/s | 1,4 MB/s | 3,5 MB/s |
| Memória máx. do servidor | 165 MB | 169 MB | 172 MB |
| Login até ao mundo p50 / p95 / máx (rampa) | 404 / 682 / 2779 | 709 / 1451 / 3551 | 560 / 981 / 3534 |
| Tick p99 na rampa | 0,30 | 0,48 | 0,84 |
| Movimentos enviados | 14 538 | 29 258 | 71 467 |

Saída completa de cada corrida: bloco "Detalhe" no fim.

**Repetição** (mesmos comandos, `main` em `241b82db`, máquina partilhada com outras builds a correr; a de 250
foi interrompida a pedido e fica por fazer):

| | 50 bots | 100 bots |
|---|---|---|
| No jogo / desligados / erros | 50 / 0 / 0 | 100 / 0 / 0 |
| Tick p50 / p95 / p99 / máx | 0,02 / 0,29 / 0,92 / 16,5 | 0,11 / 0,68 / 1,78 / 157 |
| Período do tick p99 / máx, > 50 ms | 45,4 / 675, 123 | 79,6 / 809, 692 |
| Ida e volta do chat p50 / p95 / p99 | 21 / 58 / 109 | 28 / 111 / 289 |
| CPU / GC gen0/1/2 (pausa) | 14 % / 104/69/2 (314 ms) | 31 % / 107/76/2 (650 ms) |

A ordem de grandeza repete-se; o período do tick e a ida e volta do chat variam bastante com a carga de fundo
da máquina (outras sessões a compilar), o tick em si menos. Para comparar com o S1-01, correr antes e depois
na mesma sessão, com a máquina sossegada.

## O que partiu primeiro

1. **Logins em simultâneo** (sem `--concurrent-logins`, o comportamento de clients reais). Com 50 bots a
   10/s, duas corridas, dois rebentamentos diferentes; nenhum derruba o processo, mas os logins falham:
   - **`InMemoryRedisStore` não é thread-safe.** É um `Dictionary` simples escrito pelas threads das
     ligações da auth e do jogo ao mesmo tempo; corrompe-se e a partir daí todas as escritas rebentam:
     **0/50 entraram** (43 na auth, 7 no jogo). Só afeta o `Single` (e os E2E), não a stack com Valkey.
     ```
     System.IndexOutOfRangeException: Index was outside the bounds of the array.
        at System.Collections.Generic.Dictionary`2.TryInsert(...)
        at QuantumCore.Caching.InMemory.InMemoryRedisStore.SetAsync(String key, Object item) in Data/Core.Caching/InMemory/InMemoryRedisStore.cs:line 46
        at QuantumCore.Auth.PacketHandlers.LoginRequestHandler.ExecuteAsync(...) in Libraries/Auth.Server/PacketHandlers/LoginRequestHandler.cs:line 114
     (no jogo: ... SetAsync ← Game.Caching.CachePlayerRepository.SetTempEmpireAsync ← EmpireHandler.ExecuteAsync:line 44)
     ```
   - **`World._players` corrompido por dois `EnterGame` ao mesmo tempo** (a corrida do ADR-001): 49/50
     entraram, um foi desligado.
     ```
     System.InvalidOperationException: Operations that change non-concurrent collections must have exclusive access. [...]
        at System.Collections.Generic.Dictionary`2.TryInsert(...)
        at QuantumCore.Game.World.World.AddPlayer(IPlayerEntity e) in Libraries/Game.Server/World/World.cs:line 341
        at QuantumCore.Game.World.World.SpawnEntity(IEntity e) in Libraries/Game.Server/World/World.cs:line 306
        at QuantumCore.Game.PacketHandlers.Loading.EnterGameHandler.ExecuteAsync(...) in Libraries/Game.Server/PacketHandlers/Loading/EnterGameHandler.cs:line 47
     ```
     No mesmo sítio, `World.GenerateVid` (`++_vid`) também não é atómico: dois spawns ao mesmo tempo podem
     ficar com o mesmo VID.

   Por isso a linha de base usa `--concurrent-logins 1` (um login de cada vez, como o `CharacterLoadLock` dos
   E2E). Com isso: zero erros e zero desligamentos nas três cargas.
2. **O período do tick**, não o tick: já com 50 bots há períodos de mais de 1 s em que o tick não corre
   (máx. 1224 ms), embora o trabalho do tick seja < 1 ms no p99 e as pausas de GC somem 375 ms em 5 min.
   O tick dorme com `Task.Delay` e depende do thread pool e da fila de timers, que partilha com as threads
   de envio de cada ligação (`Connection.SendPacketsWhenAvailableAsync` acorda com `Task.Delay(1)`, ~64 vezes
   por segundo por ligação no Windows, e faz um flush por pacote) e com os handlers. No Windows o `Task.Delay`
   de ~10 ms dorme ~15,6 ms, por isso o p50 do período é ~15 ms e não 10 ms.
3. **O tick em si a partir de 250 bots:** p99 27 ms e máx. 212 ms, com 154 % de CPU e 2 s de pausas de GC.
   A meta do ROADMAP é **tick p99 < 20 ms com 500 bots**; com 250 num só sítio já está acima.

Respostas às perguntas para o S1-01:

- **Em que carga o tick p99 passa os 50 ms?** Em nenhuma das três (27 ms com 250). O que passa os 50 ms é o
  **período** do tick: p99 56 ms com 100 bots e 100 ms com 250; o **máximo** do tick passa os 50 ms com 100
  (92 ms).
- **Erros de corrida:** só com logins em simultâneo (acima); em regime (andar e falar) zero exceções em
  115 000 movimentos e 11 000 chats, apesar de `CharacterMoveHandler` e `ChatManager.Talk` percorrerem
  `NearbyEntities` fora do tick. Num mapa sem monstros nem spawns/despawns a vizinhança quase não muda depois
  da rampa, por isso a corrida existe mas não dispara aqui.

## Observações para o S1-01 e seguintes

- Os handlers ainda correm nas threads das ligações, por isso o `TickDuration` de hoje **não inclui** o custo
  dos pacotes. Depois do S1-01 o tick vai crescer (passa a incluir os handlers), mas a ida e volta do chat
  deve ficar presa ao tick (≤ 1 período + o envio). Comparar as duas linhas: `TickDuration` e ida e volta do
  chat; o S1-01 deve poder correr com `--concurrent-logins 0` (sem limite) sem erros.
- A ida e volta do chat com 250 bots (p95 283 ms, p99 826 ms) é dominada pelo envio: cada movimento é
  difundido aos outros 249, ~62 000 pacotes/s a sair, um `WriteAsync` + `FlushAsync` por pacote. É o passo 3
  do ADR-001 (envio em lote por tick).
- Gen2 a crescer com a carga (9 → 20 coleções, 375 → 2086 ms de pausa) com só 3,5 MB/s de alocação: vale a
  pena um `dotnet-trace` com 250 bots antes do passo 3.
- Login: 0,4–0,7 s no p50 com um de cada vez; a maior parte é a verificação BCrypt da auth (no `Single` corre
  no mesmo processo que o jogo). Os logins não pesam no tick (p99 < 1 ms na rampa).
- Limites desta linha de base: máquina de desenvolvimento partilhada (carga de fundo não controlada); sem monstros/IA (não há dados de mapa no repo), sem combate, bots e servidor na
  mesma máquina, e o `PacketLog` dos bots cresce sem limite (S0-11; com 250 bots são ~60 000 entradas por segundo no processo dos bots,
  o que pode atrasar as medições do lado dos bots — login e chat —, não as do servidor).

## Itens propostos

| ID proposto | Item | Dono sugerido |
|---|---|---|
| S1-44 | `InMemoryRedisStore` thread-safe (`ConcurrentDictionary` ou lock; inclui as listas e os subscritores): hoje 50 logins em simultâneo no `Single` corrompem o dicionário e todos os logins seguintes falham. Teste: N tarefas a escrever ao mesmo tempo | `persistence-engineer` |
| S1-45 | `World.AddPlayer`/`_players` e `World.GenerateVid` chamados pelo `EnterGameHandler` fora do tick: dois `EnterGame` ao mesmo tempo corrompem o dicionário e podem repetir VIDs. Resolve-se com o S1-01; até lá, o teste de carga corre com `--concurrent-logins 1` | `server-core-engineer` (com o S1-01) |

## Detalhe

<details>
<summary>Saída da ferramenta (50, 100, 250 e 50 com logins em simultâneo)</summary>

```
### 50 bots, 5 min (rampa 10/s, logins em simultâneo 1, movimento 1000 ms, chat 10000 ms)
- No jogo: 50/50 (rampa de 25.2 s); desligados durante a carga: 0
- Login até ao mundo (ms, p50/p95/p99/máx): 403.78 / 682.16 / 2778.82 / 2778.82
- Ida e volta do chat (ms, p50/p95/p99/máx, n=1417): 17.19 / 44.36 / 68.96 / 3487.39
- Movimentos enviados: 14538
- Servidor, rampa (25 s): tick (ms, p50/p95/p99/máx) 0.02 / 0.09 / 0.30 / 6.86; período do tick 15.23 / 16.70 / 20.48 / 38.69, 0 acima de 50 ms; CPU 120% de um núcleo; GC 2/0/0 (pausa 44 ms); alocação 1.7 MB/s
- Servidor, regime (300 s): tick (ms, p50/p95/p99/máx) 0.02 / 0.18 / 0.57 / 19.41; período do tick 15.23 / 28.97 / 42.81 / 1223.63, 89 acima de 50 ms; CPU 13% de um núcleo; GC 49/42/9 (pausa 375 ms); alocação 0.7 MB/s
- Servidor no fim: 50 ligações, 50 jogadores; memória máx. 165 MB; avisos 751, erros 0, "running slow" 1
- Erros nos bots: 0

### 100 bots, 5 min (rampa 10/s, logins em simultâneo 1, movimento 1000 ms, chat 10000 ms)
- No jogo: 100/100 (rampa de 81.6 s); desligados durante a carga: 0
- Login até ao mundo (ms, p50/p95/p99/máx): 709.07 / 1451.12 / 2146.96 / 3550.72
- Ida e volta do chat (ms, p50/p95/p99/máx, n=2837): 21.49 / 79.14 / 206.22 / 1495.72
- Movimentos enviados: 29258
- Servidor, rampa (82 s): tick (ms, p50/p95/p99/máx) 0.02 / 0.14 / 0.48 / 9.36; período do tick 15.67 / 30.93 / 45.10 / 1526.11, 30 acima de 50 ms; CPU 63% de um núcleo; GC 27/20/9 (pausa 227 ms); alocação 1.4 MB/s
- Servidor, regime (300 s): tick (ms, p50/p95/p99/máx) 0.11 / 0.54 / 1.48 / 92.38; período do tick 14.82 / 35.33 / 56.23 / 926.90, 258 acima de 50 ms; CPU 36% de um núcleo; GC 103/54/2 (pausa 273 ms); alocação 1.4 MB/s
- Servidor no fim: 100 ligações, 100 jogadores; memória máx. 169 MB; avisos 1505, erros 0, "running slow" 5
- Erros nos bots: 0

### 250 bots, 5 min (rampa 10/s, logins em simultâneo 1, movimento 1000 ms, chat 10000 ms)
- No jogo: 250/250 (rampa de 154.4 s); desligados durante a carga: 0
- Login até ao mundo (ms, p50/p95/p99/máx): 560.31 / 981.26 / 1406.25 / 3534.39
- Ida e volta do chat (ms, p50/p95/p99/máx, n=7086): 39.52 / 282.96 / 826.22 / 3676.88
- Movimentos enviados: 71467
- Servidor, rampa (154 s): tick (ms, p50/p95/p99/máx) 0.03 / 0.18 / 0.84 / 9.91; período do tick 15.26 / 28.77 / 43.32 / 985.61, 45 acima de 50 ms; CPU 60% de um núcleo; GC 45/27/13 (pausa 659 ms); alocação 2.7 MB/s
- Servidor, regime (301 s): tick (ms, p50/p95/p99/máx) 0.63 / 4.73 / 27.32 / 212.33; período do tick 12.08 / 49.67 / 100.45 / 1461.28, 848 acima de 50 ms; CPU 154% de um núcleo; GC 167/29/20 (pausa 2086 ms); alocação 3.5 MB/s
- Servidor no fim: 250 ligações, 250 jogadores; memória máx. 172 MB; avisos 3755, erros 0, "running slow" 5
- Erros nos bots: 0

### 50 bots, 0.2 min (rampa 10/s, logins em simultâneo sem limite, movimento 1000 ms, chat 10000 ms)
- No jogo: 49/50 (rampa de 6.2 s); desligados durante a carga: 0
- Servidor no fim: 49 ligações, 49 jogadores; avisos 750, erros 1, "running slow" 0
  - 1× `Error QuantumCore.Game.GameServer: Failed to execute packet handler [InvalidOperationException: Operations that change non-concurrent collections must have excl`
- Erros nos bots:
  - 1× `login: IOException: Connection game is closed`

### 50 bots, 0.5 min (rampa 10/s, logins em simultâneo sem limite) — corrida anterior
- No jogo: 0/50
- Servidor no fim: 0 ligações, 0 jogadores; erros 50
  - 43× `Error QuantumCore.Auth.AuthServer: Failed to execute packet handler [IndexOutOfRangeException: Index was outside the bounds of the array.]`
  - 7× `Error QuantumCore.Game.GameServer: Failed to execute packet handler [IndexOutOfRangeException: Index was outside the bounds of the array.]`
- Erros nos bots:
  - 43× `login: IOException: Connection auth is closed`
  - 7× `login: IOException: Connection game is closed`
```

Os avisos são sempre os mesmos 15 por login ("Point X is not implemented on player").

</details>
