using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Mugu.SharpHMI.Wpf;

/// <summary>输入策略在应用启动时注册，关闭时解除，避免各页面重复接管触摸。</summary>
public sealed class TouchInput
{
    public bool AutoAttach { get; set; } = true;
    public KeyboardProvider Provider { get; set; } = KeyboardProvider.BuiltIn;
    public KeyboardLayout DefaultLayout { get; set; } = KeyboardLayout.Decimal;
    public IKeyboardProvider? SystemProvider { get; set; } = new SystemKeyboardProvider();
    public ICandidateProvider? Candidates { get; set; } = new PinyinCandidates();
    public IList<ITextEditorAdapter> Adapters { get; } = new List<ITextEditorAdapter>();

    /// <summary>在宿主 UI 线程上使用其输入管理器，覆盖后来创建的窗口和弹窗。</summary>
    public IDisposable Attach() => KeyboardCoordinator.Attach(this, InputManager.Current);
}

/// <summary>系统键盘已占用工作区时可让应用避让，未能接管时仍可手工打开。</summary>
public enum KeyboardProvider { BuiltIn, System, Auto }

/// <summary>默认继承输入策略，None 可排除宿主自行处理的字段。</summary>
public enum KeyboardLayout { Default, None, Text, Integer, Decimal, Password }

/// <summary>系统或第三方键盘只在能真正接管时返回成功。</summary>
public interface IKeyboardProvider
{
    /// <summary>识别系统已经显示的输入窗口，避免叠放两套键盘。</summary>
    bool TryShow(FrameworkElement editor);
}

/// <summary>宿主可通过依赖注入添加项目词表。</summary>
public interface ICandidateProvider
{
    /// <summary>按输入的拉丁字母检索候选，调用者不保存历史。</summary>
    IReadOnlyList<string> Lookup(string spelling);
}

/// <summary>自定义编辑器可声明适配规则，无需编写按键事件。</summary>
public interface ITextEditorAdapter
{
    /// <summary>不支持或只读时返回空。提交委托只应修改本地草稿。</summary>
    EditorDraft? Open(FrameworkElement editor);
}

/// <summary>以快照和延迟回填防止失焦、取消以及行回收引发副作用。</summary>
public sealed record EditorDraft(string Text, int Start, int Length, Action<string> Commit,
    int MaxLength = 0, bool Multiline = false, Func<bool>? IsCurrent = null);

/// <summary>附加属性会传入模板生成的真实编辑框，布局只需在外层声明。</summary>
public static class Keyboard
{
    public static readonly DependencyProperty LayoutProperty = DependencyProperty.RegisterAttached(
        "Layout", typeof(KeyboardLayout), typeof(Keyboard),
        new FrameworkPropertyMetadata(KeyboardLayout.Default, FrameworkPropertyMetadataOptions.Inherits));

    /// <summary>从控件或祖先读取布局，避开键盘内部控件。</summary>
    public static KeyboardLayout GetLayout(DependencyObject target) => (KeyboardLayout)target.GetValue(LayoutProperty);

    /// <summary>显式覆盖编辑器所属区域的默认布局。</summary>
    public static void SetLayout(DependencyObject target, KeyboardLayout value) => target.SetValue(LayoutProperty, value);

    /// <summary>实体键盘、鼠标模拟触屏或系统键盘失效时也允许手动打开。</summary>
    public static bool Show(FrameworkElement editor) => KeyboardCoordinator.Current?.Open(editor, true) == true;

    /// <summary>宿主跳转前可主动撤销当前会话。</summary>
    public static void Cancel() => KeyboardCoordinator.Current?.Close();
}
