using System.Globalization;
using System.Runtime.CompilerServices;
using QuantumCore.API.Core.Models;

#pragma warning disable CA5394 // the DI's Random: SecureRandom (crypto) in production, a fixed one in tests (S1-81)

namespace QuantumCore.Game.Skills;

/// <summary>
/// A skill formula parsed once into postfix code, so a hit evaluates numbers and never text (no parsing, no
/// allocation). The grammar is the one of <see cref="SkillFormula"/>; the two must give the same values.
/// </summary>
public sealed class CompiledFormula
{
    private enum Op : byte
    {
        Number, K, Lv, Iq, Str, Dex, Con, Atk, Wep, Mwep, Ar, Def, Odef, MaxHp, MaxSp, MaxV, V, Chain, Ek, HorseLevel,
        Add, Sub, Mul, Div, Pow, Neg, Floor, Sqrt, Abs, Min, Max, Mod, Rand
    }

    private readonly struct Code(Op op, double number = 0)
    {
        public readonly Op Op = op;
        public readonly double Number = number;
    }

    private const int MaxStack = 32;

    private readonly Code[] _code;

    private CompiledFormula(Code[] code)
    {
        _code = code;
    }

    /// <summary>The formula of an empty text or "none": 0 and nothing to evaluate</summary>
    public static CompiledFormula Zero { get; } = new([new Code(Op.Number)]);

    /// <summary>Parses <paramref name="formula"/>; null when it does not parse (or nests deeper than it can run)</summary>
    public static CompiledFormula? TryCompile(string? formula)
    {
        var trimmed = (formula ?? "").AsSpan().Trim();
        if (trimmed.IsEmpty || trimmed.Equals("none", StringComparison.OrdinalIgnoreCase)) return Zero;

        var code = new List<Code>();
        var parser = new Compiler(trimmed, code);
        if (!parser.TryParse() || Depth(code) is not { } depth || depth > MaxStack) return null;
        return new CompiledFormula([.. code]);
    }

    /// <summary>Stack the code needs, or null if it underflows (a bug of the compiler, not of the text)</summary>
    private static int? Depth(List<Code> code)
    {
        int depth = 0, max = 0;
        foreach (var c in code)
        {
            depth += c.Op switch
            {
                Op.Neg or Op.Floor or Op.Sqrt or Op.Abs => 0,
                >= Op.Add => -1,
                _ => 1
            };
            if (depth < 1) return null;
            max = Math.Max(max, depth);
        }

        return depth == 1 ? max : null;
    }

    /// <summary>
    /// The value with these variables. False for a result that is not finite, or a random bound that does not fit an
    /// integer: the same cases where <see cref="SkillFormula.TryEvaluate"/> fails.
    /// </summary>
    public bool TryEvaluate(in SkillFormulaVariables v, Random random, out double result)
    {
        ArgumentNullException.ThrowIfNull(random);
        Span<double> stack = stackalloc double[MaxStack];
        var top = 0;
        foreach (var c in _code)
        {
            switch (c.Op)
            {
                case Op.Number: stack[top++] = c.Number; break;
                case Op.K: stack[top++] = v.K; break;
                case Op.Lv: stack[top++] = v.Lv; break;
                case Op.Iq: stack[top++] = v.Iq; break;
                case Op.Str: stack[top++] = v.Str; break;
                case Op.Dex: stack[top++] = v.Dex; break;
                case Op.Con: stack[top++] = v.Con; break;
                case Op.Atk: stack[top++] = v.Atk; break;
                case Op.Wep: stack[top++] = v.Wep; break;
                case Op.Mwep: stack[top++] = v.Mwep; break;
                case Op.Ar: stack[top++] = v.Ar; break;
                case Op.Def: stack[top++] = v.Def; break;
                case Op.Odef: stack[top++] = v.Odef; break;
                case Op.MaxHp: stack[top++] = v.MaxHp; break;
                case Op.MaxSp: stack[top++] = v.MaxSp; break;
                case Op.MaxV: stack[top++] = v.MaxV; break;
                case Op.V: stack[top++] = v.V; break;
                case Op.Chain: stack[top++] = v.Chain; break;
                case Op.Ek: stack[top++] = v.Ek; break;
                case Op.HorseLevel: stack[top++] = v.HorseLevel; break;
                case Op.Add: top--; stack[top - 1] += stack[top]; break;
                case Op.Sub: top--; stack[top - 1] -= stack[top]; break;
                case Op.Mul: top--; stack[top - 1] *= stack[top]; break;
                case Op.Div: top--; stack[top - 1] /= stack[top]; break;
                case Op.Pow: top--; stack[top - 1] = Math.Pow(stack[top - 1], stack[top]); break;
                case Op.Neg: stack[top - 1] = -stack[top - 1]; break;
                case Op.Floor: stack[top - 1] = Math.Floor(stack[top - 1]); break;
                case Op.Sqrt: stack[top - 1] = Math.Sqrt(stack[top - 1]); break;
                case Op.Abs: stack[top - 1] = Math.Abs(stack[top - 1]); break;
                case Op.Min: top--; stack[top - 1] = Math.Min(stack[top - 1], stack[top]); break;
                case Op.Max: top--; stack[top - 1] = Math.Max(stack[top - 1], stack[top]); break;
                case Op.Mod: top--; stack[top - 1] %= stack[top]; break;
                case Op.Rand:
                    top--;
                    double a = stack[top - 1], b = stack[top];
                    // Next takes an exclusive upper bound, so max + 1 must still fit in an int
                    if (!(a >= int.MinValue && a < int.MaxValue && b >= int.MinValue && b < int.MaxValue))
                    {
                        result = 0;
                        return false;
                    }

                    stack[top - 1] = random.Next((int)Math.Min(a, b), (int)Math.Max(a, b) + 1);
                    break;
            }
        }

        result = stack[0];
        return double.IsFinite(result);
    }

    /// <summary>The value truncated to an integer, as the original's skill formulas; 0 when it cannot be evaluated</summary>
    public int Evaluate(in SkillFormulaVariables v, Random random) =>
        TryEvaluate(v, random, out var value) ? (int)value : 0;

    private ref struct Compiler
    {
        private readonly ReadOnlySpan<char> _s;
        private readonly List<Code> _code;
        private const int MaxDepth = 64;
        private int _pos;
        private int _depth;
        private bool _failed;

        public Compiler(ReadOnlySpan<char> s, List<Code> code)
        {
            _s = s;
            _code = code;
        }

        public bool TryParse()
        {
            Expression();
            SkipSpaces();
            return !_failed && _pos == _s.Length;
        }

        private void Emit(Op op, double number = 0) => _code.Add(new Code(op, number));

        private void Expression()
        {
            if (++_depth > MaxDepth)
            {
                Fail();
                return;
            }

            Term();
            while (!_failed)
            {
                if (Accept('+')) { Term(); Emit(Op.Add); }
                else if (Accept('-')) { Term(); Emit(Op.Sub); }
                else break;
            }

            _depth--;
        }

        private void Term()
        {
            Unary();
            while (!_failed)
            {
                if (Accept('*')) { Unary(); Emit(Op.Mul); }
                else if (Accept('/')) { Unary(); Emit(Op.Div); }
                else break;
            }
        }

        private void Unary()
        {
            var negative = Signs();
            Power();
            if (negative) Emit(Op.Neg);
        }

        private void Power()
        {
            Primary();
            while (!_failed && Accept('^'))
            {
                var negative = Signs();
                Primary();
                if (negative) Emit(Op.Neg);
                Emit(Op.Pow);
            }
        }

        private bool Signs()
        {
            var negative = false;
            while (true)
            {
                if (Accept('-')) negative = !negative;
                else if (!Accept('+')) return negative;
            }
        }

        private void Primary()
        {
            SkipSpaces();
            if (_pos >= _s.Length)
            {
                Fail();
                return;
            }

            var c = _s[_pos];
            if (char.IsAsciiDigit(c) || c == '.')
            {
                Number();
                return;
            }

            if (Accept('('))
            {
                Expression();
                if (!Accept(')')) Fail();
                return;
            }

            if (!char.IsAsciiLetter(c))
            {
                Fail();
                return;
            }

            var start = _pos;
            while (_pos < _s.Length && (char.IsAsciiLetterOrDigit(_s[_pos]) || _s[_pos] == '_')) _pos++;
            var name = _s[start.._pos];

            if (Accept('(')) Function(name);
            else Variable(name);
        }

        private void Number()
        {
            var start = _pos;
            while (_pos < _s.Length && (char.IsAsciiDigit(_s[_pos]) || _s[_pos] == '.')) _pos++;
            if (double.TryParse(_s[start.._pos], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture,
                    out var value))
            {
                Emit(Op.Number, value);
            }
            else
            {
                Fail();
            }
        }

        private void Function(ReadOnlySpan<char> name)
        {
            Expression();
            switch (name)
            {
                case "floor": Close(Op.Floor); return;
                case "sqrt": Close(Op.Sqrt); return;
                case "abs": Close(Op.Abs); return;
            }

            if (!Accept(','))
            {
                Fail();
                return;
            }

            Expression();
            switch (name)
            {
                case "min": Close(Op.Min); break;
                case "max": Close(Op.Max); break;
                case "mod": Close(Op.Mod); break;
                case "number" or "irand": Close(Op.Rand); break;
                default: Fail(); break;
            }
        }

        private void Variable(ReadOnlySpan<char> name)
        {
            Op? op = name switch
            {
                "k" => Op.K,
                "lv" => Op.Lv,
                "iq" => Op.Iq,
                "str" => Op.Str,
                "dex" => Op.Dex,
                "con" => Op.Con,
                "atk" => Op.Atk,
                "wep" => Op.Wep,
                "mwep" or "mtk" => Op.Mwep,
                "ar" => Op.Ar,
                "def" => Op.Def,
                "odef" => Op.Odef,
                "maxhp" => Op.MaxHp,
                "maxsp" => Op.MaxSp,
                "maxv" => Op.MaxV,
                "v" => Op.V,
                "chain" => Op.Chain,
                "ek" => Op.Ek,
                "horse_level" => Op.HorseLevel,
                _ => null
            };
            if (op is { } known) Emit(known);
            else Fail();
        }

        private void Close(Op op)
        {
            if (Accept(')')) Emit(op);
            else Fail();
        }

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

        private void Fail()
        {
            _failed = true;
            _pos = _s.Length;
        }
    }
}

/// <summary>
/// The formulas of a skill that the hits use, each parsed once (the first time the skill is used): a hit evaluates
/// numbers, never the table's text. A formula that does not parse is null, and its skill does no damage.
/// </summary>
public sealed class SkillProgram
{
    private static readonly ConditionalWeakTable<SkillData, SkillProgram> Programs = new();

    private SkillProgram(SkillData data)
    {
        Point = CompiledFormula.TryCompile(data.PointPoly);
        Master = CompiledFormula.TryCompile(string.IsNullOrWhiteSpace(data.MasterBonusPoly) ? data.PointPoly : data.MasterBonusPoly);
        Point2 = CompiledFormula.TryCompile(data.PointPoly2);
        Duration2 = CompiledFormula.TryCompile(data.DurationPoly2);
        SplashAdjust = CompiledFormula.TryCompile(data.SplashAroundDamageAdjustPoly);
    }

    /// <summary>The damage (or whatever the skill does to its point), as the table's PointPoly</summary>
    public CompiledFormula? Point { get; }

    /// <summary>The same from grand master up (MasterBonusPoly; the PointPoly when the table has none)</summary>
    public CompiledFormula? Master { get; }

    /// <summary>The chance or amount of the side effect (stun, slow, poison, fire, absorb, penetrate...)</summary>
    public CompiledFormula? Point2 { get; }

    /// <summary>The duration of the side effect</summary>
    public CompiledFormula? Duration2 { get; }

    /// <summary>What the victims around the main target take, as a multiplier</summary>
    public CompiledFormula? SplashAdjust { get; }

    public static SkillProgram For(SkillData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        return Programs.GetValue(data, static d => new SkillProgram(d));
    }
}
