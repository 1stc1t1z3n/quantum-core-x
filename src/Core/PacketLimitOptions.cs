using System.Globalization;

namespace QuantumCore;

/// <summary>
/// S2-35: packets a connection may send per second, counted before any handler. Over <see cref="PerSecond"/>, or over
/// the limit of its header, a packet is dropped (and, in game, counts as abuse); over <see cref="CloseAtPerSecond"/>
/// the connection closes. The window is a fixed second. 0 in a limit: no limit there.
/// </summary>
public class PacketLimitOptions
{
    /// <summary>false: nothing is limited (tests, load tests)</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>All packets of one connection a second; more are dropped</summary>
    public int PerSecond { get; set; } = 300;

    /// <summary>All packets of one connection a second, dropped ones included, above which it closes</summary>
    public int CloseAtPerSecond { get; set; } = 1000;

    /// <summary>Packets of one header a second, for a header not in <see cref="Headers"/>; more are dropped</summary>
    public int PerHeaderPerSecond { get; set; } = 30;

    /// <summary>
    /// Limit a second of a header ("0x02" or "2"), in place of <see cref="PerHeaderPerSecond"/>. The defaults: the
    /// packets a player sends in bursts (a hit or an arrow per target, the steps, picking up the drops) get more, the
    /// login, the character screen and the guild (database work) get less. A configured key replaces its default;
    /// of two spellings of one header ("0x0B" and "11"), the one added later wins.
    /// </summary>
    public Dictionary<string, int> Headers { get; set; } = new(StringComparer.OrdinalIgnoreCase)
    {
        ["0x02"] = 100, // Attack: one per target hit
        ["0x03"] = 50, // Chat: above the chat limit of its own (S2-10)
        ["0x07"] = 100, // CharacterMove
        ["0x08"] = 100, // SyncPosition: one per target pushed
        ["0x0B"] = 60, // ItemUse
        ["0x0D"] = 60, // ItemMove
        ["0x0F"] = 100, // ItemPickup: the drops around
        ["0x33"] = 100, // FlyTargeting
        ["0x35"] = 100, // AddFlyTargeting: one per target
        ["0x36"] = 60, // Shoot
        ["0x04"] = 10, // CreateCharacter
        ["0x05"] = 10, // DeleteCharacter
        ["0x06"] = 10, // SelectCharacter
        ["0x0A"] = 10, // EnterGame
        ["0x50"] = 10, // Guild
        ["0x6D"] = 10, // TokenLogin
        ["0x6F"] = 10, // LoginRequest
    };

    /// <summary>In game, dropped packets that close the connection, on the abuse counter of the corrections and the
    /// refused attacks (one point lost each 10 s); 0: dropped packets do not count</summary>
    public int DroppedToKick { get; set; } = 50;

    /// <summary>The limit of each header (0: none); throws on a key that is not a byte</summary>
    public int[] HeaderLimits()
    {
        var limits = new int[byte.MaxValue + 1];
        Array.Fill(limits, Math.Max(0, PerHeaderPerSecond));
        foreach (var (key, limit) in Headers)
        {
            var text = key.Trim();
            var hex = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
            if (!byte.TryParse(hex ? text[2..] : text, hex ? NumberStyles.HexNumber : NumberStyles.None,
                    CultureInfo.InvariantCulture, out var header))
            {
                throw new FormatException(
                    $"Hosting:PacketLimits:Headers: \"{key}\" is not a header (0x00 to 0xFF, or 0 to 255)");
            }

            limits[header] = Math.Max(0, limit);
        }

        return limits;
    }
}
