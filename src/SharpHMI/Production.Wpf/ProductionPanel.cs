using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;

[assembly: XmlnsDefinition("urn:mugu:sharphmi", "Mugu.SharpHMI.Production.Wpf")]

namespace Mugu.SharpHMI.Production.Wpf;

/// <summary>各页面共享应用会话，视图只在可见期间刷新，未暴露任意持久化命令。</summary>
public abstract class ProductionPanel : UserControl
{
    public bool FollowLanguage { get; set; }

    /// <summary>仅在宿主明确选择时跟随语言，保留独立面板的本地设置。</summary>
    private void SyncLanguage() => English = Mugu.SharpHMI.Wpf.HmiResources.Current.English;
    public static readonly DependencyProperty SessionProperty = DependencyProperty.Register(
        nameof(Session), typeof(ProductionSession), typeof(ProductionPanel), new PropertyMetadata(null, Changed));
    public static readonly DependencyProperty EnglishProperty = DependencyProperty.Register(
        nameof(English), typeof(bool), typeof(ProductionPanel), new PropertyMetadata(false, Changed));

    public ProductionSession Session
    {
        get => (ProductionSession)GetValue(SessionProperty);
        set => SetValue(SessionProperty, value);
    }
    public bool English
    {
        get => (bool)GetValue(EnglishProperty);
        set => SetValue(EnglishProperty, value);
    }

    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private User? user;
    private ProductionSession? source;
    private bool renderedEnglish;
    protected TextBlock Status { get; private set; } = new();
    protected static readonly Brush Teal = new SolidColorBrush(Color.FromRgb(8, 127, 121));
    protected static readonly Brush Ink = new SolidColorBrush(Color.FromRgb(24, 51, 73));
    protected static readonly Brush Muted = new SolidColorBrush(Color.FromRgb(81, 109, 126));
    protected static readonly Brush Alert = new SolidColorBrush(Color.FromRgb(181, 63, 27));

    /// <summary>通过库内资源隔离宿主样式，卸载时移除定时器引用。</summary>
    protected ProductionPanel()
    {
        Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/Mugu.SharpHMI.Production.Wpf;component/Theme.xaml", UriKind.Relative)
        });
        Foreground = Ink;
        FontSize = 15;
        Loaded += (_, _) =>
        {
            if (FollowLanguage)
            {
                Mugu.SharpHMI.Wpf.HmiResources.Current.LanguageChanged += SyncLanguage;
                SyncLanguage();
            }
            Run(() => Draw(false));
            timer.Start();
        };
        Unloaded += (_, _) =>
        {
            if (FollowLanguage) Mugu.SharpHMI.Wpf.HmiResources.Current.LanguageChanged -= SyncLanguage;
            timer.Stop();
        };
        timer.Tick += (_, _) =>
        {
            if (!IsVisible || Session == null) return;
            Run(() => Draw(true));
        };
    }

    /// <summary>语言和会话变更立即生效。</summary>
    private static void Changed(DependencyObject target, DependencyPropertyChangedEventArgs args)
    {
        var panel = (ProductionPanel)target;
        if (panel.IsLoaded) panel.Run(() => panel.Draw(false));
    }

    /// <summary>账户变更后清空旧页面，避免展示前一账户的记录。</summary>
    private void Draw(bool tick)
    {
        if (Session == null)
        {
            Content = null;
            source = null;
            return;
        }
        bool reset = source != Session || user != Session.CurrentUser;
        if (reset || renderedEnglish != English)
        {
            user = Session.CurrentUser;
            source = Session;
            renderedEnglish = English;
            Content = null;
            Status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 4) };
            Content = Build(reset);
        }
        Refresh(tick);
    }

    /// <summary>首次加载和身份变化时由子页面重建所需视图。</summary>
    protected abstract UIElement Build(bool reset);

    /// <summary>默认只显示已构造的静态内容。</summary>
    protected virtual void Refresh(bool tick) { }

    /// <summary>内置界面标签随宿主语言切换。</summary>
    protected string T(string zh, string en) => English ? en : zh;

    /// <summary>同一入口将业务拒绝和系统错误展示给操作员。</summary>
    protected void Run(Action operation)
    {
        try { operation(); }
        catch (Exception ex) { Report(ex); }
    }

    /// <summary>业务校验拒绝直接反馈，意外错误另交宿主诊断。</summary>
    private void Report(Exception ex)
    {
        if (ex is not (ProductionException or UnauthorizedAccessException)) Session?.ReportError(ex);
        Inform(ex.Message, true);
    }

    /// <summary>保持提示可读，错误提示额外使用高对比颜色。</summary>
    protected void Inform(string message, bool failed = false)
    {
        Status.Foreground = failed ? Alert : Teal;
        Status.Text = message;
        if (Content == null) Content = Label(message, 16, Alert);
    }

    /// <summary>标题和正文直接使用原生文本控件。</summary>
    protected static TextBlock Label(string text, int size = 15, Brush? color = null) => new()
    {
        Text = text, FontSize = size, Foreground = color ?? Ink, VerticalAlignment = VerticalAlignment.Center,
        FontWeight = size >= 19 ? FontWeights.SemiBold : FontWeights.Normal, Margin = new Thickness(0, 5, 10, 5)
    };

    /// <summary>工具栏过宽时自动换行。</summary>
    protected static WrapPanel Row(params UIElement[] items)
    {
        var pane = new WrapPanel();
        foreach (var item in items) pane.Children.Add(item);
        return pane;
    }

    /// <summary>每次触摸只执行一个动作，失败时保留当前选中对象。</summary>
    protected Button ActionButton(string text, Action operation, bool primary = false)
    {
        var button = new Button { Content = text };
        if (primary)
        {
            button.Background = Teal;
            button.Foreground = Brushes.White;
        }
        button.Click += (_, _) => Run(operation);
        return button;
    }

    /// <summary>避免异步命令重复执行，异常在当前页面可见。</summary>
    protected Button AsyncButton(string text, Func<Task> operation, bool primary = false)
    {
        var button = ActionButton(text, () => { }, primary);
        button.Click += async (_, _) =>
        {
            button.IsEnabled = false;
            try { await operation(); }
            catch (Exception ex) { Report(ex); }
            finally { button.IsEnabled = true; }
        };
        return button;
    }

    /// <summary>用原生表格提供触摸滚动和只读选择。</summary>
    protected static DataGrid Table() => new()
    {
        IsReadOnly = true, AutoGenerateColumns = false, CanUserAddRows = false,
        CanUserSortColumns = false, SelectionMode = DataGridSelectionMode.Single
    };

    /// <summary>表头变化时才重建列，以免自动刷新导致焦点丢失。</summary>
    protected static void Rows(DataGrid table, string headers, IEnumerable<string[]> rows)
    {
        if (!Equals(table.Tag, headers))
        {
            table.Columns.Clear();
            foreach (var title in headers.Split('|'))
            {
                var index = table.Columns.Count;
                table.Columns.Add(new DataGridTextColumn
                {
                    Header = title, Binding = new Binding($"[{index}]"), MinWidth = 105,
                    Width = new DataGridLength(1, DataGridLengthUnitType.Star)
                });
            }
            table.Tag = headers;
        }
        table.ItemsSource = rows.ToArray();
    }

    /// <summary>末尾表格独占剩余高度，上下操作始终可见。</summary>
    protected UIElement Page(string heading, DataGrid table, params UIElement[] toolbar)
    {
        var page = new DockPanel();
        var form = new StackPanel();
        form.Children.Add(Label(heading, 19));
        foreach (var item in toolbar) form.Children.Add(item);
        var top = new ScrollViewer { Content = form, PanningMode = PanningMode.VerticalOnly,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var bottom = new ScrollViewer { Content = Status, MaxHeight = 86, PanningMode = PanningMode.VerticalOnly,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        page.SizeChanged += (_, _) => top.MaxHeight = Math.Max(90, page.ActualHeight - 160);
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        page.Children.Add(top);
        page.Children.Add(bottom);
        page.Children.Add(table);
        return new Border { Background = Brushes.White, Padding = new Thickness(18, 10, 18, 8),
            BorderBrush = new SolidColorBrush(Color.FromRgb(215, 229, 234)), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10), Child = page };
    }
}
