using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using ZXing;

namespace Mugu.SharpHMI.Wpf;

/// <summary>仅开放有对应校验和渲染规则的三种码制。</summary>
public enum CodeFormat { Qr, Code128, Ean13 }

/// <summary>编码插件提供包含静区的二维模块矩阵，与 WPF 绘制分离。</summary>
public interface ICodeEncoder
{
    /// <summary>返回按行、列访问的矩阵。条码返回一行。</summary>
    bool[,] Encode(CodeFormat format, string text);
}

/// <summary>调用标准编码库，内容非法或长度过大时显式拒绝。</summary>
public sealed class ZxingEncoder : ICodeEncoder
{
    /// <summary>禁止条码隐式丢弃不可打印字符，EAN-13 明确要求携带校验位。</summary>
    public bool[,] Encode(CodeFormat format, string text)
    {
        ArgumentException.ThrowIfNullOrEmpty(text);
        var code = format switch
        {
            CodeFormat.Qr when text.Length <= 2953 => BarcodeFormat.QR_CODE,
            CodeFormat.Code128 when text.Length <= 80 && text.All(c => c is >= ' ' and <= '~') => BarcodeFormat.CODE_128,
            CodeFormat.Ean13 when ValidChecksum(text) => BarcodeFormat.EAN_13,
            _ => throw new ArgumentException("当前码制不支持此内容或校验位不正确", nameof(text))
        };
        var hints = new Dictionary<EncodeHintType, object>
        {
            [EncodeHintType.MARGIN] = code == BarcodeFormat.QR_CODE ? 4 : 24,
            [EncodeHintType.CHARACTER_SET] = "UTF-8"
        };
        var matrix = new MultiFormatWriter().encode(text, code, 0, 0, hints);
        var modules = new bool[matrix.Height, matrix.Width];
        for (int y = 0; y < matrix.Height; y++)
            for (int x = 0; x < matrix.Width; x++) modules[y, x] = matrix[x, y];
        return modules;
    }

    /// <summary>对 EAN-13 的奇偶位加权和作模十校验。</summary>
    private static bool ValidChecksum(string text) => text.Length == 13 && text.All(char.IsAsciiDigit)
        && text.Select((digit, index) => (digit - '0') * (index % 2 == 0 ? 1 : 3)).Sum() % 10 == 0;
}

/// <summary>根据当前显示器 DPI 以整数物理像素绘制，面积不够时直接报告。</summary>
public sealed class CodeImage : FrameworkElement
{
    public static readonly DependencyProperty TextProperty = Drawing.Option<string, CodeImage>(nameof(Text), "");
    public static readonly DependencyProperty FormatProperty = Drawing.Option<CodeFormat, CodeImage>(nameof(Format), CodeFormat.Qr);
    public static readonly DependencyProperty ShowTextProperty = Drawing.Option<bool, CodeImage>(nameof(ShowText), true);
    public static readonly DependencyProperty EncoderProperty = Drawing.Option<ICodeEncoder?, CodeImage>(nameof(Encoder), new ZxingEncoder());
    public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public CodeFormat Format { get => (CodeFormat)GetValue(FormatProperty); set => SetValue(FormatProperty, value); }
    public bool ShowText { get => (bool)GetValue(ShowTextProperty); set => SetValue(ShowTextProperty, value); }
    public ICodeEncoder? Encoder { get => (ICodeEncoder?)GetValue(EncoderProperty); set => SetValue(EncoderProperty, value); }
    public string? Error { get; private set; }
    private (ICodeEncoder? Encoder, string? Text, CodeFormat Format) previous;
    private bool[,]? matrix;

    /// <summary>去除黑白模块边界的灰边。</summary>
    public CodeImage() => RenderOptions.SetEdgeMode(this, EdgeMode.Aliased);

    /// <summary>条码预留更宽的静区和人可读文本。</summary>
    protected override Size MeasureOverride(Size availableSize) =>
        new(Math.Min(availableSize.Width, Format == CodeFormat.Qr ? 164 : 276),
            Math.Min(availableSize.Height, Format == CodeFormat.Qr ? 164 : 108));

    /// <summary>异常时清除上一次矩阵，绝不继续显示旧码。</summary>
    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.White, null, new Rect(RenderSize));
        if (Encoder == null) Error = Drawing.Local("缺少编码器", "Encoder unavailable");
        else if (string.IsNullOrEmpty(Text)) Error = Drawing.Local("无编码内容", "No data");
        else
        {
            try { Error = Draw(dc); }
            catch (Exception ex)
            {
                Trace.TraceError("码图生成失败 {0}", ex.GetType().Name);
                matrix = null;
                Error = Drawing.Local("内容或码制无效", "Invalid barcode");
            }
        }
        if (Error != null) dc.Label(this, new(ActualWidth / 2, ActualHeight / 2), Error, 14, Drawing.Red, ActualWidth);
    }

    /// <summary>编码结果只随内容、插件或码制变化，调整大小复用模块矩阵。</summary>
    private string? Draw(DrawingContext dc)
    {
        if (matrix == null || previous != (Encoder, Text, Format))
        {
            matrix = Encoder!.Encode(Format, Text);
            previous = (Encoder, Text, Format);
        }
        var dpi = VisualTreeHelper.GetDpi(this);
        bool qr = Format == CodeFormat.Qr;
        double width = ActualWidth * dpi.DpiScaleX;
        double height = (ActualHeight - (!qr && ShowText ? 24 : 0)) * dpi.DpiScaleY;
        int rows = matrix.GetLength(0), columns = matrix.GetLength(1);
        if (rows < 1 || columns < 1 || (qr ? rows != columns : rows != 1))
            throw new InvalidOperationException("编码器返回错误的矩阵尺寸");
        double scale = Math.Floor(Math.Min(width / columns, height / rows));
        if (scale < 1 || (!qr && height < 24)) return Drawing.Local("显示区域不足", "Area too small");
        var origin = new Point(Math.Floor((width - columns * scale) / 2), qr ? Math.Floor((height - rows * scale) / 2) : 0);
        dc.PushTransform(new ScaleTransform(1 / dpi.DpiScaleX, 1 / dpi.DpiScaleY));
        DrawRuns(dc, matrix, origin, scale, qr ? scale : Math.Floor(height));
        dc.Pop();
        if (!qr && ShowText) dc.Label(this, new(ActualWidth / 2, ActualHeight - 12), Text, 13, Drawing.Ink, ActualWidth);
        return null;
    }

    /// <summary>相邻深色模块合并为一条，减少绘图命令。</summary>
    private static void DrawRuns(DrawingContext dc, bool[,] data, Point origin, double width, double height)
    {
        for (int y = 0; y < data.GetLength(0); y++)
        {
            for (int x = 0; x < data.GetLength(1); x++)
            {
                if (!data[y, x]) continue;
                int first = x;
                while (x + 1 < data.GetLength(1) && data[y, x + 1]) x++;
                dc.DrawRectangle(Brushes.Black, null, new Rect(origin.X + first * width,
                    origin.Y + y * height, (x + 1 - first) * width, height));
            }
        }
    }
}
