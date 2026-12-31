using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using Mugu.SharpHMI.Wpf;
using Keyboard = Mugu.SharpHMI.Wpf.Keyboard;
using static ElementsTests.Program;

namespace ElementsTests;

/// <summary>以真实 WPF 编辑器、草稿和提供者故障验证键盘生命周期。</summary>
internal static class InputCases
{
    /// <summary>公开属性使 WPF 可以使用真实绑定路径。</summary>
    private sealed class Draft
    {
        public string Text { get; set; } = "80.0";
    }

    /// <summary>注入异常验证系统键盘故障回退。</summary>
    private sealed class Failing : IKeyboardProvider
    {
        /// <summary>模拟输入提供者不可用。</summary>
        public bool TryShow(FrameworkElement editor) => throw new InvalidOperationException("替身不可用");
    }

    private static SoftKeyboard Active => KeyboardCoordinator.Current!.KeyboardView!;

    /// <summary>通过实际键帽而非直调完成逻辑验证输入。</summary>
    private static void Hit(string key)
    {
        var buttons = Active.Keys.Children.OfType<Panel>().SelectMany(p => p.Children.OfType<Button>())
            .Concat(Active.Candidates.Children.OfType<Button>()).Append(Active.Done).Append(Active.Dismiss);
        var target = buttons.First(b => Equals(b.Content, key));
        target.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    /// <summary>任何时刻只有一个键盘，取消不回填，显式绑定在完成时仍存在。</summary>
    [Case]
    private static void Show_ExplicitBinding_PreservesDraftAndSelection()
    {
        using var scope = new TouchInput().Attach();
        var draft = new Draft();
        var field = Mount(new TextBox { MaxLength = 5 });
        field.SetBinding(TextBox.TextProperty, new Binding(nameof(Draft.Text))
        {
            Source = draft, Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.Explicit
        });
        Keyboard.SetLayout(field, KeyboardLayout.Decimal);
        field.Select(1, 3);
        Check(Keyboard.Show(field));
        var first = Active;
        Check(Keyboard.Show(field) && ReferenceEquals(first, Active));
        Hit("5"); Hit("."); Hit("5");
        Check(field.Text == "80.0" && draft.Text == "80.0");
        Hit("取消");
        Check(field.Text == draft.Text);
        field.Select(1, 3);
        Check(Keyboard.Show(field));
        Hit("5"); Hit("."); Hit("5");
        Render(Host, "数字键盘");
        Hit("完成");
        Check(draft.Text == "85.5" && BindingOperations.IsDataBound(field, TextBox.TextProperty));
    }

    /// <summary>预览中已有的小数点不能被切换后的语言当成千分位。</summary>
    [Case]
    private static void Complete_CultureChanges_KeepsDecimalValue()
    {
        using var scope = new TouchInput().Attach();
        var field = Mount(new TextBox { Text = "80.0" });
        Keyboard.SetLayout(field, KeyboardLayout.Decimal);
        Check(Keyboard.Show(field));
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
        Hit("完成");
        Check(field.Text == "80,0");
    }

    /// <summary>非法整数保持在编辑状态，并且最大长度限制对键盘生效。</summary>
    [Case]
    private static void Complete_InvalidInteger_OnlyAcceptsValidDraft()
    {
        using var scope = new TouchInput().Attach();
        var field = Mount(new TextBox { MaxLength = 2, Text = "1" });
        Keyboard.SetLayout(field, KeyboardLayout.Integer);
        Check(Keyboard.Show(field));
        Hit("清空"); Hit("±"); Hit("完成");
        Check(field.Text == "1" && Active.Notice.Text.Length > 0);
        Hit("7"); Hit("8"); Hit("完成");
        Check(field.Text == "-7");
    }

    /// <summary>无实体键盘也可选择拼音词组，多音字可经不同音节找到。</summary>
    [Case]
    private static void Compose_OfflinePinyin_RequiresSelection()
    {
        using var scope = new TouchInput().Attach();
        var field = Mount(new TextBox());
        Check(Keyboard.Show(field));
        Hit("ABC"); Hit("中文");
        foreach (var key in "peifang") Hit(key.ToString());
        Hit("完成");
        Check(field.Text.Length == 0 && Active.Notice.Text.Length > 0);
        Render(Host, "中文候选");
        Hit("配方"); Hit("完成");
        Check(field.Text == "配方");
        var provider = new PinyinCandidates();
        Check(provider.Lookup("xing").Contains("行") && provider.Lookup("hang").Contains("行"));
    }

    /// <summary>安全草稿只显示掩码，取消后原值不变。</summary>
    [Case]
    private static void Show_Password_OnlyMasksAndNeverPredicts()
    {
        using var scope = new TouchInput().Attach();
        var field = Mount(new PasswordBox { Password = "123" });
        Check(Keyboard.Show(field));
        Check(Active.Selection.Text == "●●●");
        Hit("a"); Hit("b");
        Check(Active.LeftPart.Text == "●●");
        Hit("取消");
        Check(field.Password == "123");
        Check(Keyboard.Show(field));
        Hit("x"); Hit("完成");
        Check(field.Password == "x");
    }

    /// <summary>只替换选中范围，不降级未修改的粗体文本。</summary>
    [Case]
    private static void Complete_RichText_KeepsUnaffectedRun()
    {
        using var scope = new TouchInput().Attach();
        var subject = new Run("原值");
        var fixedPart = new Run("段落") { FontWeight = FontWeights.Bold };
        var paragraph = new Paragraph(fixedPart);
        paragraph.Inlines.Add(subject);
        var rich = Mount(new RichTextBox(new FlowDocument(paragraph)));
        rich.Selection.Select(subject.ContentStart, subject.ContentEnd);
        Keyboard.SetLayout(rich, KeyboardLayout.Text);
        Check(Keyboard.Show(rich));
        Hit("b"); Hit("完成");
        Check(fixedPart.Text == "段落" && fixedPart.FontWeight == FontWeights.Bold);
        Check(new TextRange(paragraph.ContentStart, paragraph.ContentEnd).Text == "段落b");
    }

    /// <summary>输入焦点和只读框不会主动弹出键盘。</summary>
    [Case]
    private static void Show_ReadOnlyOrDisabled_RejectsInput()
    {
        using var scope = new TouchInput().Attach();
        var field = Mount(new TextBox { IsReadOnly = true });
        Check(!Keyboard.Show(field));
        field.IsReadOnly = false;
        field.IsEnabled = false;
        Check(!Keyboard.Show(field));
        field.IsEnabled = true;
        Keyboard.SetLayout(field, KeyboardLayout.None);
        Check(!Keyboard.Show(field));
    }

    /// <summary>模板字段只在可编辑时接管。</summary>
    [Case]
    private static void Show_TemplateParts_ResolvesEditablePart()
    {
        using var scope = new TouchInput().Attach();
        var combo = Mount(new ComboBox());
        Keyboard.SetLayout(combo, KeyboardLayout.Text);
        Check(!Keyboard.Show(combo));
        combo.IsEditable = true;
        Flush();
        Check(Keyboard.Show(combo));
        Hit("a"); Hit("完成");
        Check(combo.Text == "a");
        var date = Mount(new DatePicker());
        Check(Keyboard.Show(date));
        Hit("取消");
    }

    /// <summary>行变化或页面回收立即释放会话。</summary>
    [Case]
    private static void Open_FieldRecycled_CancelsDraft()
    {
        using var scope = new TouchInput().Attach();
        var field = Mount(new TextBox { Text = "A", DataContext = new Draft() });
        Check(Keyboard.Show(field));
        Hit("ABC"); Hit("a");
        field.DataContext = new Draft();
        Check(Active is null && field.Text == "A");
        Check(Keyboard.Show(field));
        Mount(new TextBox());
        Check(Active is null);
    }

    /// <summary>系统提供者故障自动切回内置输入。</summary>
    [Case]
    private static void Open_SystemFailure_StillProvidesKeyboard()
    {
        using var scope = new TouchInput { Provider = KeyboardProvider.System, SystemProvider = new Failing() }.Attach();
        var field = Mount(new TextBox());
        Check(KeyboardCoordinator.Current!.Open(field, false) && Active != null);
    }

    /// <summary>真实窗口生命周期，管理器监听 WPF 输入事件而非焦点变化。</summary>
    [Case]
    private static void Attach_MouseUp_OpensOneKeyboard()
    {
        using var scope = new TouchInput().Attach();
        var field = Mount(new TextBox());
        Check(Active is null);
        var mouse = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
            { RoutedEvent = Mouse.PreviewMouseUpEvent, Source = field };
        InputManager.Current.ProcessInput(mouse);
        Flush();
        Check(Active is not null);
    }

    /// <summary>通过表格真实生成的编辑框验证草稿只落在选中行。</summary>
    [Case]
    private static void Show_GridEditing_ChangesCurrentRowOnly()
    {
        using var scope = new TouchInput().Attach();
        var rows = new[] { new Draft(), new Draft() };
        var grid = Mount(new DataGrid { ItemsSource = rows });
        grid.CurrentCell = new DataGridCellInfo(rows[0], grid.Columns[0]);
        Check(grid.BeginEdit());
        Flush();
        var editor = (TextBox)grid.Columns[0].GetCellContent(rows[0]);
        editor.SelectAll();
        Check(Keyboard.Show(editor));
        Hit("3"); Hit("完成");
        Check(grid.CommitEdit());
        Check(rows[0].Text == "3" && rows[1].Text == "80.0");
    }
}
