using AwesomeAssertions;
using NSubstitute;
using QuantumCore.API.Game.World;
using Xunit;

namespace Core.Tests;

public class NearbyEntityListTests
{
    [Fact]
    public void ChangingTheListWhileLoopingStillThrows()
    {
        // the same as the List enumerator behind the old IReadOnlyCollection: a broken loop is never silent
        var list = new List<IEntity> { Substitute.For<IEntity>() };
        var nearby = new NearbyEntityList(list);

        var loop = () =>
        {
            foreach (var _ in nearby) list.Add(Substitute.For<IEntity>());
        };

        loop.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void DefaultReadsAsEmpty()
    {
        // an IEntity substitute without a configured NearbyEntities returns default(NearbyEntityList)
        var nearby = default(NearbyEntityList);
        var count = 0;
        foreach (var _ in nearby) count++;

        count.Should().Be(0);
        nearby.Count.Should().Be(0);
        nearby.Contains(Substitute.For<IEntity>()).Should().BeFalse();
        nearby.Should().BeEmpty(); // through IEnumerable, as LINQ and plugins see it
    }
}
