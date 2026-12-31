using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Threading;

namespace Mugu.SharpHMI.Wpf;

/// <summary>每个 Dispatcher 只有一个活动会话。使用输入管理器覆盖动态窗口和弹窗。</summary>
internal sealed class KeyboardCoordinator : IDisposable
{
    [ThreadStatic] private static KeyboardCoordinator? current;
    private readonly InputManager manager;
    private readonly TouchInput input;
    private AdornerLayer? layer;
    private KeyboardLayer? adorner;
    private Popup? popup;
    private EditSession? session;
    internal InlineNumberPad? Inline { get; private set; }

    /// <summary>点位编辑和普通输入不能同时占用触屏。</summary>
    internal bool BeginInline(InlineNumberPad pad)
    {
        if (Inline != null) return false;
        Close();
        Inline = pad;
        return true;
    }

    /// <summary>迟到的关闭通知不能清除其他输入会话。</summary>
    internal void EndInline(InlineNumberPad pad)
    {
        if (Inline == pad) Inline = null;
    }
    private Window? owner;
    private Point? press;

    internal static KeyboardCoordinator? Current => current;
    internal SoftKeyboard? KeyboardView => adorner?.View ?? (popup?.Child as Viewbox)?.Child as SoftKeyboard;

    /// <summary>在启动线程注册，禁止两个全局策略重复响应同一次输入。</summary>
    internal static IDisposable Attach(TouchInput options, InputManager manager)
    {
        if (current != null) throw new InvalidOperationException("此线程已注册软键盘");
        return current = new(options, manager);
    }

    /// <summary>关闭自动模式时仍支持 Keyboard.Show 的手动入口。</summary>
    private KeyboardCoordinator(TouchInput options, InputManager inputManager)
    {
        input = options;
        manager = inputManager;
        if (input.AutoAttach) manager.PostProcessInput += Inspect;
    }

    /// <summary>只接受实际点按。首次窗口焦点、切页和数据刷新不影响键盘。</summary>
    private void Inspect(object sender, ProcessInputEventArgs args)
    {
        var e = args.StagingItem.Input;
        if (e is KeyEventArgs key && key.RoutedEvent == System.Windows.Input.Keyboard.PreviewKeyDownEvent
            && key.Key == Key.Escape && session is not null)
        {
            key.Handled = true;
            Close();
            return;
        }
        if (Inline != null || session is not null || e.OriginalSource is not DependencyObject target) return;
        if (!IsTap(e)) return;
        manager.Dispatcher.BeginInvoke(DispatcherPriority.Input, () => Locate(target));
    }

    /// <summary>滚动列表或拖动手势结束时不弹出输入面板。</summary>
    private bool IsTap(InputEventArgs inputEvent)
    {
        if (inputEvent is MouseButtonEventArgs mouse && mouse.ChangedButton != MouseButton.Left) return false;
        var routed = inputEvent.RoutedEvent;
        bool starting = routed == Mouse.PreviewMouseDownEvent || routed == UIElement.PreviewTouchDownEvent;
        if (!starting && routed != Mouse.PreviewMouseUpEvent && routed != UIElement.PreviewTouchUpEvent) return false;
        var position = inputEvent is TouchEventArgs touch ? touch.GetTouchPoint(null).Position : Mouse.GetPosition(null);
        if (starting) { press = position; return false; }
        return press is null || (press.Value - position).Length < 12;
    }

    /// <summary>等原生控件完成选区变化后再读取，触摸转鼠标的重复事件由单会话规则合并。</summary>
    private void Locate(DependencyObject target)
    {
        if (current != this || Inline != null || session is not null) return;
        for (var node = target; node != null; node = EditorAdapters.Parent(node))
        {
            if (node is not FrameworkElement field) continue;
            if (field is SoftKeyboard or Button or DatePicker or ComboBox) return;
            if (field is DataGridCell { Column: DataGridTextColumn, IsReadOnly: false } cell)
            {
                BeginCell(cell);
                return;
            }
            if (Open(field, false) || field is TextBox or PasswordBox or RichTextBox) return;
        }
    }

    /// <summary>原生表格第一次点按即进入编辑，禁止误触未选中的行。</summary>
    private void BeginCell(DataGridCell cell)
    {
        if (FindRow(cell) is not { } row) return;
        var grid = ItemsControl.ItemsControlFromItemContainer(row) as DataGrid;
        if (grid is null || !cell.IsKeyboardFocusWithin || (!cell.IsEditing && !grid.BeginEdit())) return;
        if (cell.Content is TextBox field) Open(field, false);
    }

    /// <summary>宿主可能在模板中加入额外面板，不能依赖固定父节点层数。</summary>
    private static DataGridRow? FindRow(DependencyObject current)
    {
        for (var node = current; node is not null; node = EditorAdapters.Parent(node))
            if (node is DataGridRow row) return row;
        return null;
    }

    /// <summary>系统提供者拒绝或不可用时回退到内置触屏输入。</summary>
    internal bool Open(FrameworkElement field, bool manual)
    {
        field = EditorAdapters.Resolve(field);
        if (Inline != null) return false;
        if (session?.Editor == field) return true;
        try
        {
            var draft = EditorAdapters.Open(field, input);
            if (draft == null) return false;
            Close();
            if (!manual && input.Provider != KeyboardProvider.BuiltIn && TrySystem(field)) return true;
            return Show(field, draft);
        }
        catch (Exception ex)
        {
            Trace.TraceError("无法启用输入适配器 {0}", ex.GetType().Name);
            Close();
            return false;
        }
    }

    /// <summary>提供者故障不应中断宿主 UI 事件循环。</summary>
    private bool TrySystem(FrameworkElement field)
    {
        try { return input.SystemProvider?.TryShow(field) == true; }
        catch (Exception ex)
        {
            Trace.TraceError("系统输入提供者不可用 {0}", ex.GetType().Name);
            return false;
        }
    }

    /// <summary>根装饰层以当前字段为锚点，页面不因键盘打开而滚动。</summary>
    private bool Show(FrameworkElement field, EditorDraft draft)
    {
        var layout = Keyboard.GetLayout(field);
        if (layout == KeyboardLayout.Default) layout = input.DefaultLayout;
        if (layout == KeyboardLayout.None) return false;
        owner = Window.GetWindow(field);
        var root = owner?.Content as UIElement ?? field;
        session = new(field, draft, layout);
        layer = AdornerLayer.GetAdornerLayer(root);
        var view = new SoftKeyboard(session, input.Candidates, Close);
        if (layer is null || PresentationSource.FromVisual(root) != PresentationSource.FromVisual(field))
            ShowPopup(field, view);
        else
        {
            adorner = new(root, field, view, Close);
            layer.Add(adorner);
        }
        field.Unloaded += End;
        field.IsVisibleChanged += Invalidate;
        field.DataContextChanged += Invalidate;
        if (owner != null) owner.Deactivated += End;
        return true;
    }

    /// <summary>无装饰层的自定义模板与独立 Popup 使用局部浮窗，避免键盘被原弹窗盖住。</summary>
    private void ShowPopup(FrameworkElement field, SoftKeyboard view)
    {
        layer = null;
        var area = SystemParameters.WorkArea;
        popup = new Popup
        {
            AllowsTransparency = true, PlacementTarget = field, StaysOpen = false, Placement = PlacementMode.Custom,
            CustomPopupPlacementCallback = KeyboardLayer.PopupPositions,
            Child = new Viewbox
            {
                Child = view, StretchDirection = StretchDirection.DownOnly, MaxWidth = area.Width, MaxHeight = area.Height
            }
        };
        popup.Closed += End;
        popup.IsOpen = true;
    }

    /// <summary>跨窗口或切页时放弃未完成草稿。</summary>
    private void End(object? sender, EventArgs args) => Close();

    /// <summary>虚拟化回收行时防止内容串到下一行。</summary>
    private void Invalidate(object sender, DependencyPropertyChangedEventArgs args) => Close();

    /// <summary>释放所有回调，避免服务持有已经关闭的窗口。</summary>
    internal void Close()
    {
        Inline?.Cancel();
        if (session == null) return;
        session.Editor.Unloaded -= End;
        session.Editor.IsVisibleChanged -= Invalidate;
        session.Editor.DataContextChanged -= Invalidate;
        if (owner != null) owner.Deactivated -= End;
        if (adorner != null)
        {
            adorner.Detach();
            layer?.Remove(adorner);
        }
        if (popup != null)
        {
            popup.Closed -= End;
            popup.IsOpen = false;
            popup = null;
        }
        session.Dispose();
        session = null;
        owner = null;
        adorner = null;
        layer = null;
    }

    /// <summary>随应用停止捕获输入，支持子测试中的宿主重新注册。</summary>
    public void Dispose()
    {
        manager.PostProcessInput -= Inspect;
        Close();
        if (current == this) current = null;
    }
}
