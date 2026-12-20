# Benchmarks: resultados de referência

Referência para a regra 5 do `CLAUDE.md`: os benchmarks não podem regredir mais de 5 %. Compara sempre na mesma máquina e com o mesmo job. Entre máquinas diferentes, só as proporções contam.

## Execução

| | |
|---|---|
| Data | 2026-12-20 |
| Código | branch `fix/benchmarks-net11` (commit `7d2402bd`), sobre o `main` `a8833167` |
| Máquina | AMD Ryzen AI 9 365 (10 núcleos / 20 threads), 32 GB de RAM (31 GB visíveis), Windows 11 |
| Runtime | .NET SDK 11.0.101, .NET 11.0.1 X64 RyuJIT x86-64-v4 |
| BenchmarkDotNet | 0.15.8, `Job=ShortRun` (3 iterações de aquecimento + 3 medidas), `InProcessEmitToolchain` |

Para correr, a partir de `src/`:

```bash
dotnet run --project Game.Benchmarks -c Release -- --job short --filter "*"
```

O `ShortRun` dá margens de erro largas (veja a coluna `Error`). Para comparar contra a regra dos 5 %, corre o benchmark afetado com `--job medium` antes e depois da alteração.

## O que cada benchmark cobre

- `WorldUpdateBenchmark.World_Tick`: um tick do `World.Update`, que chama o `Map.Update` (spawns, IA e movimento dos mobs, atualização das entidades). Com jogadores no meio dos mobs, cobre também o broadcast dos movimentos às ligações próximas. As ligações são substitutos do NSubstitute, por isso não há socket nem serialização.
- `PacketSerializationBenchmark`: serialização de `CharacterMoveOut` (custo por pacote do broadcast) e de `ShopOpen` (o maior pacote: 40 itens com 7 bónus cada), e desserialização de `CharacterMove` a partir de um stream (o caminho de leitura).

## Resultados

### PacketSerializationBenchmark

| Method                                   | Mean          | Error         | StdDev        | Gen0   | Allocated |
|----------------------------------------- |--------------:|--------------:|--------------:|-------:|----------:|
| Serialize_CharacterMoveOut               |      5.543 ns |      8.065 ns |     0.4421 ns |      - |         - |
| Serialize_ShopOpen                       | 10,517.809 ns | 32,704.092 ns | 1,792.6216 ns |      - |         - |
| Deserialize_CharacterMoveFromStreamAsync |    224.668 ns |    255.081 ns |    13.9819 ns | 0.0038 |      32 B |

### WorldUpdateBenchmark

| Method     | _mobAmount | _playerAmount | Mean         | Error        | StdDev       | Allocated |
|----------- |----------- |-------------- |-------------:|-------------:|-------------:|----------:|
| World_Tick | 0          | 0             |     71.12 ns |     55.47 ns |     3.041 ns |         - |
| World_Tick | 0          | 1             |     77.64 ns |     47.07 ns |     2.580 ns |       1 B |
| World_Tick | 0          | 10            |    129.04 ns |    229.75 ns |    12.594 ns |       1 B |
| World_Tick | 100        | 0             |  1,480.53 ns |  1,366.91 ns |    74.925 ns |         - |
| World_Tick | 100        | 1             |  1,406.50 ns |    636.83 ns |    34.907 ns |       2 B |
| World_Tick | 100        | 10            |  1,278.87 ns |    514.83 ns |    28.220 ns |       7 B |
| World_Tick | 1000       | 0             | 10,972.33 ns |  3,900.08 ns |   213.776 ns |       5 B |
| World_Tick | 1000       | 1             | 15,211.96 ns | 13,425.56 ns |   735.900 ns |      13 B |
| World_Tick | 1000       | 10            | 17,026.04 ns | 40,624.24 ns | 2,226.752 ns |      87 B |

## Notas

- O `World_Tick` aloca poucos bytes por tick quando há mobs ou jogadores: 5 B com 1000 mobs e nenhum jogador, até 87 B com 1000 mobs e 10 jogadores. É uma média por tick, por isso aponta para alocações ocasionais, não para uma por entidade. Com jogadores, parte pode vir do registo das chamadas nos substitutos do NSubstitute. Antes de tratar isto como regressão da regra 5, confirma a origem com um profiler de alocações.
- O `Deserialize_CharacterMoveFromStreamAsync` aloca 32 B por chamada: a máquina de estados do `async`.
