using AwesomeAssertions;
using QuantumCore.Game.World;
using QuantumCore.Game.World.Entities;

namespace Game.Tests;

/// <summary>S1-05: server-side movement check (SEC-27, SEC-28 of docs/qa/matriz-seguranca-e2e.md)</summary>
public class MovementValidatorTests
{
    // a run animation of 400 units/s; speed 150 is the default of a new character
    private const double AnimationSpeed = 400;
    private static readonly double DefaultSpeed = Entity.RunSpeedPerMs(AnimationSpeed, 150);

    private const int StartX = 500_000, StartY = 900_000;

    [Theory]
    [InlineData(150, 1)]
    [InlineData(150, 2)]
    [InlineData(100, 3)]
    [InlineData(200, 4)]
    [InlineData(255, 5)]
    [InlineData(50, 6)]
    public void NormalPlayer_OneHourWithJitterAndLagSpikes_IsNeverCorrected(byte movementSpeed, int seed)
    {
        var speed = Entity.RunSpeedPerMs(AnimationSpeed, movementSpeed);
#pragma warning disable CA5394 // a seeded, repeatable simulation: not security
        var validator = new MovementValidator(StartX, StartY);
        var random = new Random(seed);
        var terrain = new OpenField();

        double clientMs = 0, x = StartX, y = StartY, arrivalMs = 0, angle = 0;
        var packets = 0;
        while (clientMs < TimeSpan.FromHours(1).TotalMilliseconds)
        {
            // runs at full speed, turning now and then; reports every 300 ms (+ frame time), or stands for a while
            // and is pushed around a bit (attacks, knockback), reporting WAIT every 100 ms
            var standing = random.NextDouble() < 0.1;
            var step = standing ? 100 + random.Next(17) : 300 + random.Next(17);
            clientMs += step;
            if (random.NextDouble() < 0.2) angle = random.NextDouble() * Math.Tau;
            var distance = standing ? random.Next(0, 30) : speed * step;
            x += Math.Cos(angle) * distance;
            y += Math.Sin(angle) * distance;

            // 20-270 ms of latency; a 2 s lag spike every ~5 minutes; TCP keeps the order
            var latency = 20 + random.NextDouble() * 250;
            if (random.NextDouble() < 1.0 / 1000) latency += 2000;
            arrivalMs = Math.Max(arrivalMs, clientMs + latency);

            var verdict = validator.Check((int)Math.Round(x), (int)Math.Round(y), arrivalMs, speed, terrain);

            verdict.Should().Be(MovementVerdict.Accepted,
                $"packet {packets} at {clientMs:0} ms ({validator.LastViolation}: {validator.LastDistance:0} of " +
                $"{validator.LastAllowed:0} units)");
            packets++;
        }

#pragma warning restore CA5394
        packets.Should().BeGreaterThan(10_000);
    }

    [Fact]
    public void SpeedHack_ShortJumps_AreCorrectedAndTheAnchorKeepsTheSpeed()
    {
        // SEC-27: jumps of 180 units every ~35 ms, alternating WAIT and MOVE (about 5000 units/s)
        var validator = new MovementValidator(StartX, StartY);
        var verdicts = new List<MovementVerdict>();
        var violations = new List<MovementViolation>();
        var now = 0.0;
        for (var i = 1; i <= 30; i++)
        {
            now = i * 35;
            var verdict = validator.Check(StartX + i * 180, StartY, now, DefaultSpeed, new OpenField());
            verdicts.Add(verdict);
            if (verdict == MovementVerdict.Corrected) violations.Add(validator.LastViolation);
        }

        verdicts.Should().Contain(MovementVerdict.Corrected);
        verdicts.Should().NotContain(MovementVerdict.Disconnect);
        violations[0].Should().Be(MovementViolation.TooFast);
        // no further than the speed allows: the full starting budget, the refills of the elapsed time and the slack
        var allowed = DefaultSpeed * (MovementValidator.BurstMs + now * MovementValidator.RateMargin) +
                      MovementValidator.Slack;
        (validator.AnchorX - StartX).Should().BeLessThanOrEqualTo((int)allowed).And.BeLessThan(30 * 180);
        validator.AnchorY.Should().Be(StartY);
    }

    [Fact]
    public void SpeedHack_KeptUp_ClosesTheConnectionAfterRepeatedCorrections()
    {
        var validator = new MovementValidator(StartX, StartY);
        var corrections = 0;
        var verdict = MovementVerdict.Accepted;
        var now = 0.0;
        for (var i = 1; i < 10_000 && verdict != MovementVerdict.Disconnect; i++)
        {
            now = i * 35;
            verdict = validator.Check(StartX + i * 180, StartY, now, DefaultSpeed, null);
            if (verdict == MovementVerdict.Corrected) corrections++;
        }

        verdict.Should().Be(MovementVerdict.Disconnect);
        // about one correction per grace period; the counter decays a little between them
        corrections.Should().BeInRange((int)MovementValidator.DisconnectScore - 1,
            (int)MovementValidator.DisconnectScore + 1);
        now.Should().BeLessThan(15_000, "a cheater does not keep playing for long");
    }

    [Fact]
    public void Teleport_IsCorrectedAndThePositionStays()
    {
        var validator = new MovementValidator(StartX, StartY);

        validator.Check(StartX + 3000, StartY, 5000, DefaultSpeed, null).Should().Be(MovementVerdict.Corrected);

        validator.LastViolation.Should().Be(MovementViolation.TooFar);
        (validator.AnchorX, validator.AnchorY).Should().Be((StartX, StartY));
        // the original's limit: 25 m in one packet, whatever the saved budget
        validator.Check(StartX + 2400, StartY, 6000, 10, null).Should().Be(MovementVerdict.Accepted);
    }

    [Fact]
    public void AfterACorrection_PacketsInFlightAreDroppedWithoutCounting()
    {
        var validator = new MovementValidator(StartX, StartY);
        validator.Check(StartX + 3000, StartY, 1000, DefaultSpeed, null).Should().Be(MovementVerdict.Corrected);

        // the client sent these before it got the correction
        validator.Check(StartX + 3100, StartY, 1100, DefaultSpeed, null).Should().Be(MovementVerdict.Ignored);
        validator.Check(StartX + 3200, StartY, 2900, DefaultSpeed, null).Should().Be(MovementVerdict.Ignored);
        // then it moves on from where it was put back
        validator.Check(StartX + 100, StartY, 3000, DefaultSpeed, null).Should().Be(MovementVerdict.Accepted);
    }

    [Fact]
    public void Corrections_FarApart_NeverCloseTheConnection()
    {
        // the counter decays: a correction now and then (a long lag spike) is not abuse
        var validator = new MovementValidator(StartX, StartY);
        for (var i = 1; i <= 50; i++)
        {
            var verdict = validator.Check(StartX + 3000, StartY, i * MovementValidator.ScoreDecayMs, DefaultSpeed,
                null);
            verdict.Should().Be(MovementVerdict.Corrected);
        }
    }

    [Fact]
    public void Wall_CrossingIsRefused_WalkingAlongItIsNot()
    {
        // SEC-28: a wall 200 units thick across the way
        var terrain = new Wall(StartX + 100, StartX + 300);
        var validator = new MovementValidator(StartX, StartY);

        validator.Check(StartX + 400, StartY, 1000, DefaultSpeed, terrain).Should().Be(MovementVerdict.Corrected);
        validator.LastViolation.Should().Be(MovementViolation.Blocked);
        validator.AnchorX.Should().Be(StartX);

        // up to the wall and along it, in steps of 300 ms
        validator.Check(StartX + 99, StartY, 3000, DefaultSpeed, terrain).Should().Be(MovementVerdict.Accepted);
        validator.Check(StartX + 99, StartY + 200, 3300, DefaultSpeed, terrain).Should()
            .Be(MovementVerdict.Accepted);
    }

    [Fact]
    public void ThinWall_TwoCellsThick_IsRefused()
    {
        var terrain = new Wall(StartX + 100, StartX + 200);
        var validator = new MovementValidator(StartX, StartY);

        validator.Check(StartX + 300, StartY, 1000, DefaultSpeed, terrain).Should().Be(MovementVerdict.Corrected);
        validator.LastViolation.Should().Be(MovementViolation.Blocked);
    }

    [Fact]
    public void HighRoundTrip_PacketsSentBeforeTheCorrectionDoNotCount()
    {
        // 1.5 s round trip, sustained: the client keeps sending from where it was for 1.5 s after the correction
        var validator = new MovementValidator(StartX, StartY);
        validator.Check(StartX + 3000, StartY, 1000, DefaultSpeed, null).Should().Be(MovementVerdict.Corrected);

        for (var ms = 1100; ms <= 2500; ms += 100)
        {
            validator.Check(StartX + 3000 + ms, StartY, ms, DefaultSpeed, null).Should().Be(MovementVerdict.Ignored);
        }

        validator.Check(StartX + 100, StartY, 2600, DefaultSpeed, null).Should().Be(MovementVerdict.Accepted);
    }

    [Fact]
    public void BlockedTarget_IsRefused()
    {
        var terrain = new Wall(StartX + 100, StartX + 300);
        var validator = new MovementValidator(StartX, StartY);

        validator.Check(StartX + 150, StartY, 1000, DefaultSpeed, terrain).Should().Be(MovementVerdict.Corrected);
        validator.LastViolation.Should().Be(MovementViolation.Blocked);
    }

    [Fact]
    public void CuttingACorner_IsAccepted()
    {
        // the straight line between two reports clips a 50-unit post the client walked around
        var terrain = new Wall(StartX + 100, StartX + 150);
        var validator = new MovementValidator(StartX, StartY);

        validator.Check(StartX + 300, StartY, 1000, DefaultSpeed, terrain).Should().Be(MovementVerdict.Accepted);
    }

    [Fact]
    public void StandingOnABlockedCell_CanWalkOut()
    {
        // map data that does not match the client must not trap the player
        var terrain = new Wall(StartX - 100, StartX + 100);
        var validator = new MovementValidator(StartX, StartY);

        validator.Check(StartX + 300, StartY, 1000, DefaultSpeed, terrain).Should().Be(MovementVerdict.Accepted);
    }

    [Fact]
    public void OutOfTheMap_IsRefused()
    {
        var terrain = new OpenField(maxX: StartX + 200);
        var validator = new MovementValidator(StartX, StartY);

        validator.Check(StartX + 300, StartY, 1000, DefaultSpeed, terrain).Should().Be(MovementVerdict.Corrected);
        validator.LastViolation.Should().Be(MovementViolation.Blocked);
    }

    [Fact]
    public void Reset_StartsAgainFromThePositionTheServerSet()
    {
        var validator = new MovementValidator(StartX, StartY);

        validator.Reset(StartX + 50_000, StartY);

        validator.Check(StartX + 50_100, StartY, 1000, DefaultSpeed, null).Should().Be(MovementVerdict.Accepted);
        validator.Check(StartX, StartY, 1100, DefaultSpeed, null).Should().Be(MovementVerdict.Corrected);
    }

    [Theory]
    [InlineData(100)]
    [InlineData(150)]
    [InlineData(40)]
    [InlineData(255)]
    public void RunSpeed_IsTheSpeedGotoMovesWith(byte movementSpeed)
    {
        // Goto: duration = distance / animation speed * 1000 * percent / 100
        var percent = movementSpeed > 100 ? 10000 / movementSpeed : 200 - movementSpeed;
        const double distance = 1000;
        var duration = (int)(distance / AnimationSpeed * 1000) * percent / 100;

        (Entity.RunSpeedPerMs(AnimationSpeed, movementSpeed) * duration).Should().BeApproximately(distance, 1);
    }

    private sealed class OpenField(int maxX = int.MaxValue) : IMovementTerrain
    {
        public bool IsWalkable(int x, int y) => x < maxX;
    }

    /// <summary>Blocked for minX &lt;= x &lt; maxX</summary>
    private sealed class Wall(int minX, int maxX) : IMovementTerrain
    {
        public bool IsWalkable(int x, int y) => x < minX || x >= maxX;
    }
}
