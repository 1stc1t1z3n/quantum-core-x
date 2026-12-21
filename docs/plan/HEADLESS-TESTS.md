# Headless tests (without opening the client)

Goal: testers (humans and agents) test everything in the background, without opening the graphical
client. A "bot" speaks the Metin2 protocol exactly like the real client.

## Parts

### 1. `src/Tools/QuantumCore.HeadlessClient` (library)
Owner: `protocol-engineer`.

- Reuses the classes in `Libraries/QuantumCore.Protocol/Packets/Game` with the direction reversed: the bot serializes the
  `INCOMING` packets and deserializes the `OUTGOING` ones. If the generator only generates one direction, an option is added
  to `QuantumCore.Protocol.Generators` to generate both (active only in this project).
- Implements the real flow: handshake (with the time sync), login on auth (`LoginRequest`
  with the XTEA key), `TokenLogin` on the game, character list, creation, selection, `EnterGame`,
  sequence bytes in packets with `Sequence = true`, reply to `Ping`.
- High-level API, asynchronous and with timeouts:

```csharp
await using var bot = await HeadlessClient.ConnectAsync(server, "conta1", "pw");
var hero = await bot.CreateOrSelectCharacterAsync("Lusitano", EPlayerClassGendered.SURA_MALE);
await bot.EnterGameAsync();
await bot.MoveToAsync(x, y);
var hit = await bot.AttackAsync(targetVid);         // waits for the DamageInfo
await bot.Chat("olá");
var msg = await bot.WaitFor<ChatOutcoming>(p => p.Message == "olá", TimeSpan.FromSeconds(2));
```

- Records all sent and received packets (to attach to bug reports).

### 2. `src/Tests/E2E` (scenarios)
Owner: `qa-automation`.

- Each test starts an isolated in-process server (`Executables/Single`), with SQLite in a
  temporary folder, in-memory cache and random free ports, so the tests run in
  parallel and in CI without Docker.
- Access to the server state for assertions (e.g. monster HP, items in the DB) through the
  `IServiceProvider` of the test host.
- Minimum scenarios of sprint 1: full login; two bots see each other; movement reaches the neighbors;
  attacking a monster gives damage and XP; drop and pickup; reconnecting keeps position and inventory;
  whisper; party; disconnecting in the middle of a trade does not duplicate items.

### 3. `src/Tools/QuantumCore.LoadTest` (load)
Owner: `qa-performance`.

- Connects N bots with simple behaviors (walking randomly, attacking the nearest monster,
  talking now and then) for T minutes and produces a report: average/p99 tick, late
  ticks, CPU, memory, GC, bytes per player, errors and unexpected disconnections.
- Runs against the local `Single` or against the Aspire/Docker stack.
- Scenario (S2-29). At each step (`--move-ms`, 1 s on average), the bot picks an action by the weights of
  `--mix` (by default `move=60,attack=25,chat=10,shop=5`):
  - **Walk:** a random step near where it entered.
  - **Fight:** runs to a dog in view and hits it at a player's pace (400 ms between blows). If the
    dog runs away, it follows it up to three times. When the bot dies, it does `/restart_here` after 3 s.
  - **Talk:** one chat, at least `--chat-ms` after the previous one. The minimum is 1 s, and the limit from S2-10 is
    10 messages per second.
  - **Shop:** clicks a dog, buys a sword and closes the shop, at least `--shop-ms` after the last time.
  - A chat or a shop requested before the minimum time becomes a walk.
- The child server has the test protos and `--monsters` dogs around the start, which the map respawns
  (`regen.txt`). Each dog opens the same shop, and the click restores the bot's gold.
- The child server waits for the `IServerBase.Listening` of both servers and not for a log line.

## How to run

```bash
cd src
dotnet test Tests/E2E                                   # all scenarios, in the background
dotnet run --project Tools/QuantumCore.LoadTest -- --bots 250 --minutes 15
```

The agents use `/verify`, which includes the E2E scenarios.

## Known limits

- The bot does not replace a visual test: animations, UI and effects still need the real
  client, now and then, by the `client-engineer`.
- The XTEA key and the client's proto data are configured locally (environment variables),
  never committed.
