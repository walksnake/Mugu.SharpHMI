using System.Windows;
using System.Windows.Controls;
using Mugu.SharpHMI.Wpf;
using static ElementsTests.Program;

namespace ElementsTests;

/// <summary>独立编辑器、输入提供者和窗口复用的定向用例。</summary>
internal static class AdapterCases
{
    /// <summary>宿主可通过适配器让自定义模板参与输入。</summary>
    private sealed class LabelAdapter : ITextEditorAdapter
    {
        /// <summary>只处理显式的测试类型，不接管其他元素。</summary>
        public EditorDraft? Open(FrameworkElement editor) => editor is Label field
            ? new("abc", 0, 3, value => field.Content = value) : null;
    }

    /// <summary>模拟宿主已经检测到可见的系统键盘。</summary>
    private sealed class SystemProvider : IKeyboardProvider
    {
        /// <summary>成功后不应再开内置面板。</summary>
        public bool TryShow(FrameworkElement editor) => true;
    }

    /// <summary>自定义编辑器可手动打开，撤销不会修改原内容。</summary>
    [Case]
    private static void Show_ManualAdapter_CommitsOnlyOnce()
    {
        using var scope = new TouchInput { AutoAttach = false, DefaultLayout = KeyboardLayout.Text, Adapters = { new LabelAdapter() } }.Attach();
        var field = Mount(new Label { Content = "before" });
        Check(Keyboard.Show(field));
        var view = KeyboardCoordinator.Current!.KeyboardView!;
        view.Type("x");
        Check(Equals(field.Content, "before"));
        view.Done.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(Equals(field.Content, "x") && KeyboardCoordinator.Current!.KeyboardView == null);
    }

    /// <summary>系统键盘接管后不重复展示，手工入口仍可强制使用内置键盘。</summary>
    [Case]
    private static void Open_SystemProviderActive_AllowsManualOverride()
    {
        using var scope = new TouchInput { Provider = KeyboardProvider.Auto, SystemProvider = new SystemProvider() }.Attach();
        var field = Mount(new TextBox());
        var coordinator = KeyboardCoordinator.Current!;
        Check(coordinator.Open(field, false) && coordinator.KeyboardView == null);
        Check(Keyboard.Show(field) && coordinator.KeyboardView != null);
    }

    /// <summary>独立弹窗关闭时不会把草稿误回填到主窗。</summary>
    [Case]
    private static void Open_OwnedDialog_ReleasesTargetOnClose()
    {
        using var scope = new TouchInput().Attach();
        var original = Mount(new TextBox { Text = "设备" });
        var editor = new TextBox { Text = "弹窗" };
        var dialog = new Window
        {
            Owner = Host, Width = 480, Height = 316, ShowActivated = false, ShowInTaskbar = false,
            Left = -20000, Top = -20000, Content = editor
        };
        dialog.Show();
        Flush();
        Check(Keyboard.Show(editor));
        var keyboard = KeyboardCoordinator.Current!.KeyboardView!;
        keyboard.Type("x");
        dialog.Close();
        Flush();
        Check(original.Text == "设备" && editor.Text == "弹窗" && KeyboardCoordinator.Current.KeyboardView == null);
    }

    /// <summary>外部修改的数据优先，输入完成时给出冲突提示。</summary>
    [Case]
    private static void Complete_ExternalRefresh_DoesNotOverwriteNewValue()
    {
        using var scope = new TouchInput().Attach();
        var field = Mount(new TextBox { Text = "before" });
        Keyboard.SetLayout(field, KeyboardLayout.Text);
        Check(Keyboard.Show(field));
        var keyboard = KeyboardCoordinator.Current!.KeyboardView!;
        keyboard.Type("x");
        field.Text = "after";
        keyboard.Done.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(keyboard.Notice.Text.Length > 0 && field.Text == "after");
    }

    /// <summary>退格按文本元素移动，避免拆分代理对。</summary>
    [Case]
    private static void Backspace_SupplementaryCharacter_RemovesWholeElement()
    {
        var field = Mount(new TextBox { Text = "A💧" });
        field.CaretIndex = field.Text.Length;
        var draft = EditorAdapters.Open(field, new TouchInput())!;
        using var session = new EditSession(field, draft, KeyboardLayout.Text);
        session.Backspace();
        Check(session.Complete() == null && field.Text == "A");
    }
}
