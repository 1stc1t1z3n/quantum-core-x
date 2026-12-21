# Benchmarks: resultados de referência

Referência para a regra 5 do `CLAUDE.md`: os benchmarks não podem regredir mais de 5 %. Compara sempre na mesma máquina e com o mesmo job. Entre máquinas diferentes, só as proporções contam.

## Execução

| | |
|---|---|
| Data | 2026-12-20 |
| Código | commit `e1560789` (branch `perf/S1-82-alocacoes-tick`), sobre o `main` `b23ea80e` (S1-82: o servidor do benchmark e as ligações deixam de ser substitutos do NSubstitute) |
| Máquina | AMD Ryzen AI 9 365 (10 núcleos / 20 threads), 32 GB de RAM (31 GB visíveis), Windows 11 |
| Runtime | .NET SDK 11.0.101, .NET 11.0.1 X64 RyuJIT x86-64-v4 |
| BenchmarkDotNet | 0.15.8, `Job=ShortRun` (3 iterações de aquecimento + 3 medidas), `InProcessEmitToolchain` |

Para correr, a partir de `src/`:

```bash
dotnet run --project Game.Benchmarks -c Release -- --job short --filter "*"
```

O `ShortRun` dá margens de erro largas (veja a coluna `Error`). Para comparar contra a regra dos 5 %, corre o benchmark afetado com `--job medium` antes e depois da alteração.

## O que cada benchmark cobre

- `WorldUpdateBenchmark.World_Tick`: um tick do `World.Update`, que chama o `Map.Update` (spawns, IA e movimento dos mobs, atualização das entidades). Com jogadores no meio dos mobs, cobre também o broadcast dos movimentos às ligações próximas. O mundo vem de `Tests/Shared/TickWorld.cs`, partilhado com o teste de guarda. O servidor e as ligações são fakes escritos à mão (`FakeServer`, `FakeConnection`), que não alocam: a ligação descarta o pacote, por isso não há socket nem serialização.
- `FarMonstersBenchmark.FarMonsters_Tick` (S2-02): um tick de 10 ms (100 Hz) com 10 jogadores juntos e os monstros espalhados pelo mapa, quase todos sem ninguém por perto. 4000 é o mapa real mais cheio; 70 000 é um processo com todos os mapas; 0 é o custo dos jogadores.
- `PlayerMoveBenchmark.Player_Move`: um jogador a andar no meio de 10 ou 50 outros. Mede o `CharacterMoveHandler` (validação e broadcast a todos os jogadores à vista) e o tick a seguir (o `Map.Update` volta a ver quem está à vista do jogador que se mexeu).
- `EventSystemBenchmark.Events_Tick` (S1-148): um tick dos eventos temporizados (pings, affects, itens no chão, renascimentos) com 1000 ou 20 000 pendentes, nenhum ou 1 % a vencer por tick.
- `PacketSerializationBenchmark`: serialização de `CharacterMoveOut` (custo por pacote do broadcast) e de `ShopOpen` (o maior pacote: 40 itens com 7 bónus cada), e desserialização de `CharacterMove` a partir de um stream (o caminho de leitura).

## Resultados

### PacketSerializationBenchmark

| Method                                   | Mean         | Error         | StdDev     | Gen0   | Allocated |
|----------------------------------------- |-------------:|--------------:|-----------:|-------:|----------:|
| Serialize_CharacterMoveOut               |     7.344 ns |     18.260 ns |   1.001 ns |      - |         - |
| Serialize_ShopOpen                       | 9,958.465 ns | 17,582.143 ns | 963.737 ns |      - |         - |
| Deserialize_CharacterMoveFromStreamAsync |   335.807 ns |    311.050 ns |  17.050 ns | 0.0038 |      32 B |

### WorldUpdateBenchmark

| Method     | _mobAmount | _playerAmount | Mean         | Error        | StdDev       | Allocated |
|----------- |----------- |-------------- |-------------:|-------------:|-------------:|----------:|
| World_Tick | 0          | 0             |     73.56 ns |     78.52 ns |     4.304 ns |         - |
| World_Tick | 0          | 1             |     81.59 ns |     59.85 ns |     3.280 ns |       1 B |
| World_Tick | 0          | 10            |    230.83 ns |    539.31 ns |    29.561 ns |       1 B |
| World_Tick | 100        | 0             |  2,074.37 ns |  6,159.44 ns |   337.620 ns |         - |
| World_Tick | 100        | 1             |  1,258.46 ns |  1,231.75 ns |    67.517 ns |       1 B |
| World_Tick | 100        | 10            |  1,525.83 ns |  1,900.82 ns |   104.190 ns |       1 B |
| World_Tick | 1000       | 0             | 11,208.39 ns | 10,008.59 ns |   548.605 ns |       1 B |
| World_Tick | 1000       | 1             | 18,221.52 ns | 61,729.79 ns | 3,383.618 ns |       1 B |
| World_Tick | 1000       | 10            | 13,567.67 ns | 38,283.59 ns | 2,098.453 ns |       1 B |

### PlayerMoveBenchmark

Corrida à parte, no branch `perf/nearby-sem-boxing` (2026-12-20, mesma máquina, `--job short`). Os tempos têm o `Error` largo do `ShortRun`.

| Method      | _playerAmount | Mean     | Error    | StdDev   | Gen0   | Allocated |
|------------ |-------------- |---------:|---------:|---------:|-------:|----------:|
| Player_Move | 10            | 516.6 ns | 821.6 ns | 45.03 ns | 0.0048 |      40 B |
| Player_Move | 50            | 4,238 ns | 2,562 ns | 140.4 ns |      - |      40 B |

### FarMonstersBenchmark

Antes e depois de os monstros parados dormirem entre passos (branch `perf/monstros-perto`, 2026-12-21, mesma máquina, `--job medium --iterationTime 250`, duas corridas de cada, intercaladas).

| _mobAmount | Antes | Depois | Alocado antes | Alocado depois |
|----------- |------:|-------:|--------------:|---------------:|
| 0          | 180 / 183 ns | 184 / 182 ns | - | - |
| 4000       | 53,4 / 42,9 µs | 24,4 / 25,5 µs | 102 B | 2 B |
| 70000      | 2,45 / 2,67 ms | 1,26 / 1,16 ms | 1839 B | 66 B |

### EventSystemBenchmark

S1-148 (branch `perf/regen-e-ritmo`, 2026-12-21, mesma máquina, `--job short`, uma corrida com a máquina carregada a ~55 % de CPU: indicativo). Um tick do `EventSystem.Update` com N eventos pendentes; `_duePercent` 1: um em cada cem corre em cada tick (cada um de segundo a segundo a 100 Hz).

| _events | _duePercent | Mean | Allocated |
|-------- |------------ |-----:|----------:|
| 1000 | 0 | 1,42 µs | - |
| 1000 | 1 | 1,95 µs | - |
| 20000 | 0 | 33,8 µs | - |
| 20000 | 1 | 39,9 µs | - |

O custo é o de visitar todos os eventos em cada tick (~1,7 ns cada); os que correm somam pouco. 20 000 é o pior caso de todos os grupos de monstros de todos os mapas mortos ao mesmo tempo.

## Notas

- **Alocações do `World_Tick` (S1-82).** Antes do S1-82, os até 87 B por tick vinham quase todos dos substitutos do NSubstitute, que registam cada chamada recebida. Eram o `IServerBase.Clock`, lido em cada movimento de um mob, e o `Send` de cada ligação. Com 1000 mobs e 10 jogadores, eram ~70 de ~71 B por tick.
- **O que o servidor ainda aloca** são ~0,6 B por tick, todos em movimentos de mobs:
  - um `CharacterMoveOut` (40 B) por movimento, partilhado por todos os jogadores à vista. A ligação põe o objeto na fila e serializa-o mais tarde, por isso não pode ser reutilizado sem mudar a camada de rede;
  - a quad tree a subdividir-se onde os mobs passeiam. Nunca junta nós, por isso cresce com a área visitada.

  O `BenchmarkDotNet` arredonda isto para 1 B. O `Game.Tests/TickAllocationTests` guarda este valor no CI, com um teto de 0,8 B por tick.
- **Correção no S1-82:** o broadcast do movimento dos mobs (`MonsterEntity.Goto`) percorria `NearbyEntities` pela interface e alocava um enumerador (~40 B) por movimento. Passou a percorrer a lista diretamente.
- O `Player_Move` (um jogador a andar no meio de outros, com o pacote de movimento e o tick a seguir) aloca só o seu `CharacterMoveOut` (40 B, partilhado por todos os jogadores à vista).
- O `Deserialize_CharacterMoveFromStreamAsync` aloca 32 B por chamada: a máquina de estados do `async`.
