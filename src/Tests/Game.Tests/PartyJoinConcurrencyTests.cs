using AwesomeAssertions;
using Microsoft.Extensions.Time.Testing;
using QuantumCore.API.Game.Party;
using QuantumCore.Game;

namespace Game.Tests;

/// <summary>Party handlers run on the connection threads: joins at the same moment must keep the party valid.</summary>
public class PartyJoinConcurrencyTests
{
    private const uint Leader = 1;

    /// <summary>All guests start together on their own thread; returns who got in.</summary>
    private static uint[] JoinAtOnce(PartyManager parties, uint[] guests)
    {
        using var start = new Barrier(guests.Length);
        var joined = new bool[guests.Length];
        var threads = guests.Select((guest, i) => new Thread(() =>
        {
            start.SignalAndWait();
            joined[i] = parties.Join(Leader, "leader", guest, $"guest{guest}", out _) is not null;
        })).ToArray();
        foreach (var t in threads) t.Start();
        foreach (var t in threads) t.Join();
        return guests.Where((_, i) => joined[i]).ToArray();
    }

    private static void ShouldBeValid(PartyData party, PartyManager parties)
    {
        party.Members.Count.Should().BeLessThanOrEqualTo(PartyData.MaxMembers);
        party.Members.Select(m => m.Id).Should().OnlyHaveUniqueItems();
        party.Members.Should().AllSatisfy(m => parties.GetPartyByMemberId(m.Id).Should().BeSameAs(party));
    }

    [Fact]
    public void TwoGuests_IntoPartyWithOneFreeSlot_OnlyOneGetsIn()
    {
        for (var run = 0; run < 200; run++)
        {
            var parties = new PartyManager(new FakeTimeProvider());
            for (uint guest = 2; guest < PartyData.MaxMembers; guest++)
            {
                parties.Join(Leader, "leader", guest, $"guest{guest}", out _).Should().NotBeNull();
            }

            var joined = JoinAtOnce(parties, [100, 101]);

            joined.Should().ContainSingle();
            var party = parties.GetPartyByMemberId(Leader)!;
            party.Members.Should().HaveCount(PartyData.MaxMembers);
            ShouldBeValid(party, parties);
            parties.GetPartyByMemberId(joined[0] == 100 ? 101u : 100u).Should().BeNull();
        }
    }

    [Fact]
    public void ManyGuests_AtOnce_FillThePartyAndNoMore()
    {
        for (var run = 0; run < 50; run++)
        {
            var parties = new PartyManager(new FakeTimeProvider());
            // the leader alone has no party yet: the first join creates it
            var joined = JoinAtOnce(parties, [.. Enumerable.Range(100, 20).Select(i => (uint)i)]);

            joined.Should().HaveCount(PartyData.MaxMembers - 1);
            var party = parties.GetPartyByMemberId(Leader)!;
            party.Members.Should().HaveCount(PartyData.MaxMembers);
            ShouldBeValid(party, parties);
        }
    }

    [Fact]
    public void SameGuest_TwiceAtOnce_JoinsOnce()
    {
        for (var run = 0; run < 200; run++)
        {
            var parties = new PartyManager(new FakeTimeProvider());
            parties.Join(Leader, "leader", 2, "guest2", out _).Should().NotBeNull();

            JoinAtOnce(parties, [100, 100]).Should().ContainSingle();
            ShouldBeValid(parties.GetPartyByMemberId(Leader)!, parties);
        }
    }
}
