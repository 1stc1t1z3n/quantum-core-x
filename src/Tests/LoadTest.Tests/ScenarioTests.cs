using AwesomeAssertions;
using QuantumCore.LoadTest;
using Xunit;

namespace LoadTest.Tests;

public class ScenarioTests
{
    private static readonly TimeSpan ChatGap = TimeSpan.FromSeconds(10), ShopGap = TimeSpan.FromSeconds(30);

    [Fact]
    public void MixParse_ReadsTheWeightsAndLeavesTheMissingAtZero()
    {
        Mix.Parse("move=60, attack=25,chat=10,shop=5").Should().Be(new Mix(60, 25, 10, 5));
        Mix.Parse("attack=1").Should().Be(new Mix(0, 1, 0, 0));
        Mix.Parse(Mix.Default.ToString()).Should().Be(Mix.Default);
    }

    [Theory]
    [InlineData("")]
    [InlineData("move=0,chat=0")]
    [InlineData("move=-1")]
    [InlineData("move")]
    [InlineData("jump=5")]
    public void MixParse_RefusesWhatIsNotAMix(string text)
    {
        var parse = () => Mix.Parse(text);
        parse.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Next_EachRollFallsInItsActionsShare()
    {
        var mix = new Mix(2, 3, 1, 1);
        // a fresh scenario for each roll: no gap holds anything back
        Enumerable.Range(0, mix.Total).Select(r => new Scenario(mix, ChatGap, ShopGap).Next(r, TimeSpan.Zero))
            .Should().Equal(BotAction.Move, BotAction.Move, BotAction.Attack, BotAction.Attack, BotAction.Attack,
                BotAction.Chat, BotAction.Shop);
    }

    [Fact]
    public void Next_AChatOrAVisitBeforeItsGapIsAMove()
    {
        var chatOnly = new Scenario(new Mix(0, 0, 1, 0), ChatGap, ShopGap);
        chatOnly.Next(0, TimeSpan.FromSeconds(1)).Should().Be(BotAction.Chat);
        chatOnly.Next(0, TimeSpan.FromSeconds(10.9)).Should().Be(BotAction.Move);
        chatOnly.Next(0, TimeSpan.FromSeconds(11)).Should().Be(BotAction.Chat);

        var shopOnly = new Scenario(new Mix(0, 0, 0, 1), ChatGap, ShopGap);
        shopOnly.Next(0, TimeSpan.Zero).Should().Be(BotAction.Shop);
        shopOnly.Next(0, TimeSpan.FromSeconds(29)).Should().Be(BotAction.Move);
        shopOnly.Next(0, TimeSpan.FromSeconds(30)).Should().Be(BotAction.Shop);
    }

    /// <summary>
    /// The chat limit of S2-10 is 10 lines a second per connection. A bot that only wants to talk, stepping at the
    /// fastest pace the options allow (200 ms), for 10 minutes: never two lines closer than the gap, so far under.
    /// </summary>
    [Fact]
    public void Next_AllChatAtTheFastestStep_NeverTwoLinesWithinTheGap()
    {
        var gap = TimeSpan.FromMilliseconds(1000); // the least --chat-ms
        var scenario = new Scenario(new Mix(0, 0, 1, 0), gap, ShopGap);
        var lines = new List<TimeSpan>();
        for (var now = TimeSpan.Zero; now < TimeSpan.FromMinutes(10); now += TimeSpan.FromMilliseconds(200))
        {
            if (scenario.Next(0, now) == BotAction.Chat) lines.Add(now);
        }

        lines.Should().HaveCount(600);
        lines.Zip(lines.Skip(1), (a, b) => b - a).Should().OnlyContain(d => d >= gap);
    }

    [Fact]
    public void Next_TheDefaultMix_ChoosesAboutItsShares()
    {
        var scenario = new Scenario(Mix.Default, ChatGap, ShopGap);
        var rng = new Random(7);
        var counts = new Dictionary<BotAction, int>();
        // 10 minutes at the default step (1 s): chat at most every 10 s, the shop every 30 s
        for (var s = 0; s < 600; s++)
        {
#pragma warning disable CA5394 // seeded on purpose: the same rolls on every run
            var action = scenario.Next(rng.Next(Mix.Default.Total), TimeSpan.FromSeconds(s));
#pragma warning restore CA5394
            counts[action] = counts.GetValueOrDefault(action) + 1;
        }

        counts[BotAction.Attack].Should().BeInRange(120, 180, "25 % of 600 steps");
        counts[BotAction.Chat].Should().BeInRange(20, 60, "10 % of the steps, at most one each 10 s");
        counts[BotAction.Shop].Should().BeInRange(5, 20, "5 % of the steps, at most one each 30 s");
    }

    [Theory]
    [InlineData("--move-ms", "399")]
    [InlineData("--chat-ms", "999")]
    [InlineData("--shop-ms", "4999")]
    [InlineData("--monsters", "-1")]
    [InlineData("--mix", "move=0")]
    public void OptionsParse_RefusesAFasterPaceThanAPlayers(string option, string value)
    {
        var parse = () => Options.Parse([option, value]);
        parse.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void OptionsParse_TheMixAndTheMonsters()
    {
        var o = Options.Parse(["--bots", "100", "--mix", "move=1,attack=1", "--shop-ms", "60000"]);
        o.Mix.Should().Be(new Mix(1, 1, 0, 0));
        o.ShopMs.Should().Be(60_000);
        o.MonsterCount.Should().Be(50, "half the bots by default");
        Options.Parse(["--bots", "3"]).MonsterCount.Should().Be(5);
        Options.Parse(["--monsters", "7"]).MonsterCount.Should().Be(7);
    }
}
