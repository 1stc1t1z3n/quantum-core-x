using NSubstitute;
using QuantumCore.API.Game.World;

namespace Game.Tests;

internal static class Warps
{
    /// <summary>
    /// The warp goes on off the caller's thread (S1-02): waits for its last step, the despawn of
    /// <paramref name="player"/> on a substitute <paramref name="world"/>
    /// </summary>
    public static async Task DoneAsync(IWorld world, IPlayerEntity player)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!world.ReceivedCalls().Any(c =>
                   c.GetMethodInfo().Name == nameof(IWorld.DespawnPlayerAsync) && ReferenceEquals(c.GetArguments()[0], player)))
        {
            await Task.Delay(10, timeout.Token);
        }
    }
}
