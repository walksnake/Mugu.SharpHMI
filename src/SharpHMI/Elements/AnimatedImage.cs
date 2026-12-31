using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace Mugu.SharpHMI.Wpf;

/// <summary>只读取本地 GIF 和应用资源，离开页面即停表释放。</summary>
public sealed class AnimatedImage : FrameworkElement
{
    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(nameof(Source), typeof(Uri),
        typeof(AnimatedImage), new PropertyMetadata(null, (owner, _) => ((AnimatedImage)owner).Reload()));
    public static readonly DependencyProperty IsPlayingProperty = DependencyProperty.Register(nameof(IsPlaying), typeof(bool),
        typeof(AnimatedImage), new PropertyMetadata(true, (owner, _) => ((AnimatedImage)owner).Schedule()));
    public Uri? Source { get => (Uri?)GetValue(SourceProperty); set => SetValue(SourceProperty, value); }
    public bool IsPlaying { get => (bool)GetValue(IsPlayingProperty); set => SetValue(IsPlayingProperty, value); }
    public string? Error { get; private set; }
    public int FrameIndex { get; private set; }
    internal bool Scheduled => timer.IsEnabled;
    private readonly DispatcherTimer timer = new(DispatcherPriority.Background);
    private GifAnimation? animation;
    private int cycles;

    /// <summary>统一处理源更换、隐藏和窗口生命周期。</summary>
    public AnimatedImage()
    {
        timer.Tick += (_, _) => Next();
        Loaded += (_, _) => Reload();
        Unloaded += (_, _) => Release();
        IsVisibleChanged += (_, _) => Schedule();
    }

    /// <summary>防止资源地址变成未获准的外部下载请求。</summary>
    private static Stream Open(Uri uri)
    {
        if (uri.IsAbsoluteUri && uri.IsFile && !uri.IsUnc) return File.OpenRead(uri.LocalPath);
        if (!uri.IsAbsoluteUri || uri.AbsoluteUri.StartsWith("pack://application:,,,/", StringComparison.OrdinalIgnoreCase))
            return Application.GetResourceStream(uri)?.Stream ?? throw new FileNotFoundException("本地动图不存在");
        throw new NotSupportedException("只允许本机文件或应用资源");
    }

    /// <summary>无效资源保留故障提示，避免继续展示其他设备的旧动图。</summary>
    private void Reload()
    {
        Release();
        if (Source is null || !IsLoaded) return;
        try
        {
            using var input = Open(Source);
            animation = GifAnimation.Decode(input);
            Schedule();
        }
        catch (Exception ex)
        {
            Trace.TraceError("动图解码失败 {0}", ex.GetType().Name);
            Error = Drawing.Local("动图不可用", "GIF unavailable");
        }
        InvalidateMeasure();
        InvalidateVisual();
    }

    /// <summary>暂停时不保留活动 Dispatcher 计时任务。</summary>
    private void Schedule()
    {
        timer.Stop();
        if (animation is null || !IsPlaying || !IsLoaded || !IsVisible || animation.Frames.Length < 2) return;
        if (animation.Repetitions > 0 && cycles >= animation.Repetitions) return;
        timer.Interval = animation.Frames[FrameIndex].Duration;
        timer.Start();
    }

    /// <summary>有限循环在末帧停住，下一轮重新加载可再次播放。</summary>
    internal void Next()
    {
        if (animation == null || !Scheduled) return;
        int next = (FrameIndex + 1) % animation.Frames.Length;
        if (next == 0) cycles++;
        if (animation.Repetitions == 0 || cycles < animation.Repetitions) FrameIndex = next;
        Schedule();
        InvalidateVisual();
    }

    /// <summary>卸载时释放所有帧和源状态。</summary>
    private void Release()
    {
        timer.Stop();
        cycles = FrameIndex = 0;
        animation = null;
        Error = null;
        InvalidateVisual();
    }

    /// <summary>按资源原始尺寸提供布局建议。</summary>
    protected override Size MeasureOverride(Size availableSize)
    {
        var image = animation?.Frames[0].Image;
        return new(Math.Min(availableSize.Width, image?.Width ?? 104),
            Math.Min(availableSize.Height, image?.Height ?? 104));
    }

    /// <summary>保持宽高比在控件中居中显示。</summary>
    protected override void OnRender(DrawingContext dc)
    {
        var center = new Point(ActualWidth / 2, ActualHeight / 2);
        if (Error != null) dc.Label(this, center, Error, 13, Drawing.Red, ActualWidth);
        if (animation is null) return;
        var image = animation.Frames[FrameIndex].Image;
        var scale = Math.Min(ActualWidth / image.Width, ActualHeight / image.Height);
        var w = image.Width * scale;
        var h = image.Height * scale;
        dc.DrawImage(image, new(center.X - w / 2, center.Y - h / 2, w, h));
    }
}
