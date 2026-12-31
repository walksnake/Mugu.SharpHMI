using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Mugu.SharpHMI.Wpf;

/// <summary>在宿主画布内编辑原字段，无需第二个窗口或设备依赖。</summary>
public partial class InlineNumberPad : UserControl
{
    private static readonly ConditionalWeakTable<Window, InlineNumberPad> Pads = new();
    private EditSession? _draft;
    private Func<string, Task>? _submit;
    private Action? _restore;
    private Action<string>? _report;
    private bool _submitting;
    private Window? _owner;
    public static readonly DependencyProperty AccentProperty = DependencyProperty.Register(nameof(Accent),
        typeof(Brush), typeof(InlineNumberPad), new PropertyMetadata(Brushes.DarkBlue));
    public Brush Accent { get => (Brush)GetValue(AccentProperty); set => SetValue(AccentProperty, value); }
    public FrameworkElement? Editor => _draft?.Editor;

    /// <summary>宿主可指定页面专用的平移变换，使底行编辑框与键盘一起留在可视区。</summary>
    public TranslateTransform? PageOffset { get; set; }

    /// <summary>按窗口定位承载层，避免不同窗口之间串用编辑框。</summary>
    public InlineNumberPad()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            _owner = Window.GetWindow(this);
            if (_owner == null) return;
            Pads.Add(_owner, this);
            _owner.Deactivated += Leave;
        };
        Unloaded += (_, _) =>
        {
            Cancel();
            if (_owner == null) return;
            _owner.Deactivated -= Leave;
            Pads.Remove(_owner);
            _owner = null;
        };
    }

    /// <summary>未配置画布时由调用方给出提示，不回退系统弹窗。</summary>
    public static InlineNumberPad? Find(FrameworkElement field) =>
        Window.GetWindow(field) is { } owner && Pads.TryGetValue(owner, out var pad) ? pad : null;

    /// <summary>只有显式委托能提交文本，失焦、卸载和切页只恢复显示。</summary>
    public bool Open(TextBox field, Func<string, Task> submit, Action restore, Action<string> report)
    {
        if (_draft != null || !field.IsVisible || !field.IsEnabled || KeyboardCoordinator.Current?.BeginInline(this) != true)
            return false;
        _draft = new(field, new("", 0, 0, value => field.Text = value), KeyboardLayout.Decimal);
        (_submit, _restore, _report) = (submit, restore, report);
        Input.Clear();
        Input.Foreground = Brushes.Black;
        field.IsEnabledChanged += Invalidate;
        field.IsVisibleChanged += Invalidate;
        field.DataContextChanged += Invalidate;
        field.Unloaded += Leave;
        field.LayoutUpdated += Position;
        Visibility = Visibility.Visible;
        Position(this, EventArgs.Empty);
        if (_draft == null) return false;
        Focus();
        return true;
    }

    /// <summary>使用共同祖先的逻辑单位，靠底时上移，靠右时避让。</summary>
    private void Position(object? sender, EventArgs args)
    {
        if (Editor is not { } field || !field.IsVisible || !field.IsLoaded) return;
        if (ActualWidth <= 0 || ActualHeight <= 0) return;
        if (field.FindCommonVisualAncestor(this) == null) { Cancel(); return; }
        var rect = field.TransformToVisual(this).TransformBounds(new Rect(field.RenderSize));
        const double gap = 10;
        Pad.Child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = Pad.Child.DesiredSize;
        if (PageOffset != null) rect = LiftBottomRow(rect, size, PageOffset, gap);
        double below = ActualHeight - rect.Bottom - gap;
        bool down = PageOffset != null || below >= size.Height * .56 || below >= rect.Top - gap;
        double scale = Math.Min(1, Math.Min(ActualWidth / size.Width, (down ? below : rect.Top - gap) / size.Height));
        if (scale <= 0) { _report?.Invoke("键盘空间不足"); Cancel(); return; }
        Pad.Width = size.Width * scale;
        Pad.Height = size.Height * scale;
        Canvas.SetLeft(Pad, Math.Clamp(rect.Left, 0, Math.Max(0, ActualWidth - Pad.Width)));
        Canvas.SetTop(Pad, down ? rect.Bottom + gap : rect.Top - Pad.Height - gap);
    }

    /// <summary>优先保留原位，只有下方不足以显示可触摸键帽时才做最小平移。</summary>
    private Rect LiftBottomRow(Rect rect, Size size, TranslateTransform offset, double gap)
    {
        rect.Offset(0, -offset.Y);
        // 沿用原位布局的 56% 阈值。确需平移时给底行键帽留出更大的触摸区域。
        double minimum = size.Height * Math.Min(.65, ActualWidth / size.Width);
        double available = ActualHeight - rect.Bottom - gap;
        double shift = available >= size.Height * .56 ? 0 : Math.Min(0, Math.Max(-rect.Top, available - minimum));
        if (Math.Abs(shift - offset.Y) > .01) offset.Y = shift;
        rect.Offset(0, offset.Y);
        return rect;
    }

    /// <summary>触摸和鼠标均由按钮 Click 汇聚，避免同时处理按下与抬起。</summary>
    private void PressKey(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is Button { Content: string key }) Apply(key);
    }

    /// <summary>手持键盘的回车和数字键与软键盘使用同一校验链路。</summary>
    private void KeyPressed(object sender, KeyEventArgs e)
    {
        var key = e.Key switch
        {
            >= Key.D0 and <= Key.D9 => (e.Key - Key.D0).ToString(),
            >= Key.NumPad0 and <= Key.NumPad9 => (e.Key - Key.NumPad0).ToString(),
            Key.Decimal or Key.OemPeriod => ".",
            Key.OemMinus or Key.Subtract or Key.Add or Key.OemPlus => "-/+",
            Key.Back => "Del", Key.Delete => "C", Key.Enter => "Enter", Key.Escape => "关闭键盘",
            _ => ""
        };
        e.Handled = true;
        if (key.Length > 0 && !e.IsRepeat) Apply(key);
    }

    /// <summary>普通输入和原位输入共用草稿，数字区保留空退格关闭和正负切换。</summary>
    private void Apply(string key)
    {
        if (_draft is not { } draft || _submitting) return;
        if (key == "Enter") { Submit(draft); return; }
        var text = draft.Preview;
        if (key == "关闭键盘" || key == "Del" && text.Length == 0) { Cancel(); return; }
        var point = draft.Culture.NumberFormat.NumberDecimalSeparator;
        draft.Select(0, text.Length);
        draft.Replace(key switch
        {
            "Del" => text[..^1],
            "C" => "",
            "-/+" => text.StartsWith('-') ? text[1..] : "-" + text,
            "." when text.Contains(point) => text,
            "." => text + (text is "" or "-" ? "0" : "") + point,
            _ => text + key
        });
        Input.Foreground = Brushes.Black;
        Input.Text = draft.Preview;
        ((TextBox)draft.Editor).Text = Input.Text;
        Input.ScrollToEnd();
    }

    /// <summary>仅 Enter 异步提交，迟到结果不得影响新草稿。</summary>
    private async void Submit(EditSession draft)
    {
        _submitting = true;
        try
        {
            await _submit!(draft.Preview);
            if (_draft == draft) Cancel();
        }
        catch (Exception ex)
        {
            if (_draft != draft) return;
            _report?.Invoke(ex.Message);
            Input.Foreground = Brushes.Red;
        }
        finally { if (_draft == draft) _submitting = false; }
    }

    /// <summary>只消耗键盘外的首次触摸，避免连带发出设备动作。</summary>
    private void Outside(object? sender, InputEventArgs e)
    {
        if (e.OriginalSource != Layer) return;
        e.Handled = true;
        Cancel();
    }

    /// <summary>输入期间切换硬件焦点视作放弃编辑。</summary>
    private void LostFocusWithin(object sender, KeyboardFocusChangedEventArgs e) => Cancel();

    /// <summary>联动条件失效、页面隐藏都立即结束本次会话。</summary>
    private void Invalidate(object sender, DependencyPropertyChangedEventArgs e) => Cancel();

    /// <summary>切换子页时解除原字段引用。</summary>
    private void Leave(object? sender, EventArgs e) => Cancel();

    /// <summary>解除字段引用再恢复最新值，允许回调中立即打开下一个字段。</summary>
    public void Cancel()
    {
        if (_draft is not { } draft) return;
        _draft = null;
        _submitting = false;
        draft.Editor.IsEnabledChanged -= Invalidate;
        draft.Editor.IsVisibleChanged -= Invalidate;
        draft.Editor.DataContextChanged -= Invalidate;
        draft.Editor.Unloaded -= Leave;
        draft.Editor.LayoutUpdated -= Position;
        if (PageOffset != null) PageOffset.Y = 0;
        draft.Dispose();
        KeyboardCoordinator.Current?.EndInline(this);
        Visibility = Visibility.Collapsed;
        Input.Clear();
        var restore = _restore;
        (_restore, _submit, _report) = (null, null, null);
        restore?.Invoke();
    }
}
