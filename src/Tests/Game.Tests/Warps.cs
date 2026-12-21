using NSubstitute;
using QuantumCore.API.Game.World;
using QuantumCore.Game.World.Entities;

namespace Game.Tests;

internal static class Warps
{
    /// <summary>Makes a substitute world save the player on its way out, as World.DespawnPlayerAsync does</summary>
    public static void SaveOnDespawn(IWorld world) => world.DespawnPlayerAsync(Arg.Any<IPlayerEntity>())
        .Returns(ci => ci.Arg<IPlayerEntity>().OnDespawnAsync());

    /// <summary>
    /// The warp goes on off the caller's thread (S1-02): waits until it sent the Warp or gave up
    /// (<see cref="SaveOnDespawn"/> first)
    /// </summary>
    public static async Task DoneAsync(PlayerEntity player)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (player.Warping is null) await Task.Delay(10, timeout.Token);
#pragma warning disable VSTHRD003 // the entity's own task
        await player.Warping.WaitAsync(timeout.Token);
#pragma warning restore VSTHRD003
    }
}
