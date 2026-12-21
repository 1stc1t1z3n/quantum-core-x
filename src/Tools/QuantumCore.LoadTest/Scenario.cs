using System.Globalization;

namespace QuantumCore.LoadTest;

internal enum BotAction
{
    Move,
    Attack,
    Chat,
    Shop
}

/// <summary>Weight of each action of a bot step (S2-29): "move=60,attack=25,chat=10,shop=5"</summary>
internal sealed record Mix(int Move, int Attack, int Chat, int Shop)
{
    public static readonly Mix Default = new(60, 25, 10, 5);

    public int Total => Move + Attack + Chat + Shop;

    public static Mix Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var mix = new Mix(0, 0, 0, 0);
        foreach (var part in text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var kv = part.Split('=', 2, StringSplitOptions.TrimEntries);
            if (kv.Length != 2 || !int.TryParse(kv[1], NumberStyles.None, CultureInfo.InvariantCulture, out var w))
                throw new ArgumentException($"--mix: \"{part}\" is not name=weight (integer weight, 0 or more)");
            mix = kv[0] switch
            {
                "move" => mix with { Move = w },
                "attack" => mix with { Attack = w },
                "chat" => mix with { Chat = w },
                "shop" => mix with { Shop = w },
                _ => throw new ArgumentException($"--mix: unknown action \"{kv[0]}\" (move, attack, chat, shop)")
            };
        }

        return mix.Total > 0 ? mix : throw new ArgumentException("--mix: at least one weight must be positive");
    }

    public override string ToString() => $"move={Move},attack={Attack},chat={Chat},shop={Shop}";
}

/// <summary>
/// What one bot does at each step, at a real player's pace (S2-29): the mix picks the action, and a chat or a shop
/// visit sooner than its gap after the last one becomes a move. So a bot stays far under the chat limit (S2-10:
/// 10 lines a second) and the packet limit (S2-35) whatever the mix: one chat line per <c>chatGap</c>, one shop
/// visit (3 packets) per <c>shopGap</c>, a fight paced by <c>HeadlessClient.AttackInterval</c>.
/// </summary>
internal sealed class Scenario(Mix mix, TimeSpan chatGap, TimeSpan shopGap)
{
    private TimeSpan? _lastChat, _lastShop;

    /// <param name="roll">0 to <see cref="Mix.Total"/> - 1</param>
    /// <param name="now">Time since the bot started</param>
    public BotAction Next(int roll, TimeSpan now)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(roll);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(roll, mix.Total);
        var action = (roll -= mix.Move) < 0 ? BotAction.Move
            : (roll -= mix.Attack) < 0 ? BotAction.Attack
            : roll - mix.Chat < 0 ? BotAction.Chat
            : BotAction.Shop;
        switch (action)
        {
            case BotAction.Chat when now - _lastChat < chatGap:
            case BotAction.Shop when now - _lastShop < shopGap:
                return BotAction.Move;
            case BotAction.Chat:
                _lastChat = now;
                break;
            case BotAction.Shop:
                _lastShop = now;
                break;
        }

        return action;
    }
}
