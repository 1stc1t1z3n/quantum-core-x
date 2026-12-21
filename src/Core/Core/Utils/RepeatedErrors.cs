using System.Runtime.InteropServices;

namespace QuantumCore.Core.Utils;

/// <summary>
/// At most one log a second for each source of errors, so one that fails on every tick (100 a second) neither fills
/// the log nor hides the first error of another. One thread only.
/// </summary>
public sealed class RepeatedErrors<TKey> where TKey : notnull
{
    private readonly Dictionary<TKey, (long LoggedAt, int Suppressed)> _sources = new();

    /// <param name="source">What failed: from a small fixed set (a method, a step), as each one is kept</param>
    /// <param name="suppressed">The errors of this source left out since its last log</param>
    public bool ShouldLog(TKey source, out int suppressed)
    {
        var now = Environment.TickCount64;
        ref var last = ref CollectionsMarshal.GetValueRefOrAddDefault(_sources, source, out var known);
        suppressed = last.Suppressed;
        if (known && now - last.LoggedAt < 1000)
        {
            last.Suppressed++;
            return false;
        }

        last = (now, 0);
        return true;
    }
}
