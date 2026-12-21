using AwesomeAssertions;
using QuantumCore.Game.World.AI;
using Xunit;

namespace Game.Tests;

public sealed class StoneGroupsTests
{
    // The metin's two speed fields are a range of group ids with both ends in it: the last group was left out
    [Theory]
    [InlineData(1, 3, new uint[] { 1, 2, 3 })]
    [InlineData(3, 1, new uint[] { 1, 2, 3 })]
    [InlineData(5, 5, new uint[] { 5 })]
    public void Metin_CallsEveryGroupOfItsRange(int first, int second, uint[] expected) =>
        StoneBehaviour.GroupIds(first, second).Should().Equal(expected);
}
