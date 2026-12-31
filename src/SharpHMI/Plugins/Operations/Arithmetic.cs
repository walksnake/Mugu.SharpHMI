using System.Globalization;

namespace Mugu.SharpHMI.Operations;

/// <summary>统一使用十进制计算，最终按点位类型再次检查范围。</summary>
public abstract class Arithmetic(string id, int arity, Func<decimal[], decimal> calculate) : IPointFunction
{
    public string Id => id;
    public int Arity => arity;

    /// <summary>参数个数也在插件边界校验，避免直接调用出现越界。</summary>
    public object Evaluate(IReadOnlyList<object> arguments)
    {
        ArgumentOutOfRangeException.ThrowIfNotEqual(arguments.Count, Arity);
        return calculate(arguments.Select(v => Convert.ToDecimal(v, CultureInfo.InvariantCulture)).ToArray());
    }
}

/// <summary>两数相加。</summary>
public sealed class Add() : Arithmetic("Add", 2, v => v[0] + v[1]);
/// <summary>有方向的差值。</summary>
public sealed class Subtract() : Arithmetic("Subtract", 2, v => v[0] - v[1]);
/// <summary>工程值放大。</summary>
public sealed class Multiply() : Arithmetic("Multiply", 2, v => v[0] * v[1]);
/// <summary>除零抛给质量处理层。</summary>
public sealed class Divide() : Arithmetic("Divide", 2, v => v[0] / v[1]);
/// <summary>两个来源的最小值。</summary>
public sealed class Min() : Arithmetic("Min", 2, v => Math.Min(v[0], v[1]));
/// <summary>两个来源的最大值。</summary>
public sealed class Max() : Arithmetic("Max", 2, v => Math.Max(v[0], v[1]));
/// <summary>显式限幅，默认写入路径不会自动截断。</summary>
public sealed class Clamp() : Arithmetic("Clamp", 3, v => Math.Clamp(v[0], v[1], v[2]));

/// <summary>直接赋值。</summary>
public sealed class Write : IPointOperation
{
    public string Id => "Write";
    /// <summary>不改变工程量。</summary>
    public object CreateCandidate(object input) => input;
}

/// <summary>置位操作不依赖读取的旧值。</summary>
public sealed class Set : IPointOperation
{
    public string Id => "Set";
    /// <summary>固定置位候选值。</summary>
    public object CreateCandidate(object input) => true;
}

/// <summary>复位操作不依赖读取的旧值。</summary>
public sealed class Reset : IPointOperation
{
    public string Id => "Reset";
    /// <summary>固定复位候选值。</summary>
    public object CreateCandidate(object input) => false;
}
