using System.Globalization;
using System.Numerics;

namespace CuiGuang.Core;

/// <summary>A reusable two-input expression stored in the graph. Names never become shader identifiers.</summary>
public sealed record SurfaceFunction(string Name, string Expression);

// Only this grammar can produce shader source. Both back ends consume the same bounded postfix program.
internal sealed class SurfaceFormula
{
    const int MaxOps = 64;
    readonly record struct Term(string Code, int Arity = 0, float Number = 0);
    readonly Term[] terms;
    public int Count => terms.Length;
    public bool Dynamic => terms.Any(t => t.Code is "time" or "view" or "world" or "normal" or "depth");
    public bool UsesUV => terms.Any(t => t.Code == "uv");

    public SurfaceFormula(string source)
    {
        if (string.IsNullOrWhiteSpace(source) || source.Length > 512)
            throw new InvalidDataException("表达式应为 1 到 512 个字符。");
        int cursor = 0;
        var output = new List<Term>();

        InvalidDataException Fail(string reason) => new($"表达式第 {cursor + 1} 列 · {reason}");
        void Skip() { while (cursor < source.Length && char.IsWhiteSpace(source[cursor])) cursor++; }
        bool Take(char token)
        {
            Skip();
            if (cursor == source.Length || source[cursor] != token) return false;
            cursor++;
            return true;
        }
        void Add(Term term)
        {
            if (output.Count >= MaxOps) throw Fail($"表达式最多 {MaxOps} 项。");
            output.Add(term);
        }
        void Parse(int depth, int priority = 0)
        {
            if (depth > 16) throw Fail("括号或函数嵌套不能超过 16 层。");
            if (Take('-')) { Parse(depth + 1, 3); Add(new("neg", 1)); }
            else if (Take('+')) Parse(depth + 1, 3);
            else if (Take('('))
            {
                Parse(depth + 1);
                if (!Take(')')) throw Fail("需要右括号。");
            }
            else
            {
                int start = cursor;
                if (cursor == source.Length) throw Fail("需要数字、变量或函数。");
                if (char.IsAsciiDigit(source[cursor]) || source[cursor] == '.')
                {
                    while (cursor < source.Length && (char.IsAsciiDigit(source[cursor]) || source[cursor] == '.')) cursor++;
                    if (!float.TryParse(source.AsSpan(start, cursor - start), NumberStyles.AllowDecimalPoint,
                        CultureInfo.InvariantCulture, out float value) || value > 65504) throw Fail("数值无效或过大。");
                    Add(new("number", Number: value));
                }
                else
                {
                    while (cursor < source.Length && char.IsAsciiLetterOrDigit(source[cursor])) cursor++;
                    var code = source[start..cursor].ToLowerInvariant();
                    int arity = code switch
                    {
                        "a" or "b" or "uv" or "normal" or "world" or "view" or "time" or "pi" or "depth" => 0,
                        "sin" or "cos" or "abs" or "frac" or "floor" or "ceil" or "saturate" or "sqrt" or "normalize" or "length" => 1,
                        "min" or "max" or "dot" or "cross" or "pow" or "step" => 2,
                        "lerp" or "clamp" or "smoothstep" or "float3" => 3,
                        _ => throw Fail("未知变量或函数。")
                    };
                    if (arity > 0)
                    {
                        if (!Take('(')) throw Fail("函数名后需要左括号。");
                        for (int i = 0; i < arity; ++i)
                        {
                            if (i > 0 && !Take(',')) throw Fail($"{code} 需要 {arity} 个参数。");
                            Parse(depth + 1);
                        }
                        if (!Take(')')) throw Fail("参数个数有误或缺少右括号。");
                    }
                    Add(new(code, arity));
                }
            }
            if (Take('.'))
            {
                if (cursor >= source.Length) throw Fail("需要分量名。");
                Add(new(source[cursor++] switch
                {
                    'r' or 'x' => "x", 'g' or 'y' => "y", 'b' or 'z' => "z", _ => throw Fail("可用分量为 xyz 或 rgb。")
                }, 1));
            }
            while (true)
            {
                Skip();
                int next = cursor >= source.Length ? 0 : source[cursor] switch { '+' or '-' => 1, '*' or '/' => 2, _ => 0 };
                if (next <= priority) return;
                char op = source[cursor++];
                Parse(depth + 1, next);
                Add(new(op.ToString(), 2));
            }
        }
        Parse(0);
        Skip();
        if (cursor != source.Length) throw Fail("不支持的标记，仅允许单个数学表达式。");
        terms = output.ToArray();
    }

    internal static Vector3 SafeDiv(Vector3 x, Vector3 y) => new(
        y.X == 0 ? 0 : x.X / y.X, y.Y == 0 ? 0 : x.Y / y.Y, y.Z == 0 ? 0 : x.Z / y.Z);
    internal static Vector3 Normalize(Vector3 v) => v.LengthSquared() > 1e-12f ? Vector3.Normalize(v) : Vector3.Zero;
    internal static Vector3 Smooth(Vector3 lo, Vector3 hi, Vector3 v)
    {
        Vector3 x = Vector3.Clamp(SafeDiv(v - lo, hi - lo), Vector3.Zero, Vector3.One);
        return x * x * (new Vector3(3) - 2 * x);
    }
    internal static Vector3 Step(Vector3 a, Vector3 b) =>
        new(b.X >= a.X ? 1 : 0, b.Y >= a.Y ? 1 : 0, b.Z >= a.Z ? 1 : 0);
    internal static Vector3 Floor(Vector3 v) => new(MathF.Floor(v.X), MathF.Floor(v.Y), MathF.Floor(v.Z));
    internal static Vector3 Sin(Vector3 v) => new(MathF.Sin(v.X), MathF.Sin(v.Y), MathF.Sin(v.Z));
    internal static Vector3 Cos(Vector3 v) => new(MathF.Cos(v.X), MathF.Cos(v.Y), MathF.Cos(v.Z));
    static float Pow(float x, float y) => MathF.Pow(Math.Max(MathF.Abs(x), .000001f), Math.Clamp(y, -8, 8));

    public Vector3 Evaluate(Vector3 a, Vector3 b, in SurfaceContext context)
    {
        Span<Vector3> stack = stackalloc Vector3[MaxOps];
        int count = 0;
        foreach (var t in terms)
        {
            count -= t.Arity;
            Vector3 x = t.Arity > 0 ? stack[count] : default, y = t.Arity > 1 ? stack[count + 1] : default,
                z = t.Arity > 2 ? stack[count + 2] : default;
            Vector3 value = t.Code switch
            {
                "number" => new(t.Number), "a" => a, "b" => b, "uv" => new(context.UV, 0),
                "world" => context.World, "normal" => context.Normal, "view" => context.View,
                "time" => new(context.Time), "pi" => new(MathF.PI), "depth" => new(context.DepthFade),
                "neg" => -x, "+" => x + y, "-" => x - y, "*" => x * y, "/" => SafeDiv(x, y),
                "x" => new(x.X), "y" => new(x.Y), "z" => new(x.Z),
                "sin" => Sin(x), "cos" => Cos(x), "abs" => Vector3.Abs(x), "frac" => x - Floor(x),
                "floor" => Floor(x), "ceil" => -Floor(-x), "saturate" => Vector3.Clamp(x, Vector3.Zero, Vector3.One),
                "sqrt" => Vector3.SquareRoot(Vector3.Max(x, Vector3.Zero)), "normalize" => Normalize(x),
                "length" => new(x.Length()), "min" => Vector3.Min(x, y), "max" => Vector3.Max(x, y),
                "dot" => new(Vector3.Dot(x, y)), "cross" => Vector3.Cross(x, y),
                "pow" => new(Pow(x.X, y.X), Pow(x.Y, y.Y), Pow(x.Z, y.Z)), "step" => Step(x, y),
                "lerp" => x + (y - x) * z, "clamp" => Vector3.Min(Vector3.Max(x, y), z),
                "smoothstep" => Smooth(x, y, z), "float3" => new(x.X, y.X, z.X),
                _ => throw new InvalidOperationException()
            };
            stack[count++] = Vector3.Clamp(value, new(-65504), new(65504));
        }
        return stack[0];
    }

    internal static string Literal(float value) => value.ToString("R", CultureInfo.InvariantCulture) +
        (value == MathF.Truncate(value) && Math.Abs(value) < 1e8f ? ".0" : "");

    public string Shader(string a, string b)
    {
        var stack = new string[MaxOps];
        int count = 0;
        foreach (var term in terms)
        {
            count -= term.Arity;
            var x = term.Arity > 0 ? stack[count] : "";
            var y = term.Arity > 1 ? stack[count + 1] : "";
            var z = term.Arity > 2 ? stack[count + 2] : "";
            string value = term.Code switch
            {
                "number" => $"({Literal(term.Number)}).xxx", "pi" => "(3.14159265).xxx",
                "a" => a, "b" => b, "uv" => "float3(uv,0)", "time" => "time.xxx",
                "world" => "world", "view" => "viewDir", "normal" => "normalWS", "depth" => "CgDepthFade().xxx",
                "x" or "y" or "z" => $"({x}).{new string(term.Code[0], 3)}",
                "neg" => $"(-({x}))", "+" or "-" or "*" => $"({x}{term.Code}{y})", "/" => $"cgQuot({x},{y})",
                "normalize" => $"cgUnit({x})", "length" => $"length({x}).xxx", "dot" => $"dot({x},{y}).xxx",
                "sqrt" => $"sqrt(max(0.0,{x}))", "pow" => $"pow(max(abs({x}),0.000001),clamp({y},-8.0,8.0))",
                "smoothstep" => $"cgSmooth({x},{y},{z})",
                "float3" => $"float3(({x}).x,({y}).x,({z}).x)",
                _ => term.Arity switch
                {
                    1 => $"{term.Code}({x})", 2 => $"{term.Code}({x},{y})", _ => $"{term.Code}({x},{y},{z})"
                }
            };
            stack[count++] = term.Arity > 0 ? $"clamp({value},-65504.0,65504.0)" : value;
        }
        return stack[0];
    }
}

public readonly record struct SurfaceContext(Vector2 UV, Vector3 World, Vector3 Normal, Vector3 View,
    float Time = 0, float DepthFade = 1, SurfaceParticle? Particle = null);

public readonly record struct SurfaceParticle(float Age, Vector3 Color, Vector3 Velocity, float Random,
    float Size, Vector3 Data, float Distance, float Depth);
