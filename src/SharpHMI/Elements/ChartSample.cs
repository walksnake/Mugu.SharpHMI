namespace Mugu.SharpHMI.Wpf;

/// <summary>时间模式 X 表示 Unix 毫秒。XY 模式 X 为同次采样的工程值。</summary>
public readonly record struct ChartSample(double X, double Y, bool IsGood = true)
{
    internal bool Usable => IsGood && double.IsFinite(X) && double.IsFinite(Y);
}

/// <summary>按时间或者工程量绘制坐标，不能通过排序重建配对关系。</summary>
public enum ChartMode { Time, XY }

/// <summary>只对时间趋势降采样，各像素桶保留首、尾、极大和极小样本。</summary>
internal static class SampleReduction
{
    /// <summary>遇到无效数据立即结束当前桶，防止缺口被填平。</summary>
    internal static IEnumerable<ChartSample> Reduce(ChartSample[] source, double unitsPerPixel)
    {
        if (source.Length == 0 || unitsPerPixel <= 0) return source;
        var result = new List<ChartSample>();
        int start = 0;
        while (start < source.Length)
        {
            if (!source[start].Usable)
            {
                result.Add(source[start++]);
                continue;
            }
            start = Bucket(source, result, start, unitsPerPixel);
        }
        return result;
    }

    /// <summary>极值的位置按照原序输出，保留窄峰方向。</summary>
    private static int Bucket(ChartSample[] data, List<ChartSample> result, int start, double step)
    {
        var end = start + 1;
        var low = start;
        var high = start;
        while (end < data.Length && data[end].Usable && data[end].X - data[start].X < step)
        {
            if (data[end].Y < data[low].Y) low = end;
            if (data[end].Y > data[high].Y) high = end;
            end++;
        }
        result.Add(data[start]);
        var first = Math.Min(low, high);
        var second = Math.Max(low, high);
        if (first > start && first < end - 1) result.Add(data[first]);
        if (second != first && second > start && second < end - 1) result.Add(data[second]);
        if (end > start + 1) result.Add(data[end - 1]);
        return end;
    }
}
