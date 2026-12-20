using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;
using QuantumCore.API.Game.Types;
using QuantumCore.API.Game.Types.Entities;
using QuantumCore.API.Game.Types.Players;
using QuantumCore.API.Packets;
using QuantumCore.API.Packets.Shop;
using QuantumCore.API.Packets.Skills;
using QuantumCore.HeadlessClient;
using QuantumCore.LoadTest;

// Load test of S0-06 (docs/plan/TESTES-HEADLESS.md). Without --host it starts the Single server as a child
// process ("serve"), so the bots and their packet logs do not share the GC and the CPU of the server they measure.
Options options;
try
{
    options = Options.Parse(args.Length > 0 && args[0] == "serve" ? args[1..] : args);
}
catch (ArgumentException e)
{
    await Console.Error.WriteLineAsync(e.Message + Environment.NewLine + Options.Usage);
    return 2;
}

return args.Length > 0 && args[0] == "serve"
    ? await Serve.RunAsync(options)
    : await LoadRun.RunAsync(options);

namespace QuantumCore.LoadTest
{
    internal sealed record Options
    {
        public const string Usage = """
            QuantumCore.LoadTest [serve] [--bots 50] [--minutes 5] [--ramp 10] [--move-ms 1000] [--chat-ms 10000]
                                 [--shop-ms 30000] [--mix move=60,attack=25,chat=10,shop=5] [--monsters 0]
                                 [--concurrent-logins 0]
                                 [--host 127.0.0.1 --port 11002 --game-port 13001] [--prefix lt] [--password ...]
              sem --host: arranca o Single (Development, SQLite temporário) num processo filho e lê o tick dele
              --move-ms:  tempo médio entre dois passos de um bot (mínimo 400)
              --chat-ms / --shop-ms: tempo mínimo entre duas falas (mínimo 1000) / duas idas à loja (mínimo 5000)
              --mix:      peso de cada ação de um passo; um chat ou loja antes do tempo mínimo passa a movimento
              --monsters: cães à volta do início no servidor filho (0 = metade dos bots, pelo menos 5)
              --concurrent-logins N: no máximo N logins ao mesmo tempo (0 = sem limite)
              serve:      só o servidor, com as contas <prefix>0..N-1; escreve MARK/STOP na consola
            """;

        public int Bots { get; init; } = 50;
        public double Minutes { get; init; } = 5;

        /// <summary>Logins started per second</summary>
        public double Ramp { get; init; } = 10;

        /// <summary>Mean time between two steps of one bot (S2-29: one action of <see cref="Mix"/> each)</summary>
        public int MoveMs { get; init; } = 1000;

        /// <summary>Least time between two chat lines of one bot (each one also measures the round trip)</summary>
        public int ChatMs { get; init; } = 10_000;

        /// <summary>Least time between two shop visits of one bot</summary>
        public int ShopMs { get; init; } = 30_000;

        public Mix Mix { get; init; } = Mix.Default;

        /// <summary>Monsters the "serve" child keeps around the start (respawned by the map); 0 = auto</summary>
        public int Monsters { get; init; }

        public int MonsterCount => Monsters > 0 ? Monsters : Math.Max(5, Bots / 2);

        /// <summary>Logins in flight at once; 0 = no limit (each bot logs in at its ramp time)</summary>
        public int ConcurrentLogins { get; init; }

        public string? Host { get; init; }
        public ushort AuthPort { get; init; } = Single.SingleHost.AuthPort;
        public ushort GamePort { get; init; } = Single.SingleHost.GamePort;
        public string Prefix { get; init; } = "lt";
        public string Password { get; init; } = "lt-password"; // the login packet holds at most 16 bytes

        public static Options Parse(string[] args)
        {
            var o = new Options();
            for (var i = 0; i < args.Length; i += 2)
            {
                if (i + 1 >= args.Length) throw new ArgumentException($"Falta o valor de {args[i]}");
                var v = args[i + 1];
                var inv = CultureInfo.InvariantCulture;
                o = args[i] switch
                {
                    "--bots" => o with { Bots = int.Parse(v, inv) },
                    "--minutes" => o with { Minutes = double.Parse(v, inv) },
                    "--ramp" => o with { Ramp = double.Parse(v, inv) },
                    "--move-ms" => o with { MoveMs = int.Parse(v, inv) },
                    "--chat-ms" => o with { ChatMs = int.Parse(v, inv) },
                    "--shop-ms" => o with { ShopMs = int.Parse(v, inv) },
                    "--mix" => o with { Mix = Mix.Parse(v) },
                    "--monsters" => o with { Monsters = int.Parse(v, inv) },
                    "--concurrent-logins" => o with { ConcurrentLogins = int.Parse(v, inv) },
                    "--host" => o with { Host = v },
                    "--port" => o with { AuthPort = ushort.Parse(v, inv) },
                    "--game-port" => o with { GamePort = ushort.Parse(v, inv) },
                    "--prefix" => o with { Prefix = v },
                    "--password" => o with { Password = v },
                    _ => throw new ArgumentException($"Opção desconhecida: {args[i]}")
                };
            }

            if (o.Bots < 1 || o.Ramp <= 0 || o.ConcurrentLogins < 0 || o.Monsters < 0)
                throw new ArgumentException("--bots e --ramp têm de ser positivos, --concurrent-logins e --monsters não negativos");
            // a real player's pace: under the chat limit (S2-10) and the packet limit (S2-35) whatever the mix
            if (o.MoveMs < 400 || o.ChatMs < 1000 || o.ShopMs < 5000)
                throw new ArgumentException("--move-ms tem de ser 400 ou mais, --chat-ms 1000 ou mais, --shop-ms 5000 ou mais");
            return o;
        }
    }

    internal sealed record Percentiles(int Count, double P50, double P95, double P99, double Max)
    {
        public static Percentiles Of(IEnumerable<double> values)
        {
            var sorted = values.Order().ToArray();
            if (sorted.Length == 0) return new Percentiles(0, 0, 0, 0, 0);
            // nearest rank
            double At(double p) => sorted[Math.Max(0, (int)Math.Ceiling(p * sorted.Length) - 1)];
            return new Percentiles(sorted.Length, At(0.50), At(0.95), At(0.99), sorted[^1]);
        }

        public string Ms => Count == 0 ? "—" : $"{P50:0.00} / {P95:0.00} / {P99:0.00} / {Max:0.00}";
    }

    internal static class Errors
    {
        private static readonly Regex Digits = new(@"\d+", RegexOptions.Compiled);

        /// <summary>Groups errors that only differ in numbers (bot index, VID, milliseconds)</summary>
        public static string Key(string text)
        {
            var line = text.AsSpan();
            var newline = line.IndexOfAny('\r', '\n');
            if (newline >= 0) line = line[..newline];
            if (line.Length > 160) line = line[..160];
            return Digits.Replace(line.ToString(), "N");
        }

        public static string Key(Exception e) => Key($"{e.GetType().Name}: {e.Message}");
    }

    /// <summary>
    /// The bots: ramp of logins, then the scenario (S2-29: walk, fight, talk, shop, see <see cref="Scenario"/>) until
    /// the end, then a last round trip each
    /// </summary>
    internal static class LoadRun
    {
        /// <summary>Hits on one monster before the bot looks for another (bare-handed at level 1, a dog takes dozens)</summary>
        private const int MaxHitsPerFight = 60;

        /// <summary>Hits without an answer in one fight before the bot gives the monster up</summary>
        private const int MaxMissesPerFight = 3;

        /// <summary>A hit without its DamageInfo by then missed: the monster moved, died or is gone</summary>
        private static readonly TimeSpan HitTimeout = TimeSpan.FromSeconds(2);

        /// <summary>As a player at the restart window</summary>
        private static readonly TimeSpan RestartDelay = TimeSpan.FromSeconds(3);

        /// <summary>How far a step walks, and how far from where it entered the game a bot may go</summary>
        private const int StepRange = 700, HomeRange = 1500;

        internal sealed class Bot(int index)
        {
            public int Index { get; } = index;
            public Stopwatch Clock { get; } = Stopwatch.StartNew();
            public HeadlessClient.HeadlessClient? Client { get; set; }
            public Character? Character { get; set; }
            public uint Vid { get; set; }
            public double LoginMs { get; set; } = double.NaN;
            public ConcurrentBag<double> ChatRtt { get; } = [];
            public ConcurrentBag<double> ShopRtt { get; } = [];
            public bool Disconnected { get; set; }
            public long Moves { get; set; }

            // what the bot saw: the monsters in view and where they went (SpawnCharacter, CharacterMoveOut)
            public Dictionary<uint, (int X, int Y)> Monsters { get; } = [];
            public (int X, int Y) Position { get; set; }
            public TimeSpan? DiedAt { get; set; }
            public long Fights { get; set; }
            public long Hits { get; set; }
            public long Kills { get; set; }
            public long Misses { get; set; }
            public long Deaths { get; set; }
            public long ShopVisits { get; set; }
            public long Purchases { get; set; }
        }

        private static readonly ConcurrentDictionary<string, int> ErrorCounts = new();

        public static async Task<int> RunAsync(Options o)
        {
            ServerProcess? server = null;
            IPEndPoint auth, game;
            if (o.Host is null)
            {
                server = await ServerProcess.StartAsync(o);
                (auth, game) = (server.Auth, server.Game);
            }
            else
            {
                var address = (await Dns.GetHostAddressesAsync(o.Host)).First(a => a.AddressFamily == AddressFamily.InterNetwork);
                (auth, game) = (new IPEndPoint(address, o.AuthPort), new IPEndPoint(address, o.GamePort));
            }

            var bots = Enumerable.Range(0, o.Bots).Select(i => new Bot(i)).ToArray();
            await Console.Error.WriteLineAsync($"A ligar {o.Bots} bots a {auth} / {game}, {o.Ramp} por segundo...");
            var ramp = Stopwatch.StartNew();
            using var loginSlots = o.ConcurrentLogins > 0 ? new SemaphoreSlim(o.ConcurrentLogins) : null;
            await Task.WhenAll(bots.Select(b => LoginAsync(b, o, auth, game, loginSlots)));
            var rampSeconds = ramp.Elapsed.TotalSeconds;
            var online = bots.Where(b => b.Client is not null).ToArray();
            await Console.Error.WriteLineAsync(
                $"{online.Length}/{o.Bots} no jogo em {rampSeconds:0.0} s; {o.Minutes} min a andar e falar...");

            server?.Send("MARK");
            using (var cts = new CancellationTokenSource(TimeSpan.FromMinutes(o.Minutes)))
            {
                await Task.WhenAll(online.Select(b => BehaveAsync(b, o, cts.Token)));
            }

            // a server-side close is only seen on the next read: one more round trip each
            await Task.WhenAll(online.Where(b => !b.Disconnected).Select(b => ChatRoundTripAsync(b, -1, default)));
            var result = server is null ? null : await server.StopAsync();
            foreach (var bot in online)
            {
                await bot.Client!.DisposeAsync();
            }

            Report.Print(o, bots, rampSeconds, result, server?.ExitInfo, ErrorCounts);
            return 0;
        }

        private static async Task LoginAsync(Bot bot, Options o, IPEndPoint auth, IPEndPoint game,
            SemaphoreSlim? slots)
        {
            await Task.Delay(TimeSpan.FromSeconds(bot.Index / o.Ramp));
            if (slots is not null) await slots.WaitAsync();
            // time from the start of this login, without the wait for a slot
            var stopwatch = Stopwatch.StartNew();
            HeadlessClient.HeadlessClient? client = null;
            try
            {
                client = await HeadlessClient.HeadlessClient.ConnectAsync(auth, game, o.Prefix + bot.Index,
                    o.Password);
                var classes = Enum.GetValues<EPlayerClassGendered>();
                bot.Character = await client.CreateOrSelectCharacterAsync($"Lt{bot.Index}",
                    classes[bot.Index % classes.Length]);
                // sent at the selection: the bot's own VID, to tell its death from the others'
                bot.Vid = (await client.WaitForAsync<CharacterDetails>(null,
                    HeadlessClient.HeadlessClient.DefaultTimeout)).Vid;
                bot.Position = (bot.Character.PositionX, bot.Character.PositionY);
                await client.EnterGameAsync();
                // sent after IWorld.SpawnEntity, unlike GcPhase(GAME)
                await client.WaitForAsync<SkillLevels>(null, HeadlessClient.HeadlessClient.DefaultTimeout);
                bot.LoginMs = stopwatch.Elapsed.TotalMilliseconds;
                bot.Client = client;
                // the monsters in view now, before the rest of the ramp fills the inbox with the other bots
                ReadInbox(bot);
            }
            catch (Exception e)
            {
                Count("login", e);
                if (client is not null) await client.DisposeAsync();
            }
            finally
            {
                slots?.Release();
            }
        }

#pragma warning disable CA5394 // seeded per bot on purpose: the same scenario on every run
        private static async Task BehaveAsync(Bot bot, Options o, CancellationToken ct)
        {
            var rng = new Random(bot.Index);
            var scenario = new Scenario(o.Mix, TimeSpan.FromMilliseconds(o.ChatMs), TimeSpan.FromMilliseconds(o.ShopMs));
            var clock = bot.Clock;
            var seq = 0;
            while (!ct.IsCancellationRequested && !bot.Disconnected)
            {
                try
                {
                    await Task.Delay(o.MoveMs / 2 + rng.Next(o.MoveMs), ct);
                    ReadInbox(bot);
                    if (bot.DiedAt is { } died)
                    {
                        if (clock.Elapsed - died < RestartDelay) continue;
                        await bot.Client!.ChatAsync("/restart_here", ct);
                        bot.DiedAt = null;
                        continue;
                    }

                    switch (scenario.Next(rng.Next(o.Mix.Total), clock.Elapsed))
                    {
                        case BotAction.Attack when bot.Monsters.Count > 0:
                            await FightAsync(bot, rng, ct);
                            break;
                        case BotAction.Shop when bot.Monsters.Count > 0:
                            await ShopAsync(bot, rng, ct);
                            break;
                        case BotAction.Chat:
                            await ChatRoundTripAsync(bot, ++seq, ct);
                            break;
                        default: // a move, or a fight or a visit with no monster in view
                            await WalkAsync(bot, rng, ct);
                            break;
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception e)
                {
                    Fail(bot, "cenário", e);
                }
            }
        }

        /// <summary>
        /// What came in since the last step: monsters seen, moved, dead or gone, and the bot's own death. The rest
        /// of what the bot does not wait for (moves and chat of the others, hits, items) is dropped here, so the
        /// inbox does not fill up with 250 bots in view.
        /// </summary>
        private static void ReadInbox(Bot bot)
        {
            var client = bot.Client!;
            while (client.TryTake<SpawnCharacter>(null, out var spawn))
            {
                if (spawn.CharacterType == EEntityType.MONSTER) bot.Monsters[spawn.Vid] = (spawn.PositionX, spawn.PositionY);
            }

            while (client.TryTake<CharacterMoveOut>(null, out var move))
            {
                if (bot.Monsters.ContainsKey(move.Vid)) bot.Monsters[move.Vid] = (move.PositionX, move.PositionY);
            }

            while (client.TryTake<CharacterDead>(null, out var dead))
            {
                if (dead.Vid != bot.Vid)
                {
                    bot.Monsters.Remove(dead.Vid);
                }
                else if (bot.DiedAt is null)
                {
                    bot.DiedAt = bot.Clock.Elapsed;
                    bot.Deaths++;
                }
            }

            while (client.TryTake<RemoveCharacter>(null, out var gone)) bot.Monsters.Remove(gone.Vid);
            while (client.TryTake<ChatOutcoming>(null, out _)) { }
            while (client.TryTake<DamageInfo>(null, out _)) { }
            while (client.TryTake<SetItem>(null, out _)) { }
        }

        /// <summary>Random walk near where the bot entered the game, so every bot stays in view of every other one</summary>
        private static async Task WalkAsync(Bot bot, Random rng, CancellationToken ct)
        {
            var home = bot.Character!;
            var x = Math.Clamp(bot.Position.X + rng.Next(-StepRange, StepRange + 1), home.PositionX - HomeRange,
                home.PositionX + HomeRange);
            var y = Math.Clamp(bot.Position.Y + rng.Next(-StepRange, StepRange + 1), home.PositionY - HomeRange,
                home.PositionY + HomeRange);
            await MoveAsync(bot, x, y, ct);
        }

        private static async Task MoveAsync(Bot bot, int x, int y, CancellationToken ct)
        {
            await bot.Client!.SendAsync(new CharacterMove
            {
                MovementType = CharacterMovementType.MOVE,
                Rotation = (byte)((int)(Math.Atan2(y - bot.Position.Y, x - bot.Position.X) * 36 / Math.PI + 72) % 72),
                PositionX = x,
                PositionY = y,
                Time = (uint)Environment.TickCount
            }, ct);
            bot.Position = (x, y);
            bot.Moves++;
        }

        /// <summary>A little under a player's run (600 units/s, PlayerEntity.FALLBACK_RUN_ANIMATION_SPEED)</summary>
        private const double RunUnitsPerMs = 0.5;

        /// <summary>
        /// Runs next to a monster in view and hits it, at HeadlessClient.AttackInterval (400 ms, the server's limit is
        /// 294 bare-handed), until it dies, a hit misses or <see cref="MaxHitsPerFight"/>
        /// </summary>
        internal static async Task FightAsync(Bot bot, Random rng, CancellationToken ct)
        {
            var client = bot.Client!;
            var (vid, (x, y)) = bot.Monsters.ElementAt(rng.Next(bot.Monsters.Count));
            bot.Fights++;
            await RunToAsync(bot, x + 100, y, ct); // within the melee reach (300)
            var misses = 0;
            for (var hit = 0; hit < MaxHitsPerFight; hit++)
            {
                // HeadlessClient.SendAsync waits AttackInterval since the previous hit: the server refuses a faster one
                await client.SendAsync(new Attack { Vid = vid, Time = (uint)Environment.TickCount }, ct);
                try
                {
                    await client.WaitForAsync<DamageInfo>(d => d.Vid == vid, HitTimeout, ct);
                    bot.Hits++;
                    // the CharacterDead of the last hit comes right after its DamageInfo: wait for it in the pause the
                    // next hit takes anyway, or that hit goes to a dead monster and the kill is lost
                    await Task.Delay(client.AttackInterval, ct);
                }
                catch (TimeoutException)
                {
                    // it walked off (it goes for the bot once hit): run after it, as a player does, a few times
                    bot.Misses++;
                    ReadInbox(bot);
                    if (bot.DiedAt is not null) return;
                    if (++misses > MaxMissesPerFight || !bot.Monsters.TryGetValue(vid, out var at))
                    {
                        bot.Monsters.Remove(vid);
                        return;
                    }

                    await RunToAsync(bot, at.X + 100, at.Y, ct);
                    continue;
                }

                if (client.TryTake<CharacterDead>(d => d.Vid == vid, out _))
                {
                    bot.Kills++;
                    bot.Monsters.Remove(vid);
                    return;
                }
            }
        }

        /// <summary>Moves and waits until the server has the bot there: a hit before that is out of reach</summary>
        private static async Task RunToAsync(Bot bot, int x, int y, CancellationToken ct)
        {
            var distance = Math.Sqrt(Math.Pow(x - bot.Position.X, 2) + Math.Pow(y - bot.Position.Y, 2));
            await MoveAsync(bot, x, y, ct);
            await Task.Delay(TimeSpan.FromMilliseconds(distance / RunUnitsPerMs), ct);
        }

        /// <summary>
        /// Clicks a monster in view: the "serve" child opens its shop from every one (Sword+0, its gold topped up). Buys the
        /// first item, closes the shop. The round trip is from the click to the answer to the purchase.
        /// </summary>
        private static async Task ShopAsync(Bot bot, Random rng, CancellationToken ct)
        {
            var client = bot.Client!;
            var (vid, (x, y)) = bot.Monsters.ElementAt(rng.Next(bot.Monsters.Count));
            await MoveAsync(bot, x + 100, y, ct); // the shop opens from 1000 units at most
            var start = Stopwatch.GetTimestamp();
            await client.SendAsync(new ClickNpc { Vid = vid }, ct);
            ShopOpen open;
            try
            {
                open = await client.WaitForAsync<ShopOpen>(s => s.Vid == vid, HitTimeout, ct);
            }
            catch (TimeoutException)
            {
                bot.Monsters.Remove(vid); // gone, or a server without the LoadTest shop (--host)
                return;
            }

            bot.ShopVisits++;
            var offer = open.Items.FirstOrDefault(i => i is { ItemId: not 0 });
            if (offer is not null)
            {
                await client.SendAsync(new ShopBuy { Position = offer.Position, Count = 1 }, ct);
                var reply = await client.WaitForAsync<object>(
                    p => p is SetItem item && item.ItemId == offer.ItemId || p is ShopNotEnoughMoney or ShopNoSpaceLeft,
                    HeadlessClient.HeadlessClient.DefaultTimeout, ct);
                if (reply is SetItem) bot.Purchases++;
                bot.ShopRtt.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            }

            await client.SendAsync(new ShopClose(), ct);
        }
#pragma warning restore CA5394

        /// <summary>Normal chat goes back to the sender too (ChatManager.Talk): round trip and liveness check</summary>
        private static async Task ChatRoundTripAsync(Bot bot, int seq, CancellationToken ct)
        {
            var text = seq < 0 ? "fim" : $"ola {seq}";
            var expected = $"{bot.Character!.Name}: {text}";
            var start = Stopwatch.GetTimestamp();
            try
            {
                await bot.Client!.SendAsync(new ChatIncoming { MessageType = ChatMessageType.NORMAL, Message = text },
                    ct);
                await bot.Client.WaitForAsync<ChatOutcoming>(m => m.Message == expected,
                    HeadlessClient.HeadlessClient.DefaultTimeout, ct);
                if (seq >= 0) bot.ChatRtt.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception e)
            {
                Fail(bot, seq < 0 ? "fim" : "chat", e);
            }
        }

        private static void Fail(Bot bot, string phase, Exception e)
        {
            Count(phase, e);
            if (e is IOException or SocketException or ObjectDisposedException or InvalidOperationException)
            {
                bot.Disconnected = true;
            }
        }

        private static void Count(string phase, Exception e) =>
            ErrorCounts.AddOrUpdate($"{phase}: {Errors.Key(e)}", 1, (_, n) => n + 1);

        private static class Report
        {
            public static void Print(Options o, Bot[] bots, double rampSeconds, ServerResult? server,
                string? exitInfo, ConcurrentDictionary<string, int> errors)
            {
                var online = bots.Where(b => b.Client is not null).ToArray();
                var login = Percentiles.Of(online.Select(b => b.LoginMs));
                var rtt = Percentiles.Of(online.SelectMany(b => b.ChatRtt));
                var w = Console.Out;
                w.WriteLine($"### {o.Bots} bots, {o.Minutes:0.#} min (rampa {o.Ramp:0.#}/s, " +
                            $"logins em simultâneo {(o.ConcurrentLogins == 0 ? "sem limite" : o.ConcurrentLogins)}, " +
                            $"passo {o.MoveMs} ms, chat {o.ChatMs} ms, loja {o.ShopMs} ms, mistura {o.Mix})");
                w.WriteLine();
                w.WriteLine($"- No jogo: {online.Length}/{o.Bots} (rampa de {rampSeconds:0.0} s); " +
                            $"desligados durante a carga: {online.Count(b => b.Disconnected)}");
                w.WriteLine($"- Login até ao mundo (ms, p50/p95/p99/máx): {login.Ms}");
                w.WriteLine($"- Ida e volta do chat (ms, p50/p95/p99/máx, n={rtt.Count}): {rtt.Ms}");
                var shop = Percentiles.Of(online.SelectMany(b => b.ShopRtt));
                w.WriteLine($"- Movimentos enviados: {online.Sum(b => b.Moves)}");
                w.WriteLine($"- Combate: {online.Sum(b => b.Fights)} lutas, {online.Sum(b => b.Hits)} golpes, " +
                            $"{online.Sum(b => b.Kills)} monstros mortos, {online.Sum(b => b.Misses)} golpes sem " +
                            $"resposta; bots mortos {online.Sum(b => b.Deaths)}");
                w.WriteLine($"- Loja: {online.Sum(b => b.ShopVisits)} visitas, {online.Sum(b => b.Purchases)} compras; " +
                            $"do clique à resposta da compra (ms, p50/p95/p99/máx, n={shop.Count}): {shop.Ms}");
                if (server is not null)
                {
                    foreach (var window in server.Windows)
                    {
                        w.WriteLine($"- Servidor, {window.Name} ({window.Seconds:0} s): tick (ms, p50/p95/p99/máx) " +
                                    $"{window.TickDuration.Ms}; período do tick {window.TickInterval.Ms}, " +
                                    $"{window.IntervalsOver50Ms} acima de 50 ms; CPU {window.CpuPercent:0}% de um núcleo; " +
                                    $"GC {window.Gen0}/{window.Gen1}/{window.Gen2} (pausa {window.GcPauseMs:0} ms); " +
                                    $"alocação {window.AllocatedMbPerSecond:0.0} MB/s");
                    }

                    w.WriteLine($"- Servidor no fim: {server.Connections} ligações, {server.Players} jogadores; " +
                                $"memória máx. {server.PeakWorkingSetMb:0} MB; avisos {server.Warnings}, " +
                                $"erros {server.Errors}, \"running slow\" {server.SlowTicks}");
                    // every error group, but only the 3 biggest warning groups (the player load repeats the same ones)
                    var warnings = server.Logs.Where(e => e.Key.StartsWith("Warning", StringComparison.Ordinal));
                    foreach (var (key, count, sample) in server.Logs.Except(warnings).Concat(warnings.Take(3)))
                    {
                        w.WriteLine($"  - {count}× `{key}`");
                        if (sample is not null)
                        {
                            w.WriteLine("    ```");
                            foreach (var line in sample.Split('\n').Take(12)) w.WriteLine("    " + line.TrimEnd());
                            w.WriteLine("    ```");
                        }
                    }
                }

                if (exitInfo is not null) w.WriteLine($"- **Servidor terminou antes do fim:** {exitInfo}");
                w.WriteLine(errors.IsEmpty ? "- Erros nos bots: 0" : "- Erros nos bots:");
                foreach (var (key, count) in errors.OrderByDescending(e => e.Value))
                {
                    w.WriteLine($"  - {count}× `{key}`");
                }
            }
        }
    }

    internal sealed record ServerWindow(string Name, double Seconds, Percentiles TickDuration,
        Percentiles TickInterval, int IntervalsOver50Ms, double CpuPercent, int Gen0, int Gen1, int Gen2,
        double GcPauseMs, double AllocatedMbPerSecond);

    internal sealed record ServerLogEntry(string Key, int Count, string? Sample);

    internal sealed record ServerResult(ServerWindow[] Windows, int Connections, int Players,
        double PeakWorkingSetMb, int Warnings, int Errors, int SlowTicks, ServerLogEntry[] Logs);

    /// <summary>The "serve" child seen from the bots: READY, MARK, STOP and RESULT lines on stdin/stdout</summary>
    internal sealed class ServerProcess
    {
        private readonly Process _process;
        private readonly TaskCompletionSource<string> _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<string> _result = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ConcurrentQueue<string> _stderr = new();

        public IPEndPoint Auth { get; private set; } = null!;
        public IPEndPoint Game { get; private set; } = null!;

        /// <summary>Exit code and the end of stderr if the server stopped before STOP</summary>
        public string? ExitInfo { get; private set; }

        private ServerProcess(Process process) => _process = process;

        public static async Task<ServerProcess> StartAsync(Options o)
        {
            var info = new ProcessStartInfo(Environment.ProcessPath!)
            {
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
            };
            // "dotnet QuantumCore.LoadTest.dll" instead of the apphost
            if (Path.GetFileNameWithoutExtension(Environment.ProcessPath) == "dotnet")
                info.ArgumentList.Add(typeof(ServerProcess).Assembly.Location);
            foreach (var arg in new[]
                     {
                         "serve", "--bots", o.Bots.ToString(CultureInfo.InvariantCulture), "--port", "0",
                         "--game-port", "0", "--prefix", o.Prefix, "--password", o.Password,
                         "--monsters", o.MonsterCount.ToString(CultureInfo.InvariantCulture)
                     })
                info.ArgumentList.Add(arg);

            var server = new ServerProcess(Process.Start(info)!);
            server._process.OutputDataReceived += (_, e) => server.OnOutput(e.Data);
            server._process.ErrorDataReceived += (_, e) =>
            {
                if (e.Data is null) return;
                server._stderr.Enqueue(e.Data);
                while (server._stderr.Count > 40) server._stderr.TryDequeue(out string? _);
            };
            server._process.BeginOutputReadLine();
            server._process.BeginErrorReadLine();

            var ports = (await server._ready.Task.WaitAsync(TimeSpan.FromMinutes(5))).Split(' ');
            server.Auth = new IPEndPoint(IPAddress.Loopback, int.Parse(ports[0], CultureInfo.InvariantCulture));
            server.Game = new IPEndPoint(IPAddress.Loopback, int.Parse(ports[1], CultureInfo.InvariantCulture));
            return server;
        }

        private void OnOutput(string? line)
        {
            if (line is null)
            {
                // stdout closed: the process ended
                ExitInfo ??= _result.Task.IsCompleted ? null : "o processo do servidor fechou o stdout";
                var error = new InvalidOperationException("Server process exited");
                _ready.TrySetException(error);
                _result.TrySetException(error);
            }
            else if (line.StartsWith("READY ", StringComparison.Ordinal)) _ready.TrySetResult(line[6..]);
            else if (line.StartsWith("RESULT ", StringComparison.Ordinal)) _result.TrySetResult(line[7..]);
            else Console.Error.WriteLine("[servidor] " + line);
        }

        public void Send(string command)
        {
            if (!_process.HasExited) _process.StandardInput.WriteLine(command);
        }

        public async Task<ServerResult?> StopAsync()
        {
            Send("STOP");
            try
            {
                return JsonSerializer.Deserialize<ServerResult>(await _result.Task.WaitAsync(TimeSpan.FromMinutes(1)));
            }
            catch (Exception)
            {
                await _process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
                ExitInfo = $"código {_process.ExitCode}{Environment.NewLine}{string.Join(Environment.NewLine, _stderr)}";
                return null;
            }
            finally
            {
                await _process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));
            }
        }
    }
}
