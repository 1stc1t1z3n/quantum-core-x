namespace QuantumCore.Game.World;

/// <summary>Ground a character walks on, as the movement check sees it (implemented by <see cref="Map"/>)</summary>
internal interface IMovementTerrain
{
    /// <summary>True if a character may stand at the position: inside the map and not BLOCK or OBJECT</summary>
    bool IsWalkable(int x, int y);
}

internal enum MovementVerdict
{
    /// <summary>The position is plausible: use it and send it to the players around</summary>
    Accepted,

    /// <summary>Refused, but a correction was sent less than <see cref="MovementValidator.GraceMs"/> ago:
    /// the packets the client sent before it got the correction are dropped without counting</summary>
    Ignored,

    /// <summary>Refused: put the character back at <see cref="MovementValidator.AnchorX"/>/
    /// <see cref="MovementValidator.AnchorY"/> and tell the client</summary>
    Corrected,

    /// <summary>Refused, and the corrections came too often: close the connection</summary>
    Disconnect
}

internal enum MovementViolation
{
    None,

    /// <summary>More than <see cref="MovementValidator.MaxStepDistance"/> in one packet</summary>
    TooFar,

    /// <summary>More than the movement speed allows in the time since the last packets</summary>
    TooFast,

    /// <summary>Into a BLOCK/OBJECT cell, through a wall, or out of the map</summary>
    Blocked
}

/// <summary>
/// S1-05: server-side check of the positions a client reports in <c>CharacterMove</c> (SEC-27, SEC-28).
/// <para>
/// The client reports its own position: every 300 ms while it runs, at most every 100 ms while it stands and is
/// moved (attacks, knockback), and when it starts or stops. The check measures the path between two reports
/// against a distance budget that refills at the movement speed in server time, so the client's own time in
/// the packet is never trusted. The budget can hold up to <see cref="BurstMs"/> of movement: packets held back by
/// latency and then delivered in a burst use what was saved while they were on the way.
/// </para>
/// <para>
/// A refused position is corrected (the character goes back to the last accepted position, like the original
/// does with <c>Show</c>) instead of closing the connection; only repeated corrections close it, with a counter
/// that decays over time. No allocations: this runs for every movement packet.
/// </para>
/// </summary>
internal sealed class MovementValidator
{
    /// <summary>Most one packet may move, in map units (25 m, the original's limit when not riding)</summary>
    public const double MaxStepDistance = 2500;

    /// <summary>The budget refills this much faster than the nominal speed: rounding, frame timing, timer drift</summary>
    public const double RateMargin = 1.25;

    /// <summary>Movement the budget can hold, in ms at the nominal speed: covers latency spikes</summary>
    public const double BurstMs = 3000;

    /// <summary>One-off overdraft of the budget, in map units, for rounding of the reported positions</summary>
    public const double Slack = 250;

    /// <summary>Distance between two samples of the path when looking for walls, in map units (half a cell)</summary>
    public const double PathSampleDistance = 25;

    /// <summary>
    /// Blocked length a path may cross, in map units (one 50-unit cell). Two reports 300 ms apart are joined by a
    /// straight line, which cuts the corner the client walked around; a wall of two cells or more is refused
    /// </summary>
    public const double MaxBlockedRun = 50;

    /// <summary>
    /// After a correction, refused packets in this window are dropped without counting (in ms): the packets the
    /// client sent before the correction reached it, with a round trip of up to about 2 s
    /// </summary>
    public const double GraceMs = 2000;

    /// <summary>The abuse counter loses one point per this many ms</summary>
    public const double ScoreDecayMs = 10_000;

    /// <summary>Corrections (counter points) that close the connection</summary>
    public const double DisconnectScore = 5;

    private bool _started;
    private double _lastMs;
    private double _budget;
    private double _score;
    private double _scoreAtMs;
    private double _correctedAtMs = double.NegativeInfinity;

    // the tick counts the moves and attacks, the connection's thread the dropped chat lines (S2-10)
    private readonly Lock _scoreLock = new();

    public MovementValidator(int x, int y)
    {
        AnchorX = x;
        AnchorY = y;
    }

    /// <summary>Last accepted position: where a refused movement puts the character back</summary>
    public int AnchorX { get; private set; }

    public int AnchorY { get; private set; }

    /// <summary>Why the last refused position was refused</summary>
    public MovementViolation LastViolation { get; private set; }

    /// <summary>Path length of the last checked position</summary>
    public double LastDistance { get; private set; }

    /// <summary>Distance the budget allowed for the last checked position</summary>
    public double LastAllowed { get; private set; }

    /// <summary>The server placed the character (spawn, teleport, respawn): start again from there</summary>
    public void Reset(int x, int y)
    {
        AnchorX = x;
        AnchorY = y;
        _started = false;
    }

    /// <param name="x">Reported position</param>
    /// <param name="y">Reported position</param>
    /// <param name="nowMs">Server time in ms (monotonic)</param>
    /// <param name="unitsPerMs">Nominal movement speed of the character, in map units per ms</param>
    /// <param name="terrain">Walls and map limits, or null to skip that part</param>
    public MovementVerdict Check(int x, int y, double nowMs, double unitsPerMs, IMovementTerrain? terrain)
    {
        var burst = unitsPerMs * BurstMs;
        if (!_started)
        {
            // starts full: a character that just spawned or was placed has been standing still
            _started = true;
            _budget = burst;
        }
        else if (nowMs > _lastMs)
        {
            _budget = Math.Min(burst, _budget + (nowMs - _lastMs) * unitsPerMs * RateMargin);
        }

        _lastMs = Math.Max(_lastMs, nowMs);

        var dx = (double)x - AnchorX;
        var dy = (double)y - AnchorY;
        var distance = Math.Sqrt(dx * dx + dy * dy);
        LastDistance = distance;
        LastAllowed = Math.Min(MaxStepDistance, _budget + Slack);

        var violation = MovementViolation.None;
        if (distance > MaxStepDistance)
        {
            violation = MovementViolation.TooFar;
        }
        else if (distance > _budget + Slack)
        {
            violation = MovementViolation.TooFast;
        }
        else if (terrain is not null && CrossesBlock(terrain, AnchorX, AnchorY, x, y, distance))
        {
            violation = MovementViolation.Blocked;
        }

        if (violation == MovementViolation.None)
        {
            // may go below zero by up to Slack: an overdraft paid back by the next refills, not a free step
            _budget -= distance;
            AnchorX = x;
            AnchorY = y;
            return MovementVerdict.Accepted;
        }

        LastViolation = violation;
        if (nowMs - _correctedAtMs < GraceMs)
        {
            return MovementVerdict.Ignored;
        }

        _correctedAtMs = nowMs;
        return AddScore(nowMs, 1) ? MovementVerdict.Disconnect : MovementVerdict.Corrected;
    }

    /// <summary>
    /// S2-04: another abuse (a refused attack) on the same counter as the corrections, worth
    /// <paramref name="points"/> of the <see cref="DisconnectScore"/>. Not counted in the <see cref="GraceMs"/> after a
    /// correction: what the client sent from where it was before it got the correction. True: close the connection.
    /// </summary>
    public bool AddAbuse(double nowMs, double points) => nowMs - _correctedAtMs >= GraceMs && AddScore(nowMs, points);

    private bool AddScore(double nowMs, double points)
    {
        lock (_scoreLock)
        {
            // a later time from the other thread first: no decay backwards
            _score = Math.Max(0, _score - Math.Max(0, nowMs - _scoreAtMs) / ScoreDecayMs) + points;
            _scoreAtMs = Math.Max(_scoreAtMs, nowMs);
            // fractions of it (1/50 for a too-fast hit) add up a hair under the score in doubles: 50 × 0.1 = 4.999...
            return _score >= DisconnectScore - 1e-9;
        }
    }

    /// <summary>
    /// True if the straight path enters a cell where the character cannot stand: the target itself, or a
    /// blocked stretch longer than <see cref="MaxBlockedRun"/> (a wall). A character that already stands on such
    /// a cell (map data that does not match the client) may walk out of it, so it is never trapped.
    /// </summary>
    private static bool CrossesBlock(IMovementTerrain terrain, int fromX, int fromY, int toX, int toY,
        double distance)
    {
        if (!terrain.IsWalkable(fromX, fromY))
        {
            return false;
        }

        if (!terrain.IsWalkable(toX, toY))
        {
            return true;
        }

        var samples = (int)(distance / PathSampleDistance);
        if (samples < 2)
        {
            return false;
        }

        var sampleLength = distance / samples;
        var blocked = 0.0;
        for (var i = 1; i < samples; i++)
        {
            var t = (double)i / samples;
            var sx = (int)Math.Round(fromX + (toX - fromX) * t);
            var sy = (int)Math.Round(fromY + (toY - fromY) * t);
            if (terrain.IsWalkable(sx, sy))
            {
                blocked = 0;
                continue;
            }

            blocked += sampleLength;
            if (blocked > MaxBlockedRun)
            {
                return true;
            }
        }

        return false;
    }
}
