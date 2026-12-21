using System.Globalization;
using QuantumCore.Core.Utils;

#pragma warning disable CA5394 // the DI's Random: SecureRandom (crypto) in production, a fixed one in tests (S1-81)

namespace QuantumCore.Game.Skills;

/// <summary>
/// Values a skill formula (skill_proto polys) can reference. All of them come from the caster.
/// </summary>
public readonly record struct SkillFormulaVariables
{
    /// <summary>Skill power: power-by-level / 100 * max level for class skills, the raw level for passives.</summary>
    public double K { get; init; }

    public double Lv { get; init; }
    public double Iq { get; init; }
    public double Str { get; init; }
    public double Dex { get; init; }
    public double Con { get; init; }
    public double Atk { get; init; }
    public double Mwep { get; init; }

    /// <summary>The weapon's physical value of this hit (<c>wep</c>)</summary>
    public double Wep { get; init; }

    /// <summary>The ambush bonus in percent / 100 (<c>ek</c>)</summary>
    public double Ek { get; init; }
    public double Ar { get; init; }
    public double Def { get; init; }
    public double Odef { get; init; }
    public double MaxHp { get; init; }
    public double MaxSp { get; init; }
    public double MaxV { get; init; }

    /// <summary>Current SP (or HP for skills paid with HP); only SP cost formulas use it.</summary>
    public double V { get; init; }
    public double Chain { get; init; }
    public double HorseLevel { get; init; }
}

/// <summary>
/// Evaluates skill formulas such as <c>(iq*0.3+5)*(2*k+0.5)/(k+1.5)</c>: numbers with decimals,
/// <c>+ - * / ^</c>, parentheses, unary minus, the variables of <see cref="SkillFormulaVariables"/> and the
/// functions floor, min, max, sqrt, abs, mod, number/irand (random integer between a and b, inclusive).
/// </summary>
public static class SkillFormula
{
    /// <summary>
    /// Evaluates <paramref name="formula"/>. Empty and "none" evaluate to 0. Returns false for a formula that
    /// does not parse or does not give a finite number.
    /// </summary>
    /// <param name="random">the dice of number(a,b); <see cref="SecureRandom"/> when null</param>
    public static bool TryEvaluate(ReadOnlySpan<char> formula, in SkillFormulaVariables variables, out double result,
        Random? random = null)
    {
        result = 0;
        var trimmed = formula.Trim();
        if (trimmed.IsEmpty || trimmed.Equals("none", StringComparison.OrdinalIgnoreCase)) return true;

        var parser = new Parser(trimmed, variables, random ?? SecureRandom.Instance);
        if (!parser.TryParse(out var value) || !double.IsFinite(value)) return false;

        result = value;
        return true;
    }

    /// <summary>
    /// k of a class skill: power of the skill level (percent) * max level / 100, as the original server does.
    /// Max level is 1 for class skills, so M1 gives 0.5 and P gives 1.25.
    /// </summary>
    public static double ClassSkillK(int level, int maxLevel) =>
        SkillPowerByLevel[Math.Clamp(level, 0, SkillPowerByLevel.Length - 1)] * maxLevel / 100.0;

    /// <summary>
    /// Skill power (percent) per skill level 0..40, from the original server's <c>locale</c> table in the
    /// common database (key <c>SKILL_POWER_BY_LEVEL</c>, the same for every job).
    /// </summary>
    // ponytail: constant, load it from data if a server ever needs a different table
    private static ReadOnlySpan<byte> SkillPowerByLevel =>
    [
        0, 5, 6, 8, 10, 12, 14, 16, 18, 20, 22, 24, 26, 28, 30, 32, 34, 36, 38, 40,
        50, 52, 54, 56, 58, 60, 63, 66, 69, 72,
        82, 85, 88, 91, 94, 98, 102, 106, 110, 115,
        125
    ];

    private ref struct Parser
    {
        private readonly ReadOnlySpan<char> _s;
        private readonly SkillFormulaVariables _vars;
        private readonly Random _random;
        private const int MaxDepth = 64;
        private int _pos;
        private int _depth;
        private bool _failed;

        public Parser(ReadOnlySpan<char> s, SkillFormulaVariables vars, Random random)
        {
            _s = s;
            _vars = vars;
            _random = random;
        }

        public bool TryParse(out double value)
        {
            value = Expression();
            SkipSpaces();
            return !_failed && _pos == _s.Length;
        }

        // expression := term (('+' | '-') term)*
        private double Expression()
        {
            // nesting only grows through here (parentheses and function arguments)
            if (++_depth > MaxDepth) return Fail();
            var value = Term();
            while (!_failed)
            {
                if (Accept('+')) value += Term();
                else if (Accept('-')) value -= Term();
                else break;
            }

            _depth--;
            return value;
        }

        // term := unary (('*' | '/') unary)*
        private double Term()
        {
            var value = Unary();
            while (!_failed)
            {
                if (Accept('*')) value *= Unary();
                else if (Accept('/')) value /= Unary();
                else break;
            }

            return value;
        }

        // unary := sign* power
        private double Unary()
        {
            var negative = Signs();
            var value = Power();
            return negative ? -value : value;
        }

        // power := primary ('^' sign* primary)*   (left associative, as the original: 2^3^2 = 64)
        private double Power()
        {
            var value = Primary();
            while (!_failed && Accept('^'))
            {
                var negative = Signs();
                var exponent = Primary();
                value = Math.Pow(value, negative ? -exponent : exponent);
            }

            return value;
        }

        // Consumes a run of '+'/'-' and tells whether it negates
        private bool Signs()
        {
            var negative = false;
            while (true)
            {
                if (Accept('-')) negative = !negative;
                else if (!Accept('+')) return negative;
            }
        }

        // primary := number | '(' expression ')' | identifier | identifier '(' args ')'
        private double Primary()
        {
            SkipSpaces();
            if (_pos >= _s.Length) return Fail();

            var c = _s[_pos];
            if (char.IsAsciiDigit(c) || c == '.') return Number();

            if (Accept('('))
            {
                var value = Expression();
                return Accept(')') ? value : Fail();
            }

            if (!char.IsAsciiLetter(c)) return Fail();

            var start = _pos;
            while (_pos < _s.Length && (char.IsAsciiLetterOrDigit(_s[_pos]) || _s[_pos] == '_')) _pos++;
            var name = _s[start.._pos];

            return Accept('(') ? Function(name) : Variable(name);
        }

        private double Number()
        {
            var start = _pos;
            while (_pos < _s.Length && (char.IsAsciiDigit(_s[_pos]) || _s[_pos] == '.')) _pos++;
            return double.TryParse(_s[start.._pos], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture,
                out var value)
                ? value
                : Fail();
        }

        private double Function(ReadOnlySpan<char> name)
        {
            var a = Expression();
            switch (name)
            {
                case "floor": return Close(Math.Floor(a));
                case "sqrt": return Close(Math.Sqrt(a));
                case "abs": return Close(Math.Abs(a));
            }

            if (!Accept(',')) return Fail();
            var b = Expression();
            return name switch
            {
                "min" => Close(Math.Min(a, b)),
                "max" => Close(Math.Max(a, b)),
                "mod" => Close(a % b),
                "number" or "irand" => Close(RandomBetween(a, b)),
                _ => Fail()
            };
        }

        private double Variable(ReadOnlySpan<char> name) => name switch
        {
            "k" => _vars.K,
            "lv" => _vars.Lv,
            "iq" => _vars.Iq,
            "str" => _vars.Str,
            "dex" => _vars.Dex,
            "con" => _vars.Con,
            "atk" => _vars.Atk,
            "mwep" or "mtk" => _vars.Mwep,
            "wep" => _vars.Wep,
            "ek" => _vars.Ek,
            "ar" => _vars.Ar,
            "def" => _vars.Def,
            "odef" => _vars.Odef,
            "maxhp" => _vars.MaxHp,
            "maxsp" => _vars.MaxSp,
            "maxv" => _vars.MaxV,
            "v" => _vars.V,
            "chain" => _vars.Chain,
            "horse_level" => _vars.HorseLevel,
            _ => Fail()
        };

        private double RandomBetween(double a, double b)
        {
            // Next takes an exclusive upper bound, so max + 1 must still fit in an int
            if (!(a >= int.MinValue && a < int.MaxValue && b >= int.MinValue && b < int.MaxValue)) return Fail();
            var min = (int)Math.Min(a, b);
            var max = (int)Math.Max(a, b);
            return _random.Next(min, max + 1);
        }

        private double Close(double value) => Accept(')') ? value : Fail();

        private bool Accept(char c)
        {
            SkipSpaces();
            if (_pos >= _s.Length || _s[_pos] != c) return false;
            _pos++;
            return true;
        }

        private void SkipSpaces()
        {
            while (_pos < _s.Length && char.IsWhiteSpace(_s[_pos])) _pos++;
        }

        private double Fail()
        {
            _failed = true;
            _pos = _s.Length;
            return 0;
        }
    }
}
