using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace Mugu.SharpHMI.Wpf;

/// <summary>键盘仅产生草稿。确认业务动作始终由宿主和命令服务负责。</summary>
public sealed partial class SoftKeyboard : UserControl
{
    private readonly EditSession session;
    private readonly Action close;
    private readonly ICandidateProvider? provider;
    private bool shift;
    private bool symbols;
    private bool chinese;
    private string spelling = "";
    private int candidatePage;
    private const int PageSize = 7;

    /// <summary>布局和候选语言只由本次编辑决定，避免切换页面时共享敏感状态。</summary>
    internal SoftKeyboard(EditSession editor, ICandidateProvider? candidates, Action cancel)
    {
        session = editor;
        provider = candidates;
        close = cancel;
        InitializeComponent();
        Keyboard.SetLayout(this, KeyboardLayout.None);
        ModeTitle.Text = session.IsPassword ? Local("密码", "Password") : Local("编辑草稿", "Edit draft");
        Dismiss.Content = Local("取消", "Cancel");
        Done.Content = Local("完成", "Done");
        DrawKeys();
        Refresh();
    }

    /// <summary>根据打开时的界面语言选择标签。</summary>
    private string Local(string zh, string en) => session.English ? en : zh;

    /// <summary>单行预览把换行显示为符号，长输入跟随光标滚动。</summary>
    private void Refresh()
    {
        var value = session.Preview.Replace('\r', ' ').Replace('\n', '↵');
        LeftPart.Text = value[..session.Start];
        Selection.Text = value.Substring(session.Start, session.Length);
        RightPart.Text = value[(session.Start + session.Length)..];
        Dispatcher.BeginInvoke(() => Scroller.ScrollToHorizontalOffset(
            Math.Max(0, LeftPart.ActualWidth + 16 - Scroller.ViewportWidth)));
    }

    /// <summary>不同输入布局仅切换键帽，保留选区和在途草稿。</summary>
    private void DrawKeys()
    {
        Width = session.Numeric ? Math.Clamp(session.Editor.ActualWidth, 368, 440) : 832;
        Keys.Children.Clear();
        if (session.Numeric)
        {
            DrawNumeric();
            return;
        }
        Letters("1234567890");
        Letters(symbols ? "!@#$%^&*()" : "qwertyuiop");
        Letters(symbols ? "_+-=/\\|<>?" : "asdfghjkl");
        var row = Row();
        Key(row, "⇧", () => { shift = !shift; DrawKeys(); }, true);
        Letters(symbols ? ".,:;'\"~" : "zxcvbnm", row);
        Key(row, "⌫", Delete, true);
        Functions();
    }

    /// <summary>数字键使用文化小数点，整数布局不显示小数键。</summary>
    private void DrawNumeric()
    {
        foreach (var digits in new[] { "789", "456", "123" })
        {
            var row = Row();
            Letters(digits, row);
            if (digits == "789") Key(row, "⌫", Delete, true);
            if (digits == "456") Key(row, Local("全选", "All"), SelectAll, true);
            if (digits == "123") Key(row, Local("清空", "Clear"), Clear, true);
        }
        var last = Row();
        var point = session.Culture.NumberFormat.NumberDecimalSeparator;
        if (session.CanSwitch) Key(last, "ABC", SwitchLayout, true);
        Key(last, "±", Sign);
        Key(last, "0", () => Insert("0"));
        if (session.Layout == KeyboardLayout.Decimal) Key(last, point, () => Insert(point));
        Key(last, "←", () => Move(false), true);
        Key(last, "→", () => Move(true), true);
    }

    /// <summary>密码模式不生成拼音候选。</summary>
    private void Functions()
    {
        var row = Row();
        if (session.CanSwitch) Key(row, "123", SwitchLayout, true);
        Key(row, symbols ? "ABC" : "#+=", () => { symbols = !symbols; DrawKeys(); }, true);
        if (!session.IsPassword && provider is not null) Key(row, chinese ? "EN" : "中文", ToggleChinese, true);
        Key(row, Local("全选", "All"), SelectAll, true);
        Key(row, Local("清空", "Clear"), Clear, true);
        Key(row, Local("空格", "Space"), () => Insert(" "));
        if (session.Multiline) Key(row, "↵", () => Insert(Environment.NewLine), true);
        Key(row, "←", () => Move(false), true);
        Key(row, "→", () => Move(true), true);
    }

    /// <summary>只切换键帽和校验方式，保留未提交的草稿。</summary>
    private void SwitchLayout()
    {
        if (spelling.Length > 0) { NeedCandidate(); return; }
        chinese = symbols = shift = false;
        Panel.Visibility = Visibility.Collapsed;
        Notice.Text = "";
        session.SwitchLayout();
        DrawKeys();
    }

    /// <summary>统一每一行的触控高度，按按键数等宽分配。</summary>
    private UniformGrid Row()
    {
        var grid = new UniformGrid { Rows = 1 };
        Keys.Children.Add(grid);
        return grid;
    }

    /// <summary>让按钮只响应 WPF 提升后的 Click，避免重复处理触摸。</summary>
    private static void Key(Panel row, string label, Action press, bool special = false)
    {
        var key = new Button { Content = label };
        if (special) key.Background = new SolidColorBrush(Color.FromRgb(208, 222, 232));
        key.Click += (_, _) => press();
        row.Children.Add(key);
    }

    /// <summary>只有拼音字母进入候选缓冲，按键定义不缓存用户文本。</summary>
    private void Letters(string letters, Panel? row = null)
    {
        row ??= Row();
        foreach (var letter in letters)
        {
            var key = (shift && !chinese ? char.ToUpperInvariant(letter) : letter).ToString();
            Key(row, key, () => Type(key));
        }
    }

    /// <summary>保留未完成的拼音直到明确选词或取消。</summary>
    internal void Type(string key)
    {
        if (!chinese || !char.IsAsciiLetter(key[0])) { Insert(key); return; }
        if (spelling.Length < 14) Compose(spelling + key);
    }

    /// <summary>防止输入法未组词时误把字母提交到草稿。</summary>
    private void Insert(string key)
    {
        if (spelling.Length != 0) { NeedCandidate(); return; }
        Notice.Text = session.Replace(key) ? "" : Local("超过最大长度", "Too long");
        Refresh();
    }

    /// <summary>正负号固定在数值最前面。</summary>
    private void Sign()
    {
        var minus = session.Culture.NumberFormat.NegativeSign;
        var negative = session.Preview.StartsWith(minus, StringComparison.Ordinal);
        session.Select(0, negative ? minus.Length : 0);
        Insert(negative ? "" : minus);
        session.Select(session.Preview.Length, 0);
        Refresh();
    }

    /// <summary>光标移动一个文本元素。</summary>
    private void Move(bool right) { session.Move(right); Refresh(); }

    /// <summary>只选中内部草稿。</summary>
    private void SelectAll() { session.Select(0, session.Preview.Length); Refresh(); }

    /// <summary>清空保留取消恢复原值的能力。</summary>
    private void Clear() { Compose(""); SelectAll(); Insert(""); }

    /// <summary>拼音编辑过程中退格先修改音节。</summary>
    private void Delete()
    {
        if (spelling.Length > 0) Compose(spelling[..^1]);
        else { session.Backspace(); Refresh(); }
    }

    /// <summary>切换输入模式时显式放弃尚未成词的拼音。</summary>
    internal void ToggleChinese()
    {
        if (session.IsPassword) return;
        chinese = !chinese;
        symbols = false;
        Panel.Visibility = chinese ? Visibility.Visible : Visibility.Collapsed;
        Compose("");
        DrawKeys();
    }

    /// <summary>翻页不能复用上个音节的页码。</summary>
    private void Compose(string letters)
    {
        spelling = letters;
        candidatePage = 0;
        UpdateCandidates();
    }

    /// <summary>候选服务异常时保留英文与其他键盘功能，避免丢失正在编辑的内容。</summary>
    private void UpdateCandidates()
    {
        Candidates.Children.Clear();
        Spelling.Text = spelling;
        Notice.Text = "";
        if (spelling.Length == 0 || provider is null) return;
        try
        {
            var results = provider.Lookup(spelling);
            if (candidatePage > 0) Key(Candidates, "‹", () => { candidatePage--; UpdateCandidates(); }, true);
            foreach (var word in results.Skip(candidatePage * PageSize).Take(PageSize))
                Key(Candidates, word, () => { Compose(""); Insert(word); });
            if (results.Count > (candidatePage + 1) * PageSize)
                Key(Candidates, "›", () => { candidatePage++; UpdateCandidates(); }, true);
        }
        catch (Exception ex)
        {
            Trace.TraceError("拼音提供者异常 {0}", ex.GetType().Name);
            Notice.Text = Local("中文候选不可用", "Candidates unavailable");
        }
    }

    /// <summary>未确认的拼音不能被静默丢弃。</summary>
    private void NeedCandidate() => Notice.Text = Local("请先选字或删除拼音", "Choose a candidate first");

    /// <summary>完成只影响本地数据源，数值错误继续留在编辑状态。</summary>
    private void Complete(object sender, RoutedEventArgs args)
    {
        if (spelling.Length > 0) { NeedCandidate(); return; }
        try
        {
            var error = session.Complete();
            if (error == null) close();
            else Notice.Text = error;
        }
        catch (Exception ex)
        {
            Trace.TraceError("输入回填失败 {0}", ex.GetType().Name);
            Notice.Text = Local("无法回填，请取消后重试", "Cannot apply. Cancel and retry.");
        }
    }

    /// <summary>协调服务持有会话并统一释放。</summary>
    private void Cancel(object sender, RoutedEventArgs args) => close();
}
