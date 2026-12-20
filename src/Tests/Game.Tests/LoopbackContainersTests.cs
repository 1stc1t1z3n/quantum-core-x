using System.Globalization;
using DotNet.Testcontainers.Builders;
using QuantumCore.Tests;
using Testcontainers.MySql;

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
        var started = long.Parse(LoopbackContainers.Owner.Split('/')[2], CultureInfo.InvariantCulture);
        // Linux computes the start time again on each read: a few ms off is still this process
        Assert.False(LoopbackContainers.IsOrphan($"{host}/{pid}/{started + TimeSpan.TicksPerMillisecond * 50}"));
        Assert.True(LoopbackContainers.IsOrphan($"{host}/{pid}/1")); // its pid, reused
        Assert.True(LoopbackContainers.IsOrphan($"{host}/{int.MaxValue}/1")); // no such process
        Assert.False(LoopbackContainers.IsOrphan($"other-{host}/{int.MaxValue}/1")); // another machine
        Assert.False(LoopbackContainers.IsOrphan("not an owner"));
    }

    /// <summary>
    /// A container that dies at once (here a MySQL with an option it does not know; out of kernel AIO it was
    /// "io_setup() failed with EAGAIN") says why: its log is in the exception, not lost with the container.
    /// </summary>
    [Fact]
    public async Task StartWithLogAsync_AContainerThatDies_ThrowsWithItsLogAsync()
    {
        MySqlContainer container;
        try
        {
            container = new MySqlBuilder("mysql:9.7.2").WithPassword("metin2").WithCommand("--no-such-option")
                .OnLoopbackOnly().Build();
        }
        catch (DockerUnavailableException e)
        {
            Assert.Skip($"Docker is not available: {e.Message}");
            throw;
        }

        var start = () => container.StartWithLogAsync(TestContext.Current.CancellationToken);

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(start);
        Assert.Contains("no-such-option", thrown.Message, StringComparison.Ordinal);
    }
}
