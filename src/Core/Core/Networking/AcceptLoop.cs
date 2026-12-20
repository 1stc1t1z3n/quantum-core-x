using System.Net.Sockets;
using Microsoft.Extensions.Logging;

namespace QuantumCore.Core.Networking;

/// <summary>
/// Accepts connections one at a time until stopped: never two accepts pending. An accept that fails (no file
/// descriptors left, EMFILE, or any other error) is retried after a delay that doubles from <see cref="MinDelay"/>
/// up to <see cref="MaxDelay"/>, so the loop never spins; it used to stop accepting for good. The failure is logged
/// at most once a second.
/// </summary>
public sealed class AcceptLoop(
    Func<CancellationToken, ValueTask<TcpClient>> accept, Action<TcpClient> accepted, ILogger logger)
{
    public TimeSpan MinDelay { get; init; } = TimeSpan.FromMilliseconds(100);
    public TimeSpan MaxDelay { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>Ends when <paramref name="cancellationToken"/> is cancelled (the server stops); never throws</summary>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var delay = MinDelay;
        var failures = 0L;
        long? lastLog = null;
        while (!cancellationToken.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await accept(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e)
            {
                failures++;
                var now = Environment.TickCount64;
                if (lastLog is null || now - lastLog >= 1000)
                {
                    lastLog = now;
                    logger.LogWarning(e, "Accepting a connection failed, retrying in {Delay} ({Count} since start)",
                        delay, failures);
                }

                try
                {
                    await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                delay = delay * 2 < MaxDelay ? delay * 2 : MaxDelay;
                continue;
            }

            delay = MinDelay;
            accepted(client);
        }
    }
}
