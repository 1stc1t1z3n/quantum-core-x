using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;
using QuantumCore.API.Game.Types;
using QuantumCore.API.Game.Types.Players;
using QuantumCore.API.Packets;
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
                                 [--concurrent-logins 0]
                                 [--host 127.0.0.1 --port 11002 --game-port 13001] [--prefix lt] [--password ...]
              sem --host: arranca o Single (Development, SQLite temporário) num processo filho e lê o tick dele
              --concurrent-logins N: no máximo N logins ao mesmo tempo (0 = sem limite)
              serve:      só o servidor, com as contas <prefix>0..N-1; escreve MARK/STOP na consola
            """;

        public int Bots { get; init; } = 50;
        public double Minutes { get; init; } = 5;

        /// <summary>Logins started per second</summary>
        public double Ramp { get; init; } = 10;

        /// <summary>Mean time between two moves of one bot</summary>
        public int MoveMs { get; init; } = 1000;

        /// <summary>Time between two chat messages of one bot (each one also measures the round trip)</summary>
        public int ChatMs { get; init; } = 10_000;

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
                    "--concurrent-logins" => o with { ConcurrentLogins = int.Parse(v, inv) },
                    "--host" => o with { Host = v },
                    "--port" => o with { AuthPort = ushort.Parse(v, inv) },
                    "--game-port" => o with { GamePort = ushort.Parse(v, inv) },
                    "--prefix" => o with { Prefix = v },
                    "--password" => o with { Password = v },
                    _ => throw new ArgumentException($"Opção desconhecida: {args[i]}")
                };
            }

            if (o.Bots < 1 || o.Ramp <= 0 || o.MoveMs < 1 || o.ChatMs < 1 || o.ConcurrentLogins < 0)
                throw new ArgumentException("--bots, --ramp, --move-ms e --chat-ms têm de ser positivos");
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

    /// <summary>The bots: ramp of logins, then walk and talk until the end, then a last round trip each</summary>
    internal static class LoadRun
    {
        private sealed class Bot(int index)
        {
            public int Index { get; } = index;
            public HeadlessClient.HeadlessClient? Client { get; set; }
            public Character? Character { get; set; }
            public double LoginMs { get; set; } = double.NaN;
            public ConcurrentBag<double> ChatRtt { get; } = [];
            public bool Disconnected { get; set; }
            public long Moves { get; set; }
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
                await client.EnterGameAsync();
                // sent after IWorld.SpawnEntity, unlike GcPhase(GAME)
                await client.WaitForAsync<SkillLevels>(null, HeadlessClient.HeadlessClient.DefaultTimeout);
                bot.LoginMs = stopwatch.Elapsed.TotalMilliseconds;
                bot.Client = client;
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

#pragma warning disable CA5394 // seeded per bot on purpose: the same walk on every run
        private static async Task BehaveAsync(Bot bot, Options o, CancellationToken ct)
        {
            var rng = new Random(bot.Index);
            var character = bot.Character!;
            var nextChat = Stopwatch.GetTimestamp() + TimeSpan.FromMilliseconds(rng.Next(o.ChatMs)).Ticks *
                Stopwatch.Frequency / TimeSpan.TicksPerSecond;
            var seq = 0;
            while (!ct.IsCancellationRequested && !bot.Disconnected)
            {
                try
                {
                    await Task.Delay(o.MoveMs / 2 + rng.Next(o.MoveMs), ct);
                    // random walk around the spawn point, so every bot stays in view of every other one
                    await bot.Client!.SendAsync(new CharacterMove
                    {
                        MovementType = CharacterMovementType.MOVE,
                        Rotation = (byte)rng.Next(72),
                        PositionX = character.PositionX + rng.Next(-1000, 1001),
                        PositionY = character.PositionY + rng.Next(-1000, 1001),
                        Time = (uint)Environment.TickCount
                    }, ct);
                    bot.Moves++;
                    if (Stopwatch.GetTimestamp() >= nextChat)
                    {
                        nextChat = Stopwatch.GetTimestamp() + o.ChatMs * Stopwatch.Frequency / 1000;
                        await ChatRoundTripAsync(bot, ++seq, ct);
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception e)
                {
                    Fail(bot, "movimento", e);
                }
            }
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
                            $"movimento {o.MoveMs} ms, chat {o.ChatMs} ms)");
                w.WriteLine();
                w.WriteLine($"- No jogo: {online.Length}/{o.Bots} (rampa de {rampSeconds:0.0} s); " +
                            $"desligados durante a carga: {online.Count(b => b.Disconnected)}");
                w.WriteLine($"- Login até ao mundo (ms, p50/p95/p99/máx): {login.Ms}");
                w.WriteLine($"- Ida e volta do chat (ms, p50/p95/p99/máx, n={rtt.Count}): {rtt.Ms}");
                w.WriteLine($"- Movimentos enviados: {online.Sum(b => b.Moves)}");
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
                         "--game-port", "0", "--prefix", o.Prefix, "--password", o.Password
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
