# Technologies for the server and the client — December 2026

Date: 20 Dec 2026 · Author: `tech-scout` · Code read: `main` (`origin/main` on 20 Dec 2026), ADR-003 of PR #39
and `docs/qa/performance-2026-12-20.md`. Read-only research: I did not run builds or tests.

Scope: what has an impact on **Sprint 1 and Sprint 2** (ADR-001 steps 1 to 5, ADR-003, ADR-002, S0-10).
Dates of the sources: the publication date when the page shows it; otherwise "consulted 20 Dec 2026".

## Summary

- **The stack is already modern.** .NET 11, EF Core 11, Aspire 17, OpenTelemetry 1.22, Testcontainers 4.17,
  xUnit v3 with Microsoft.Testing.Platform and BenchmarkDotNet are already in the repo. What is missing is not new libraries:
  it is making good use of what already comes with .NET, above all `System.IO.Pipelines` and a thread of its own for the tick.
- **Two findings in the repo itself:**
  1. `Game` (production) uses the SDK `Microsoft.NET.Sdk` without `ServerGarbageCollection` and so runs with
     **Workstation GC**. The baseline ran with **Server GC** (`QuantumCore.LoadTest serve` has
     `ServerGarbageCollection`, and `Single` uses the Web SDK). That is, the baseline does not measure the production GC.
  2. The Redis client (`BeetleX.Redis` 1.4.24) has had no releases since May 2024.
- **Client:** the community already builds the client with CMake and vcpkg, Direct3D 9 and even Python 3 and 64 bits. This
  reduces the technical risk of option D of ADR-002, but not the legal risk: all those projects derive from the
  leaked source. For now, what pays off are the Direct3D 8 wrappers (DXVK, dgVoodoo2), which are installed
  per player and do not touch the binary.

## What is already in the repo (so as not to propose it again)

| Area | What we have | Version in the repo | Latest version (source) |
|---|---|---|---|
| Runtime | .NET 11 (`src/global.json`: 11.0.100, `rollForward: latestMinor`) | 11.0.x | GA in Nov 2026 ([What's new in .NET 11 runtime](https://learn.microsoft.com/en-us/dotnet/core/whats-new/dotnet-11/runtime), updated 10 Dec 2026) |
| ORM | EF Core 11, SQLite/MySQL (Microting)/PostgreSQL | 11.0.x | [EF Core 11](https://learn.microsoft.com/en-us/ef/core/what-is-new/ef-core-11.0/whatsnew), Nov 2026 |
| Dev orchestration | Aspire (`AppHost/apphost.cs`: MySQL + Valkey + auth + game) | 17.0.0 | [v17.0.2](https://github.com/dotnet/aspire/releases), 16 Dec 2026 |
| Observability | OpenTelemetry (OTLP, runtime, EF Core), meter `QuantumCore:Game` with `TickDuration` | 1.22.0 | [core-1.22.0](https://github.com/open-telemetry/opentelemetry-dotnet/releases), 14 Dec 2026 |
| Tests | xUnit v3, MTP, Testcontainers (MySQL, PostgreSQL, Redis), NSubstitute, `TimeProvider.Testing` | 4.17.0 | [4.17.0](https://github.com/testcontainers/testcontainers-dotnet/releases), 16 Nov 2026 |
| Benchmarks | BenchmarkDotNet in `Game.Benchmarks` | 0.15.8 | — |
| Serialization | Own code generator (`QuantumCore.Protocol.Generators`) | — | — |
| Cache | Valkey (Aspire) or `InMemoryRedisStore`, through `IRedisStore` with `BeetleX.Redis` | 1.4.24 | no release since May 2024 (see topic 5) |

## Server

### 1. Tick and execution model (ADR-001; S1-01, S2-02)

**Problem.** The baseline shows that the problem is in the **period** of the tick and not in the work it does.
With 50 bots the tick takes less than 1 ms at p99, but there are periods of more than 1 s without a tick, and the p50 of the period is
~15 ms when it should be 10 ms. The tick sleeps with `Task.Delay` (`GameServer.cs`, line ~126) and shares the thread
pool and the timer queue with the send threads of each connection (`Task.Delay(1)` in `Connection.cs`). On
Windows, `Task.Delay`, `System.Threading.Timer` and `PeriodicTimer` have the system clock's resolution
(~15.6 ms), and `timeBeginPeriod(1)` does not change this
([dotnet-api-docs#7706](https://github.com/dotnet/dotnet-api-docs/issues/7706), consulted 20 Dec 2026).

**Recommendation: adopt in S1-01** (`server-core-engineer`, S).

- The tick runs on a **dedicated thread** (`new Thread(..., IsBackground = true)`), outside the thread pool. That way
  a thread pool full of handlers, sends or I/O stops delaying it. It is also what makes the assert
  "only the simulation thread touches the world" of S1-01 easy to write: just compare with `ManagedThreadId`.
- The wait is computed from a **deadline**, and not with a fixed sleep: the next tick is scheduled for
  `start + n × period`, and when a tick runs late the following ones do not accumulate the delay.
- On Windows, the wait uses a high-resolution timer: `CreateWaitableTimerExW` with
  `CREATE_WAITABLE_TIMER_HIGH_RESOLUTION` (Windows 10 1803 and later,
  [Win32 documentation](https://learn.microsoft.com/en-us/windows/win32/api/synchapi/nf-synchapi-createwaitabletimerexw)).
  It is about 20 lines of P/Invoke. It is what Go 1.23 did to go from ~15.6 ms to ~0.5 ms
  ([Microsoft's Go blog, 1 Oct 2024](https://devblogs.microsoft.com/go/high-resolution-timers-windows/)).
  On Linux (production) a normal sleep with a deadline should be enough; the `qa-performance` confirms with the LoadTest.
  Alternative on NuGet: QuickTickLib 3.0.0 ([nuget](https://www.nuget.org/packages/QuickTickLib/)). I did not
  check the license or who maintains it, and a dependency is not worth it for 20 lines.
- `Channel<T>` (already decided in ADR-001): `BoundedChannelOptions { SingleReader = true, SingleWriter = true }`
  per connection. The tick empties the queue with `TryRead`, without `await`, as rule 2 asks. When the queue fills up, the
  policy is to close the connection or discard, never to wait
  ([Channels](https://learn.microsoft.com/en-us/dotnet/core/extensions/channels), consulted 20 Dec 2026).
  Nothing new is needed.
- `System.Threading.Lock` (.NET 9): replaces `lock (object)` in the few locks that stay outside the tick, such as the
  connection registry or the party until S1-01. It is a mechanical swap, to be done when those files are touched
  ([API](https://learn.microsoft.com/en-us/dotnet/api/system.threading.lock)). Verdict: adopt in passing.
- **Runtime async (.NET 11)**: opt-in with `<Features>runtime-async=on</Features>`. The .NET libraries
  already come compiled this way. It promises clean stack traces, fewer allocations in continuations and a lower
  `ExecutionContext` cost ([.NET 11 runtime](https://learn.microsoft.com/en-us/dotnet/core/whats-new/dotnet-11/runtime)).
  In our case it only touches the network and persistence, because the tick does not `await`. Verdict: **try it in
  Sprint 2**, in a PR that only touches `Directory.Build.props` and runs the LoadTest before and after (allocation/s,
  GC). It is rolled back with `<UseRuntimeAsync>false</UseRuntimeAsync>`.
  *Note from the `producer` (20 Dec 2026): this paragraph uses two different switches,
  `<Features>runtime-async=on</Features>` to turn it on and `<UseRuntimeAsync>` to turn it off. S2-15 confirms
  which one the `global.json` SDK accepts and uses the same one in both directions.*

### 2. GC (S0-06, S2-02)

**Problem.** With 250 bots the baseline measured 2 s of GC pauses in 5 min and gen2 collections growing
(9 → 20), with only 3.5 MB/s allocated. That measurement ran with **Server GC**: the server lives in the process
`QuantumCore.LoadTest serve`, which has `<ServerGarbageCollection>true`, just like `Single` (Web SDK). `Game`, which is the production executable, uses `Microsoft.NET.Sdk` without
`ServerGarbageCollection` (nor `runtimeconfig.template.json`), and so runs with **Workstation GC**.
In .NET 9 Server GC started using DATAS by default: it adapts the number of heaps to the size of the application, and
it is turned off with `DOTNET_GCDynamicAdaptationMode=0`
([DATAS](https://learn.microsoft.com/en-us/dotnet/standard/garbage-collection/datas), consulted 20 Dec 2026).

**Recommendation: adopt now** (`qa-performance`, S, measurement only). Run the LoadTest with 250 bots in three
configurations: concurrent Workstation, Server with DATAS, Server without DATAS (changing the LoadTest's
`ServerGarbageCollection` and, for DATAS, `DOTNET_GCDynamicAdaptationMode=0` in the `serve` process). Measure the tick p99/max,
the tick period and the pauses. The chosen configuration is written in `Game.csproj`, `Single.csproj` and the
LoadTest, so that the measurement and production are the same thing. If the gen2 pauses continue, the next step is a
`dotnet-trace` (already foreseen in the performance report), not another library.

### 3. Network (S1-06, S2-01; ADR-001 steps 1 and 3)

**Problem.** Each connection uses `TcpClient.GetStream()`. The send does `WriteAsync` + `FlushAsync` **per packet**
on a thread that wakes up with `Task.Delay(1)`. With 250 bots it is ~62,000 packets/s going out, and that is what dominates the
chat round trip (p99 826 ms). On the receive side, S1-06 asks for a buffer limit.

**Recommendation: adopt `System.IO.Pipelines` in S2-01, and in S1-06 if it is not done yet**
(`server-core-engineer` with the `protocol-engineer`, M). It is part of the shared framework and brings no new dependency
([System.IO.Pipelines](https://learn.microsoft.com/en-us/dotnet/standard/io/pipelines), updated 31 Mar 2026).

> Note (PR #227, Dec 2026): in S2-01 the read ended up with one read per batch and a fixed buffer per connection, without `PipeReader`; the Pipelines prototype gained little (reason and numbers in the PR).

- Receive: one `PipeReader` per connection. Framing now works over `ReadOnlySequence<byte>`, which
  solves split and merged packets without copying. The S1-06 limit sits in two places: the maximum packet
  size, checked before waiting for more bytes, and the `PauseWriterThreshold`, which stops reading from the
  socket when the queue is not consumed (backpressure). The documentation warns that, without a maximum message
  size, the reader buffers until `OutOfMemoryException`: it is exactly the S1-06 case.
- Send: one `PipeWriter` per connection. The tick serializes directly into `GetSpan`/`Advance` and does one
  `FlushAsync` per connection per tick, which is step 3 of ADR-001. The `PipeWriter` is not thread-safe, and that
  fits rule 1: only the tick writes. The send thread per connection also goes away.
- Alternatives:
  - Kestrel `ConnectionHandler` (`UseConnectionHandler<T>`): gives Pipelines, transport and connection limits
    ready-made ([ConnectionHandler](https://learn.microsoft.com/en-us/dotnet/api/microsoft.aspnetcore.connections.connectionhandler)).
    It forces `Game` to become an ASP.NET host. Verdict: **wait**; it comes back to the table if managing the
    socket by hand gets laborious.
  - `SocketAsyncEventArgs`: **no**. `Socket.ReceiveAsync(Memory<byte>)`/`SendAsync` with `ValueTask` already
    reuses state internally, and SAEA only adds complexity.
  - io_uring on Linux: **wait**. The PR that brought it to `System.Net.Sockets`
    ([dotnet/runtime#124374](https://github.com/dotnet/runtime/pull/124374), "[WIP] Use io_uring for sockets on
    Linux", opened 13 Feb 2026) was **closed without merge** (last updated 25 May 2026). The third-party
    alternatives (e.g. [ioxide](https://www.nuget.org/packages/ioxide/)) are in experimental 0.x versions. Our
    bottleneck is the flush per packet, not epoll.

### 4. Serialization (S2-03, rule 5)

**Problem.** ADR-001 asks for dispatch without reflection and without allocations per packet. The serializer generator
already exists.

**Recommendation: keep the generator and extend it** (`protocol-engineer`, in S2-03). The generator also starts
emitting the dispatch (`switch` by header) and writing to `IBufferWriter<byte>`/`Span<byte>`, which is what the
`PipeWriter` gives, with `BinaryPrimitives` for the little-endian integers. There is no serialization library
that fits: the format is fixed by the client (rule 4). That leaves out MessagePack, MemoryPack and protobuf.
The `MessagePack` that is already in the repo is not for the protocol.

### 5. Persistence and cache (S1-03/ADR-003, S1-42, S1-43)

**EF Core 11** (Nov 2026): for relational databases, the novelties are LINQ/SQL, complex types,
migrations and SQL Server vectors. There is no new relational bulk insert or upsert
([EF Core 11](https://learn.microsoft.com/en-us/ef/core/what-is-new/ef-core-11.0/whatsnew), updated 14 Dec 2026).
For the batch of ADR-003 (`DELETE ... IN`, item upsert, player `UPDATE`, one `COMMIT`)
`ExecuteDelete`/`ExecuteUpdate` and the `SaveChanges` batching are enough.

- **Dapper**: no. We would end up with two ways of accessing data and three SQL dialects by hand
  (SQLite/MySQL/PostgreSQL), for a batch of 256 rows.
- **Compiled models**: not for now. The model is small and startup (target < 10 s) does not depend on this.
- **MySQL provider**: the repo uses the fork `Microting.EntityFrameworkCore.MySql` 11.0.1 (MIT, last push on
  15 Dec 2026). The original Pomelo is stalled at
  [9.0.0](https://github.com/PomeloFoundation/Pomelo.EntityFrameworkCore.MySql/releases) (17 Aug 2025). There is
  nothing to do, but it is a dependency to watch: a single maintainer keeping up with EF Core.

**Redis client: try** (`persistence-engineer`, S). `RedisStore`/`RedisSubscriber`/`RedisListWrapper`
use `BeetleX.Redis` 1.4.24 (Apache-2.0). The latest version on NuGet is from 9 May 2024 and the last push in the
[repository](https://github.com/beetlex-io/BeetleX.Redis) was 18 Jul 2024. ADR-003 puts the cache on the path
of every batch, and a stalled library on that path is a risk. The de facto alternative is
[StackExchange.Redis](https://github.com/StackExchange/StackExchange.Redis/releases) 3.6.0 (MIT, 18 Dec 2026),
which works with Valkey and Garnet. The spike: an implementation of `IRedisStore` with StackExchange.Redis, running
the `Core.Caching.Tests` against the Testcontainers.Redis that already exists, and a benchmark with the write queue (write-behind).
The swap only goes ahead if the tests pass and the benchmark does not regress.

**Cache server:**
- **Valkey**: keep. It is already in Aspire; latest version [9.2.2](https://github.com/valkey-io/valkey/releases)
  (9 Dec 2026).
- **Garnet** (Microsoft Research, MIT; [v2.2.15](https://github.com/microsoft/garnet/releases), 8 Dec 2026; paper
  at VLDB 2026): compatible with Redis clients and written in .NET. Verdict: **wait**. At our scale it
  gains nothing over Valkey. It may one day serve to run a real RESP cache inside the process in the E2E, in
  place of `InMemoryRedisStore`, but the thread-safety fix for that store is already in PR #42.

### 6. Observability (S1-01, S2-01, ADR-003)

We already have OpenTelemetry with an OTLP exporter, the meter `QuantumCore:Game` and the Aspire dashboard. **No new
dependency is needed.** Recommendation: **adopt in passing**, in each item, the metrics that prove the
acceptance criteria of that item, with `System.Diagnostics.Metrics`:

| Metric | Item |
|---|---|
| Depth of the input queue per connection (max per tick) | S1-01 |
| Connections closed by a full queue or a buffer above the limit | S1-06 |
| `Pending` of the write queue (write-behind) | ADR-003 (already foreseen) |
| Bytes and flushes per tick | S2-01 |

To test the metrics there are `MetricCollector<T>` and the `FakeLogger` of `Microsoft.Extensions.Diagnostics.Testing`
(11.1.0, Microsoft, MIT), which is of the same family as the `TimeProvider.Testing` we already use. Prometheus and
Grafana are only needed when there is a deploy (Phase 3, `devops-sre`); until then, the Aspire dashboard and
`dotnet-counters` are enough.

### 7. Tests (S1-03, S1-12, S1-14; Phase 1 goal "0 losses/dupes in 10,000 operations")

- **Property-based tests: try** (`persistence-engineer` or `qa-automation`, S). The
  [CsCheck](https://github.com/AnthonyLloyd/CsCheck) 5.0.2 (Apache-2.0, last push 15 Dec 2026) generates random
  sequences of operations (drop, pickup, sale, trade, crash) and checks a simple model
  (e.g. the total of each item per player). When a test fails, it shrinks the sequence to the minimal case (shrinking)
  and gives the seed to repeat it. It also has concurrency checking, useful until S1-01 ends the
  races. The simplest path, with no dependency, is a loop with `new Random(seed)` in xUnit; CsCheck
  pays off when the minimal case is needed. [FsCheck](https://github.com/fscheck/FsCheck) (BSD-3) does the
  same, but it was born for F# and is worse to use from C#.
- **Verify (snapshots)**: no, for the packets. Rule 4 asks for explicit expected bytes next to the C++
  struct, and an approved snapshot hides the layout.
- **Testcontainers**: already there and the latest version; S1-43 only needs to use it on the three providers.

### 8. Security (ADR-002; S2-09, S2-10, S2-12)

- **Cipher (S2-12)**: the maintained BouncyCastle package is `BouncyCastle.Cryptography` (2.7.0, MIT), not the
  old `BouncyCastle`. If option D ever goes ahead, `AesGcm` and `ChaCha20Poly1305` already come in .NET
  (`System.Security.Cryptography`), and the key exchange can be `ECDiffieHellman` (P-256), also already
  included. A library is not needed for the modern part.
- **Rate limiting (S2-09, S2-10)**: for the auth (per IP and per account, across connections), the
  `PartitionedRateLimiter` of `System.Threading.RateLimiting` (11.0.1, Microsoft) with `TokenBucket`/`FixedWindow`
  gives windows and partitions ready-made, and has a synchronous `AttemptAcquire`. Inside the tick (chat and commands per
  connection, S2-10), a counter per connection with a window is enough: it is a few lines, with no locks, because only the tick
  touches it. Verdict: **try it in S2-09**.

### 9. Deploy

Aspire 17 already orchestrates MySQL, Valkey, auth and game in development; just bump the patch (17.0.0 → 17.0.2).
For production, the SDK publishes OCI images without a Dockerfile (`dotnet publish /t:PublishContainer`). It is left to the
`devops-sre` in Phase 3; it does not weigh on Sprint 1 or 2.

**NativeAOT on the server: no.** The gain of AOT is in startup and memory, not in the tick. And the repo uses
precisely what AOT does not support: Scrutor's assembly scan in DI, reflection in `PacketManager`
(until S2-03), plugins and EF Core with three providers.

## Client (ADR-002 option D, S0-10)

What we already know (ADR-002): the source of the Ulthar SF v2 client is **outside the repo**, it is an old Visual
Studio solution with Crypto++ and embedded Python 2.7, and nobody has compiled it yet. The original Metin2 renderer
is Direct3D 8.

What the community does today (consulted 20 Dec 2026; forum and community repository sources, not
primary):

- **Toolchain:** there are client forks that compile with CMake + vcpkg and optionally Ninja, with a Direct3D 9
  renderer and the `d3dx9` DLLs coming from vcpkg. One of them has a recent commit
  "Windows x64 build on the upstream python3 port"
  ([The Old Metin2 Project, client](https://git.old-metin2.com/metin2/client); the page refused automated
  access, so the description comes from the search result). There is an old vcpkg guide for the source
  with Python 2.7.18 ([Metin2Dev #24415](https://metin2.dev/topic/24415-how-to-building-the-source-code-without-the-extern-vcpkg-method/)).
  There are also "advanced" packages, commercial or closed, that advertise x64, D3D9Ex, CMake and Python 3.12/3.14
  ([Metin2Zone](https://metin2zone.net/index.php?/topic/32991-the-most-advanced-metin2-project-stable-modern-high-performance/)).
- **Python 2.7 → 3:** Python 2.7 reached end of life on 1 Jan 2020
  ([python.org](https://www.python.org/doc/sunset-python-2/)). Migrating touches all of `root`/`uiscript` and the C++
  modules exposed to Python (bytes/unicode strings, C API). It is L work or bigger, and only makes sense with the
  client fork.
- **Direct3D 8 on modern machines, without recompiling:**
  - [DXVK](https://github.com/doitsujin/dxvk) (zlib license; [v3.2.1](https://github.com/doitsujin/dxvk/releases),
    8 Dec 2026) includes D8VK (D3D8 → Vulkan) since 2.4, from July 2024
    ([2.4 notes](https://github.com/doitsujin/dxvk/releases); [d8vk](https://github.com/AlpyneDreams/d8vk)).
  - dgVoodoo2 (free, closed source) translates D3D8/9 to D3D11/12; there are 2.87.x versions in 2026
    ([SourceForge](https://sourceforge.net/app/dgvoodoo2/), consulted 20 Dec 2026). I did not confirm the
    redistribution terms.
- **Pack tools (`.eix`/`.epk`):** the ones in circulation almost all derive from the leaked source.

What this implies:

- **Option D of ADR-002:** the technical risk "nobody compiled it" is smaller than it looked, because there are people compiling
  the client with current toolchains. The cost moves to maintenance (a second product with a patcher) and to the
  legal risk, which does not change: these forks are still derivative works of the leaked source, whether they call themselves
  "open source" or not. The decision still depends on the three conditions of ADR-002.
- **S0-10 (`client-engineer`):** first try to compile the Ulthar source **as it is**, with the current
  Visual Studio toolset (solution upgrade, without porting to CMake), and record the errors and the missing
  dependencies. Nothing is ported to Python 3, D3D9 or x64 in this phase. No code is copied, nor
  patches from community forks, into our repo (rule 9); reading the forks to learn is Hélder's decision.
- **S0-02 and testers: try DXVK and dgVoodoo2** as a solution for those who have graphics or screen problems
  on Windows 11. They are documented in `docs/client/`, and each player installs the wrapper; we are not the ones
  distributing it. They do not touch the binary, so they do not increase the legal risk.
- **64 bits:** no. Only with the client fork, and an old-school client does not need more than 2–4 GB.

## Top 5 for the next sprint

| # | What | Item | Owner | Effort | Verdict |
|---|---|---|---|---|---|
| 1 | Tick on a dedicated thread with a deadline wait; high-resolution timer on Windows (`CREATE_WAITABLE_TIMER_HIGH_RESOLUTION`) | S1-01 (ADR-001 step 1) | server-core-engineer | S | adopt |
| 2 | Explicit GC, the same in `Game`, `Single` and the LoadTest, chosen by measurement: Workstation vs Server/DATAS vs Server without DATAS | S0-06 / S2-02 | qa-performance | S | adopt |
| 3 | `System.IO.Pipelines` on the connection: receive buffer limit and one flush per connection per tick | S1-06, S2-01 | server-core-engineer + protocol-engineer | M | adopt |
| 4 | `StackExchange.Redis` spike in place of `BeetleX.Redis` (no releases since 2024), behind `IRedisStore` | S1-03 / ADR-003 (new item) | persistence-engineer | S | try |
| 5 | Property-based tests (CsCheck) for the write queue (write-behind) and the items: random sequences with a crash, 0 losses and 0 dupes | S1-03, S1-12, S1-14 | persistence-engineer / qa-automation | S | try |

After these: runtime async (Sprint 2, S), metrics per item (in passing) and the `PartitionedRateLimiter` in
S2-09.

New items for the `producer` (the `tech-scout` does not touch the BACKLOG). In the BACKLOG: S1-46 (GC), S1-47 (Redis),
S2-15 (runtime async) and S1-48 (CsCheck, the 5th of the top 5):

| Title | Owner | Est. | Acceptance criteria |
|---|---|---|---|
| Explicit GC configuration, the same in `Game`, `Single` and the LoadTest, chosen by measurement | qa-performance | S | Report in `docs/qa/` with the three configurations at 250 bots (tick p99/max, period, pauses); `Game`, `Single` and LoadTest with the same choice |
| Spike: `IRedisStore` with StackExchange.Redis | persistence-engineer | S | `Core.Caching.Tests` green with Testcontainers.Redis; write queue (write-behind) benchmark without regression > 5 %; decision in the PR |
| Try runtime async (.NET 11) | qa-performance | S | LoadTest before/after with allocation/s and GC; decision in the PR |

## What we do not recommend

| Technology | Reason |
|---|---|
| NativeAOT on the server | Gain in startup and memory, not in the tick; incompatible with Scrutor, reflection, plugins and EF Core with three providers |
| Actor frameworks (Orleans, Akka.NET, Proto.Actor) | ADR-001 already decided on a simulation thread without sharing; a framework adds a model and a structural dependency without solving anything `Channel<T>` does not solve |
| io_uring now | The runtime PR was closed without merge; the third-party libraries are in 0.x; the bottleneck is the flush per packet |
| `SocketAsyncEventArgs` | Old and complex API; `Socket` with `ValueTask` and `Pipelines` already reuse state |
| Kestrel `ConnectionHandler` (for now) | Forces `Game` to be an ASP.NET host; wait until managing the socket by hand gets laborious |
| Dapper or bulk libraries | Two ways of accessing data and SQL per dialect for batches of 256 rows; EF Core is enough |
| Garnet in place of Valkey | Nothing to gain at our scale; Valkey is already in Aspire |
| MessagePack/MemoryPack/protobuf in the protocol | The format is fixed by the client (rule 4) |
| Verify for packets | Snapshots hide the layout; rule 4 asks for explicit bytes next to the C++ struct |
| Port the client to Python 3, D3D9/11 or x64 now | L+ work that only makes sense with the option D fork, which is not decided yet, and increases the legal risk |
| Copy forks, patches or pack tools from the community into the repo | They derive from the leaked source (rule 9) |

## Topics I skipped and why

- **Kubernetes, service mesh, gRPC between auth and game:** they are multi-machine operation problems; today there is
  one auth process and one game process. They are left for Phase 3, if we get there.
- **Anti-cheat with ML or model-based bot detection:** without real player data there is nothing to train on; server
  validation (S1-05, S2-04) comes first.
- **Web GM panel (Blazor and the like):** it belongs to Phase 3 and has no item in Sprint 1 or 2.
- **Alternative databases (ScyllaDB, event sourcing):** ADR-003 solves durability with what we already
  have; changing DB is a rewrite with no measured problem to justify it.
