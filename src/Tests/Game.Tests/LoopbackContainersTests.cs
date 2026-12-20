using QuantumCore.Tests;

namespace Game.Tests;

/// <summary>Which test containers the next test process removes (<see cref="LoopbackContainers.IsOrphan"/>)</summary>
public class LoopbackContainersTests
{
    [Fact]
    public void IsOrphan_OnlyWhenTheProcessOfThisMachineIsGone()
    {
        var host = Environment.MachineName;
        var pid = Environment.ProcessId;

        Assert.False(LoopbackContainers.IsOrphan(LoopbackContainers.Owner)); // this process
        Assert.True(LoopbackContainers.IsOrphan($"{host}/{pid}/1")); // its pid, reused
        Assert.True(LoopbackContainers.IsOrphan($"{host}/{int.MaxValue}/1")); // no such process
        Assert.False(LoopbackContainers.IsOrphan($"other-{host}/{int.MaxValue}/1")); // another machine
        Assert.False(LoopbackContainers.IsOrphan("not an owner"));
    }
}
