# Tecnologias para o servidor e o client — dezembro 2026

Data: 20 dez. 2026 · Autor: `tech-scout` · Código lido: `main` (`origin/main` a 20 dez. 2026), o ADR-003 do PR #39
e `docs/qa/performance-2026-12-20.md`. Só leitura e pesquisa: não corri builds nem testes.

Âmbito: o que tem impacto no **Sprint 1 e no Sprint 2** (ADR-001 passos 1 a 5, ADR-003, ADR-002, S0-10).
Datas das fontes: a de publicação quando a página a mostra; senão "consultado 20 dez. 2026".

## Resumo

- **A stack já está moderna.** .NET 11, EF Core 11, Aspire 17, OpenTelemetry 1.22, Testcontainers 4.17,
  xUnit v3 com Microsoft.Testing.Platform e BenchmarkDotNet já estão no repo. O que falta não são bibliotecas
  novas: é usar bem o que já vem no .NET, sobretudo `System.IO.Pipelines` e uma thread própria para o tick.
- **Dois achados no próprio repo:**
  1. O `Game` (produção) usa o SDK `Microsoft.NET.Sdk` sem `ServerGarbageCollection` e por isso corre com
     **Workstation GC**. A linha de base correu com **Server GC** (o `QuantumCore.LoadTest serve` tem
     `ServerGarbageCollection`, e o `Single` usa o SDK Web). Ou seja, a linha de base não mede o GC de produção.
  2. O cliente Redis (`BeetleX.Redis` 1.4.24) não recebe versões desde maio de 2024.
- **Client:** a comunidade já compila o client com CMake e vcpkg, Direct3D 9 e até Python 3 e 64 bits. Isso
  reduz o risco técnico da opção D da ADR-002, mas não reduz o risco legal: todos esses projetos derivam do
  source vazado. Para já, o que compensa são os wrappers de Direct3D 8 (DXVK, dgVoodoo2), que se instalam
  por jogador e não mexem no binário.

## O que já está no repo (para não propor outra vez)

| Área | Já temos | Versão no repo | Última versão (fonte) |
|---|---|---|---|
| Runtime | .NET 11 (`src/global.json`: 11.0.100, `rollForward: latestMinor`) | 11.0.x | GA em nov. 2026 ([What's new in .NET 11 runtime](https://learn.microsoft.com/en-us/dotnet/core/whats-new/dotnet-11/runtime), atualizado 10 dez. 2026) |
| ORM | EF Core 11, SQLite/MySQL (Microting)/PostgreSQL | 11.0.x | [EF Core 11](https://learn.microsoft.com/en-us/ef/core/what-is-new/ef-core-11.0/whatsnew), nov. 2026 |
| Orquestração dev | Aspire (`AppHost/apphost.cs`: MySQL + Valkey + auth + game) | 17.0.0 | [v17.0.2](https://github.com/dotnet/aspire/releases), 16 dez. 2026 |
| Observabilidade | OpenTelemetry (OTLP, runtime, EF Core), meter `QuantumCore:Game` com `TickDuration` | 1.22.0 | [core-1.22.0](https://github.com/open-telemetry/opentelemetry-dotnet/releases), 14 dez. 2026 |
| Testes | xUnit v3, MTP, Testcontainers (MySQL, PostgreSQL, Redis), NSubstitute, `TimeProvider.Testing` | 4.17.0 | [4.17.0](https://github.com/testcontainers/testcontainers-dotnet/releases), 16 nov. 2026 |
| Benchmarks | BenchmarkDotNet em `Game.Benchmarks` | 0.15.8 | — |
| Serialização | Gerador de código próprio (`QuantumCore.Protocol.Generators`) | — | — |
| Cache | Valkey (Aspire) ou `InMemoryRedisStore`, via `IRedisStore` com `BeetleX.Redis` | 1.4.24 | sem versão desde mai. 2024 (ver tema 5) |

## Servidor

### 1. Tick e modelo de execução (ADR-001; S1-01, S2-02)

**Problema.** A linha de base mostra que o problema está no **período** do tick e não no trabalho que ele faz.
Com 50 bots o tick leva menos de 1 ms no p99, mas há períodos de mais de 1 s sem tick, e o p50 do período é
~15 ms quando devia ser 10 ms. O tick dorme com `Task.Delay` (`GameServer.cs`, linha ~126) e partilha o thread
pool e a fila de timers com as threads de envio de cada ligação (`Task.Delay(1)` em `Connection.cs`). No
Windows, `Task.Delay`, `System.Threading.Timer` e `PeriodicTimer` têm a resolução do relógio do sistema
(~15,6 ms), e o `timeBeginPeriod(1)` não muda isto
([dotnet-api-docs#7706](https://github.com/dotnet/dotnet-api-docs/issues/7706), consultado 20 dez. 2026).

**Recomendação: adotar no S1-01** (`server-core-engineer`, S).

- O tick corre numa **thread dedicada** (`new Thread(..., IsBackground = true)`), fora do thread pool. Assim
  um thread pool cheio de handlers, envios ou I/O deixa de o atrasar. É também o que torna o assert
  "só a thread de simulação mexe no mundo" do S1-01 fácil de escrever: basta comparar com o `ManagedThreadId`.
- A espera é calculada a partir de um **prazo**, e não com um sono fixo: o próximo tick está marcado para
  `inicio + n × período`, e quando um tick se atrasa os seguintes não acumulam o atraso.
- No Windows, a espera usa um timer de alta resolução: `CreateWaitableTimerExW` com
  `CREATE_WAITABLE_TIMER_HIGH_RESOLUTION` (Windows 10 1803 e seguintes,
  [documentação Win32](https://learn.microsoft.com/en-us/windows/win32/api/synchapi/nf-synchapi-createwaitabletimerexw)).
  São umas 20 linhas de P/Invoke. Foi o que o Go 1.23 fez para passar de ~15,6 ms para ~0,5 ms
  ([Go blog da Microsoft, 1 out. 2024](https://devblogs.microsoft.com/go/high-resolution-timers-windows/)).
  No Linux (produção) o sono normal com prazo deve chegar; o `qa-performance` confirma com o LoadTest.
  Alternativa em NuGet: QuickTickLib 3.0.0 ([nuget](https://www.nuget.org/packages/QuickTickLib/)). Não
  verifiquei a licença nem quem a mantém, e não compensa uma dependência para 20 linhas.
- `Channel<T>` (já decidido no ADR-001): `BoundedChannelOptions { SingleReader = true, SingleWriter = true }`
  por ligação. O tick esvazia a fila com `TryRead`, sem `await`, como pede a regra 2. Quando a fila enche, a
  política é fechar a ligação ou descartar, nunca esperar
  ([Channels](https://learn.microsoft.com/en-us/dotnet/core/extensions/channels), consultado 20 dez. 2026).
  Não é preciso nada novo.
- `System.Threading.Lock` (.NET 9): substitui `lock (object)` nos poucos locks que ficam fora do tick, como o
  registo de ligações ou a party até ao S1-01. É uma troca mecânica, a fazer quando se mexer nesses ficheiros
  ([API](https://learn.microsoft.com/en-us/dotnet/api/system.threading.lock)). Veredicto: adotar ao passar.
- **Runtime async (.NET 11)**: opt-in com `<Features>runtime-async=on</Features>`. As bibliotecas do .NET já
  vêm compiladas assim. Promete stack traces limpas, menos alocações nas continuações e menos custo de
  `ExecutionContext` ([runtime .NET 11](https://learn.microsoft.com/en-us/dotnet/core/whats-new/dotnet-11/runtime)).
  No nosso caso só toca a rede e a persistência, porque o tick não faz `await`. Veredicto: **experimentar no
  Sprint 2**, num PR que só mexe no `Directory.Build.props` e corre o LoadTest antes e depois (alocação/s,
  GC). Volta-se atrás com `<UseRuntimeAsync>false</UseRuntimeAsync>`.
  *Nota do `producer` (20 dez. 2026): este parágrafo usa dois interruptores diferentes,
  `<Features>runtime-async=on</Features>` para ligar e `<UseRuntimeAsync>` para desligar. O S2-15 confirma
  qual o SDK do `global.json` aceita e usa o mesmo nos dois sentidos.*

### 2. GC (S0-06, S2-02)

**Problema.** Com 250 bots a linha de base mediu 2 s de pausas de GC em 5 min e coleções gen2 a crescer
(9 → 20), com só 3,5 MB/s alocados. Essa medição correu com **Server GC**: o servidor vive no processo
`QuantumCore.LoadTest serve`, que tem `<ServerGarbageCollection>true`, tal como o `Single` (SDK Web). O `Game`, que é o executável de produção, usa `Microsoft.NET.Sdk` sem
`ServerGarbageCollection` (nem `runtimeconfig.template.json`), e por isso corre com **Workstation GC**.
No .NET 9 o Server GC passou a usar o DATAS por omissão: adapta o número de heaps ao tamanho da aplicação, e
desliga-se com `DOTNET_GCDynamicAdaptationMode=0`
([DATAS](https://learn.microsoft.com/en-us/dotnet/standard/garbage-collection/datas), consultado 20 dez. 2026).

**Recomendação: adotar já** (`qa-performance`, S, só medição). Corre o LoadTest com 250 bots em três
configurações: Workstation concorrente, Server com DATAS, Server sem DATAS (mudando o
`ServerGarbageCollection` do LoadTest e, para o DATAS, `DOTNET_GCDynamicAdaptationMode=0` no processo `serve`). Mede o tick p99/máx,
o período do tick e as pausas. A configuração escolhida fica escrita no `Game.csproj`, no `Single.csproj` e no
LoadTest, para a medição e a produção serem a mesma coisa. Se as pausas gen2 continuarem, o próximo passo é um
`dotnet-trace` (já previsto no relatório de desempenho), não outra biblioteca.

### 3. Rede (S1-06, S2-01; ADR-001 passos 1 e 3)

**Problema.** Cada ligação usa `TcpClient.GetStream()`. O envio faz `WriteAsync` + `FlushAsync` **por pacote**
numa thread que acorda com `Task.Delay(1)`. Com 250 bots são ~62 000 pacotes/s a sair, e é isso que domina a
ida e volta do chat (p99 826 ms). Do lado da receção, o S1-06 pede um limite do buffer.

**Recomendação: adotar `System.IO.Pipelines` no S2-01, e no S1-06 se ainda não estiver feito**
(`server-core-engineer` com o `protocol-engineer`, M). Faz parte do shared framework e não traz dependência nova
([System.IO.Pipelines](https://learn.microsoft.com/en-us/dotnet/standard/io/pipelines), atualizado 31 mar. 2026).

> Nota (PR #227, dez. 2026): no S2-01 a leitura ficou com uma leitura por lote e um buffer fixo por ligação, sem `PipeReader`; o protótipo do Pipelines ganhou pouco (razão e números no PR).

- Receção: um `PipeReader` por ligação. O framing passa a trabalhar sobre `ReadOnlySequence<byte>`, o que
  resolve pacotes partidos e colados sem copiar. O limite do S1-06 fica em dois sítios: o tamanho máximo de
  pacote, verificado antes de esperar por mais bytes, e o `PauseWriterThreshold`, que trava a leitura do
  socket quando a fila não é consumida (backpressure). A documentação avisa que, sem tamanho máximo de
  mensagem, o leitor bufferiza até dar `OutOfMemoryException`: é exatamente o caso do S1-06.
- Envio: um `PipeWriter` por ligação. O tick serializa diretamente no `GetSpan`/`Advance` e faz um
  `FlushAsync` por ligação por tick, que é o passo 3 do ADR-001. O `PipeWriter` não é thread-safe, e isso
  encaixa na regra 1: só o tick escreve. Acaba também a thread de envio por ligação.
- Alternativas:
  - Kestrel `ConnectionHandler` (`UseConnectionHandler<T>`): dá Pipelines, transporte e limites de ligação
    feitos ([ConnectionHandler](https://learn.microsoft.com/en-us/dotnet/api/microsoft.aspnetcore.connections.connectionhandler)).
    Obriga o `Game` a passar a host ASP.NET. Veredicto: **esperar**; volta à mesa se a gestão manual do
    socket der trabalho.
  - `SocketAsyncEventArgs`: **não**. O `Socket.ReceiveAsync(Memory<byte>)`/`SendAsync` com `ValueTask` já
    reutiliza o estado internamente, e o SAEA só acrescenta complexidade.
  - io_uring no Linux: **esperar**. O PR que o trazia para `System.Net.Sockets`
    ([dotnet/runtime#124374](https://github.com/dotnet/runtime/pull/124374), "[WIP] Use io_uring for sockets on
    Linux", aberto a 13 fev. 2026) foi **fechado sem merge** (última atualização a 25 mai. 2026). As
    alternativas de terceiros (ex.: [ioxide](https://www.nuget.org/packages/ioxide/)) estão em versões 0.x
    experimentais. O nosso gargalo é o flush por pacote, não o epoll.

### 4. Serialização (S2-03, regra 5)

**Problema.** O ADR-001 pede despacho sem reflection e sem alocações por pacote. O gerador de serializadores
já existe.

**Recomendação: manter o gerador e estendê-lo** (`protocol-engineer`, no S2-03). O gerador passa a emitir
também o despacho (`switch` por header) e escrita para `IBufferWriter<byte>`/`Span<byte>`, que é o que o
`PipeWriter` dá, com `BinaryPrimitives` para os inteiros little-endian. Não há biblioteca de serialização
que sirva: o formato é fixo pelo client (regra 4). Isso deixa de fora MessagePack, MemoryPack e protobuf.
O `MessagePack` que já está no repo não é para o protocolo.

### 5. Persistência e cache (S1-03/ADR-003, S1-42, S1-43)

**EF Core 11** (nov. 2026): para bases de dados relacionais, as novidades são de LINQ/SQL, complex types,
migrações e vetores do SQL Server. Não há bulk insert nem upsert relacional novos
([EF Core 11](https://learn.microsoft.com/en-us/ef/core/what-is-new/ef-core-11.0/whatsnew), atualizado 14 dez. 2026).
Para o lote do ADR-003 (`DELETE ... IN`, upsert de itens, `UPDATE` de jogadores, um `COMMIT`) chegam o
`ExecuteDelete`/`ExecuteUpdate` e o batching do `SaveChanges`.

- **Dapper**: não. Ficávamos com duas formas de aceder aos dados e três dialetos SQL à mão
  (SQLite/MySQL/PostgreSQL), para um lote de 256 linhas.
- **Compiled models**: não por agora. O modelo é pequeno e o arranque (meta < 10 s) não depende disto.
- **Provider MySQL**: o repo usa o fork `Microting.EntityFrameworkCore.MySql` 11.0.1 (MIT, último push a
  15 dez. 2026). O Pomelo original está parado na
  [9.0.0](https://github.com/PomeloFoundation/Pomelo.EntityFrameworkCore.MySql/releases) (17 ago. 2025). Não há
  nada a fazer, mas é uma dependência a vigiar: um só mantenedor a seguir o EF Core.

**Cliente Redis: experimentar** (`persistence-engineer`, S). O `RedisStore`/`RedisSubscriber`/`RedisListWrapper`
usam `BeetleX.Redis` 1.4.24 (Apache-2.0). A última versão no NuGet é de 9 mai. 2024 e o último push no
[repositório](https://github.com/beetlex-io/BeetleX.Redis) de 18 jul. 2024. O ADR-003 põe a cache no caminho
de cada lote, e uma biblioteca parada nesse caminho é um risco. A alternativa de facto é o
[StackExchange.Redis](https://github.com/StackExchange/StackExchange.Redis/releases) 3.6.0 (MIT, 18 dez. 2026),
que funciona com Valkey e Garnet. O spike: uma implementação de `IRedisStore` com StackExchange.Redis, a correr
os `Core.Caching.Tests` contra o Testcontainers.Redis que já existe, e um benchmark com o write-behind.
A troca só avança se os testes passarem e o benchmark não regredir.

**Servidor de cache:**
- **Valkey**: manter. Já está no Aspire; última versão [9.2.2](https://github.com/valkey-io/valkey/releases)
  (9 dez. 2026).
- **Garnet** (Microsoft Research, MIT; [v2.2.15](https://github.com/microsoft/garnet/releases), 8 dez. 2026; artigo
  no VLDB 2026): compatível com clientes Redis e escrito em .NET. Veredicto: **esperar**. À nossa escala não
  ganha nada ao Valkey. Pode servir um dia para correr uma cache RESP real dentro do processo nos E2E, no
  lugar do `InMemoryRedisStore`, mas a correção de thread-safety desse store já está no PR #42.

### 6. Observabilidade (S1-01, S2-01, ADR-003)

Já temos OpenTelemetry com exportador OTLP, o meter `QuantumCore:Game` e o painel do Aspire. **Não é preciso
nenhuma dependência nova.** Recomendação: **adotar ao passar**, em cada item, as métricas que provam o
critério de aceitação desse item, com `System.Diagnostics.Metrics`:

| Métrica | Item |
|---|---|
| Profundidade da fila de entrada por ligação (máx. por tick) | S1-01 |
| Ligações fechadas por fila cheia ou buffer acima do limite | S1-06 |
| `Pending` do write-behind | ADR-003 (já previsto) |
| Bytes e flushes por tick | S2-01 |

Para testar as métricas há o `MetricCollector<T>` e o `FakeLogger` do `Microsoft.Extensions.Diagnostics.Testing`
(11.1.0, Microsoft, MIT), que é da mesma família do `TimeProvider.Testing` que já usamos. Prometheus e
Grafana só fazem falta quando houver deploy (Fase 3, `devops-sre`); até lá, o painel do Aspire e o
`dotnet-counters` chegam.

### 7. Testes (S1-03, S1-12, S1-14; meta "0 perdas/dupes em 10 000 operações" da Fase 1)

- **Testes por propriedades: experimentar** (`persistence-engineer` ou `qa-automation`, S). O
  [CsCheck](https://github.com/AnthonyLloyd/CsCheck) 5.0.2 (Apache-2.0, último push a 15 dez. 2026) gera
  sequências aleatórias de operações (drop, pickup, venda, troca, crash) e verifica um modelo simples
  (ex.: o total de cada item por jogador). Quando um teste falha, reduz a sequência ao caso mínimo (shrinking)
  e dá a semente para o repetir. Também tem verificação de concorrência, útil até o S1-01 acabar com as
  corridas. O caminho mais simples, sem dependência, é um ciclo com `new Random(semente)` em xUnit; o CsCheck
  compensa quando for preciso o caso mínimo. O [FsCheck](https://github.com/fscheck/FsCheck) (BSD-3) faz o
  mesmo, mas nasceu para F# e em C# usa-se pior.
- **Verify (snapshots)**: não, para os pacotes. A regra 4 pede bytes esperados explícitos ao lado da struct
  C++, e um snapshot aprovado esconde o layout.
- **Testcontainers**: já está e é a versão mais recente; o S1-43 só precisa de o usar nos três providers.

### 8. Segurança (ADR-002; S2-09, S2-10, S2-12)

- **Cifra (S2-12)**: o pacote mantido do BouncyCastle é o `BouncyCastle.Cryptography` (2.7.0, MIT), não o
  antigo `BouncyCastle`. Se um dia avançar a opção D, `AesGcm` e `ChaCha20Poly1305` já vêm no .NET
  (`System.Security.Cryptography`), e a troca de chaves pode ser `ECDiffieHellman` (P-256), também já
  incluída. Não é preciso uma biblioteca para a parte moderna.
- **Rate limiting (S2-09, S2-10)**: para a auth (por IP e por conta, entre ligações), o
  `PartitionedRateLimiter` do `System.Threading.RateLimiting` (11.0.1, Microsoft) com `TokenBucket`/`FixedWindow`
  dá janelas e partições feitas, e tem `AttemptAcquire` síncrono. Dentro do tick (chat e comandos por
  ligação, S2-10), um contador por ligação com janela chega: são poucas linhas, sem locks, porque só o tick
  lhe mexe. Veredicto: **experimentar no S2-09**.

### 9. Deploy

Aspire 17 já orquestra MySQL, Valkey, auth e game em desenvolvimento; basta subir a patch (17.0.0 → 17.0.2).
Para produção, o SDK publica imagens OCI sem Dockerfile (`dotnet publish /t:PublishContainer`). Fica para o
`devops-sre` na Fase 3; não pesa no Sprint 1 nem no 2.

**NativeAOT no servidor: não.** O ganho do AOT está no arranque e na memória, não no tick. E o repo usa
precisamente o que o AOT não suporta: o scan de assemblies do Scrutor no DI, reflection no `PacketManager`
(até ao S2-03), plugins e EF Core com três providers.

## Client (ADR-002 opção D, S0-10)

O que já sabemos (ADR-002): o source do client do Ulthar SF v2 está **fora do repo**, é uma solução antiga de
Visual Studio com Crypto++ e Python 2.7 embutido, e ninguém o compilou ainda. O renderer original do Metin2 é
Direct3D 8.

O que a comunidade faz hoje (consultado 20 dez. 2026; fontes de fórum e de repositórios comunitários, não
primárias):

- **Toolchain:** há forks do client que compilam com CMake + vcpkg e opcionalmente Ninja, com renderer
  Direct3D 9 e as DLLs `d3dx9` vindas do vcpkg. Um deles tem um commit recente
  "Windows x64 build on the upstream python3 port"
  ([The Old Metin2 Project, client](https://git.old-metin2.com/metin2/client); a página recusou o acesso
  automático, por isso a descrição vem do resultado da pesquisa). Há um guia antigo de vcpkg para o source
  com Python 2.7.18 ([Metin2Dev #24415](https://metin2.dev/topic/24415-how-to-building-the-source-code-without-the-extern-vcpkg-method/)).
  Há também pacotes "avançados", comerciais ou fechados, que anunciam x64, D3D9Ex, CMake e Python 3.12/3.14
  ([Metin2Zone](https://metin2zone.net/index.php?/topic/32991-the-most-advanced-metin2-project-stable-modern-high-performance/)).
- **Python 2.7 → 3:** o Python 2.7 chegou ao fim de vida a 1 jan. 2020
  ([python.org](https://www.python.org/doc/sunset-python-2/)). Migrar mexe em todo o `root`/`uiscript` e nos
  módulos C++ expostos ao Python (strings bytes/unicode, API C). É trabalho L ou maior, e só faz sentido com o
  fork do client.
- **Direct3D 8 em máquinas modernas, sem recompilar:**
  - [DXVK](https://github.com/doitsujin/dxvk) (licença zlib; [v3.2.1](https://github.com/doitsujin/dxvk/releases),
    8 dez. 2026) inclui o D8VK (D3D8 → Vulkan) desde a 2.4, de julho de 2024
    ([notas da 2.4](https://github.com/doitsujin/dxvk/releases); [d8vk](https://github.com/AlpyneDreams/d8vk)).
  - O dgVoodoo2 (gratuito, código fechado) traduz D3D8/9 para D3D11/12; há versões 2.87.x em 2026
    ([SourceForge](https://sourceforge.net/app/dgvoodoo2/), consultado 20 dez. 2026). Não confirmei os termos
    de redistribuição.
- **Ferramentas de packs (`.eix`/`.epk`):** as que circulam derivam, quase todas, do source vazado.

O que isto implica:

- **Opção D da ADR-002:** o risco técnico "ninguém o compilou" é menor do que parecia, porque há quem compile
  o client com toolchains atuais. O custo passa para a manutenção (um segundo produto com patcher) e para o
  risco legal, que não muda: estes forks continuam a ser obras derivadas do source vazado, chamem-se
  "open source" ou não. A decisão continua a depender das três condições da ADR-002.
- **S0-10 (`client-engineer`):** primeiro tenta compilar o source do Ulthar **tal como está**, com o toolset
  atual do Visual Studio (atualização da solução, sem portar para CMake), e regista os erros e as
  dependências que faltam. Não se porta nada para Python 3, D3D9 ou x64 nesta fase. Não se copia código, nem
  patches dos forks da comunidade, para o nosso repo (regra 9); ler os forks para aprender é decisão do
  Hélder.
- **S0-02 e testers: experimentar o DXVK e o dgVoodoo2** como solução para quem tenha problemas de gráficos
  ou de ecrã no Windows 11. Ficam documentados em `docs/client/`, e cada jogador instala o wrapper; não somos
  nós a distribuí-lo. Não mexem no binário, por isso não aumentam o risco legal.
- **64 bits:** não. Só com o fork do client, e um client old-school não precisa de mais de 2–4 GB.

## Top 5 para o próximo sprint

| # | O quê | Item | Dono | Esforço | Veredicto |
|---|---|---|---|---|---|
| 1 | Tick numa thread dedicada com espera por prazo; timer de alta resolução no Windows (`CREATE_WAITABLE_TIMER_HIGH_RESOLUTION`) | S1-01 (ADR-001 passo 1) | server-core-engineer | S | adotar |
| 2 | GC explícito e igual no `Game`, no `Single` e no LoadTest, escolhido por medição: Workstation vs Server/DATAS vs Server sem DATAS | S0-06 / S2-02 | qa-performance | S | adotar |
| 3 | `System.IO.Pipelines` na ligação: limite do buffer de receção e um flush por ligação por tick | S1-06, S2-01 | server-core-engineer + protocol-engineer | M | adotar |
| 4 | Spike `StackExchange.Redis` no lugar do `BeetleX.Redis` (sem versões desde 2024), atrás do `IRedisStore` | S1-03 / ADR-003 (item novo) | persistence-engineer | S | experimentar |
| 5 | Testes por propriedades (CsCheck) para o write-behind e os itens: sequências aleatórias com crash, 0 perdas e 0 dupes | S1-03, S1-12, S1-14 | persistence-engineer / qa-automation | S | experimentar |

A seguir a estes: runtime async (Sprint 2, S), métricas por item (ao passar) e o `PartitionedRateLimiter` no
S2-09.

Itens novos para o `producer` (o `tech-scout` não mexe no BACKLOG). No BACKLOG: S1-46 (GC), S1-47 (Redis),
S2-15 (runtime async) e S1-48 (CsCheck, o 5.º do top 5):

| Título | Dono | Est. | Critério de aceitação |
|---|---|---|---|
| Configuração de GC explícita e igual no `Game`, no `Single` e no LoadTest, escolhida por medição | qa-performance | S | Relatório em `docs/qa/` com as três configurações a 250 bots (tick p99/máx, período, pausas); `Game`, `Single` e LoadTest com a mesma escolha |
| Spike: `IRedisStore` com StackExchange.Redis | persistence-engineer | S | `Core.Caching.Tests` verdes com Testcontainers.Redis; benchmark do write-behind sem regressão > 5 %; decisão no PR |
| Experimentar runtime async (.NET 11) | qa-performance | S | LoadTest antes/depois com alocação/s e GC; decisão no PR |

## O que não recomendamos

| Tecnologia | Motivo |
|---|---|
| NativeAOT no servidor | Ganho no arranque e na memória, não no tick; incompatível com Scrutor, reflection, plugins e EF Core com três providers |
| Frameworks de actors (Orleans, Akka.NET, Proto.Actor) | O ADR-001 já decidiu uma thread de simulação sem partilha; um framework acrescenta um modelo e uma dependência estrutural sem resolver nada que o `Channel<T>` não resolva |
| io_uring agora | O PR do runtime foi fechado sem merge; as bibliotecas de terceiros estão em 0.x; o gargalo é o flush por pacote |
| `SocketAsyncEventArgs` | API antiga e complexa; `Socket` com `ValueTask` e `Pipelines` já reutilizam estado |
| Kestrel `ConnectionHandler` (por agora) | Obriga o `Game` a ser host ASP.NET; esperar até a gestão manual do socket dar trabalho |
| Dapper ou bibliotecas de bulk | Duas formas de aceder aos dados e SQL por dialeto para lotes de 256 linhas; o EF Core chega |
| Garnet no lugar do Valkey | Nada a ganhar à nossa escala; o Valkey já está no Aspire |
| MessagePack/MemoryPack/protobuf no protocolo | O formato é fixo pelo client (regra 4) |
| Verify para pacotes | Os snapshots escondem o layout; a regra 4 pede bytes explícitos ao lado da struct C++ |
| Portar o client para Python 3, D3D9/11 ou x64 agora | Trabalho L+ que só faz sentido com o fork da opção D, que ainda não está decidida, e aumenta o risco legal |
| Copiar forks, patches ou ferramentas de packs da comunidade para o repo | Derivam do source vazado (regra 9) |

## Temas que saltei e porquê

- **Kubernetes, service mesh, gRPC entre auth e game:** são problemas de operação a várias máquinas; hoje há
  um processo de auth e um de jogo. Ficam para a Fase 3, se lá chegarmos.
- **Anti-cheat com ML ou deteção de bots por modelo:** sem dados de jogadores reais não há o que treinar; a
  validação no servidor (S1-05, S2-04) vem primeiro.
- **Painel de GM web (Blazor e afins):** é da Fase 3 e não tem item no Sprint 1 nem no 2.
- **Bases de dados alternativas (ScyllaDB, event sourcing):** o ADR-003 resolve a durabilidade com o que já
  temos; mudar de BD é uma reescrita sem problema medido que a justifique.
