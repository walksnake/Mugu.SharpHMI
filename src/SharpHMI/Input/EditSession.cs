using System.Globalization;
using System.Net;
using System.Security;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace Mugu.SharpHMI.Wpf;

/// <summary>编辑会话冻结输入文化、选区和数据行，完成前不向宿主写中间值。</summary>
internal sealed class EditSession : IDisposable
{
    private readonly EditorDraft draft;
    private readonly object? row;
    private readonly SecureString? secret;
    private string text;
    private bool invalid;

    internal FrameworkElement Editor { get; }
    internal KeyboardLayout Layout { get; private set; }
    internal bool CanSwitch { get; }
    internal CultureInfo Culture { get; } = CultureInfo.CurrentCulture;
    internal bool Multiline => draft.Multiline;
    internal bool IsPassword => secret is not null;
    internal bool Numeric => Layout is KeyboardLayout.Integer or KeyboardLayout.Decimal;
    internal int Start { get; private set; }
    internal int Length { get; private set; }
    internal string Preview => secret is null ? text : new string('●', secret.Length);
    internal bool English => !CultureInfo.CurrentUICulture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase);

    /// <summary>密码缓冲采用安全字符串，运行期间只能通过掩码识别长度。</summary>
    internal EditSession(FrameworkElement editor, EditorDraft value, KeyboardLayout layout)
    {
        Editor = editor;
        row = editor.DataContext;
        Layout = editor is PasswordBox ? KeyboardLayout.Password : layout;
        CanSwitch = Layout == KeyboardLayout.Decimal && Keyboard.GetLayout(editor) == KeyboardLayout.Default;
        draft = value;
        text = value.Text;
        if (editor is PasswordBox password)
        {
            secret = password.SecurePassword;
            password.PasswordChanged += PasswordChanged;
        }
        else if (Layout == KeyboardLayout.Password)
        {
            secret = new NetworkCredential("", text).SecurePassword;
            text = "";
        }
        Select(secret is null ? value.Start : 0, secret?.Length ?? value.Length);
    }

    /// <summary>未指定用途的原生文本框允许从默认数字面板切回文字，专用数值框仍严格校验。</summary>
    internal void SwitchLayout()
    {
        if (CanSwitch) Layout = Numeric ? KeyboardLayout.Text : KeyboardLayout.Decimal;
    }

    /// <summary>遮挡期间外部刷新密码框也视作目标变化。</summary>
    private void PasswordChanged(object sender, RoutedEventArgs e) => invalid = true;

    /// <summary>按原生编辑器的 UTF-16 选区规则处理光标。</summary>
    internal void Select(int start, int length)
    {
        Start = Math.Clamp(start, 0, Preview.Length);
        Length = Math.Clamp(length, 0, Preview.Length - Start);
    }

    /// <summary>以文本元素为边界，避免删除 emoji 的半个代理项。</summary>
    internal void Move(bool right)
    {
        if (Length != 0) Select(right ? Start + Length : Start, 0);
        else if (right && Start < Preview.Length)
            Select(Start + StringInfo.GetNextTextElementLength(Preview, Start), 0);
        else if (!right && Start > 0)
            Select(StringInfo.ParseCombiningCharacters(Preview[..Start])[^1], 0);
    }

    /// <summary>退格优先删除选区，否则删除左侧整个字符。</summary>
    internal void Backspace()
    {
        if (Length == 0 && Start > 0)
        {
            var end = Start;
            Move(false);
            Select(Start, end - Start);
        }
        Replace("");
    }

    /// <summary>先验证长度，避免越界粘贴清除原来的选区。</summary>
    internal bool Replace(string value)
    {
        if (draft.MaxLength > 0 && Preview.Length - Length + value.Length > draft.MaxLength) return false;
        if (secret is null) text = text.Remove(Start, Length).Insert(Start, value);
        else
        {
            for (int i = 0; i < Length; i++) secret.RemoveAt(Start);
            for (int i = 0; i < value.Length; i++) secret.InsertAt(Start + i, value[i]);
        }
        Select(Start + value.Length, 0);
        return true;
    }

    /// <summary>避免在输入期间切换语言后将逗号误读成千位符。</summary>
    private string? Number()
    {
        var style = NumberStyles.AllowLeadingSign;
        if (Layout == KeyboardLayout.Decimal) style |= NumberStyles.AllowDecimalPoint;
        if (!decimal.TryParse(text, style, Culture, out var number)) return null;
        return Culture.NumberFormat.NumberDecimalSeparator == CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator
            ? text : number.ToString(CultureInfo.CurrentCulture);
    }

    /// <summary>仅允许向仍可见、未失效且绑定对象未变化的编辑器回填一次。</summary>
    internal string? Complete()
    {
        if (invalid || !Editor.IsVisible || !Editor.IsEnabled || !ReferenceEquals(Editor.DataContext, row)
            || draft.IsCurrent?.Invoke() == false)
            return English ? "Field changed. Cancel and reopen." : "字段已变化，请取消并重新打开";
        var value = Numeric ? Number() : text;
        if (value is null) return English ? "Invalid number" : "请输入有效数字";
        if (secret is not null) value = new NetworkCredential("", secret).Password;
        invalid = true;
        draft.Commit(value);
        return null;
    }

    /// <summary>取消、目标回收及完成都走同一条清理路径。</summary>
    public void Dispose()
    {
        invalid = true;
        if (Editor is PasswordBox password) password.PasswordChanged -= PasswordChanged;
        secret?.Dispose();
        text = "";
    }
}
