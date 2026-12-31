using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace Mugu.SharpHMI.Wpf;

/// <summary>只适配真实编辑器，组合框下拉按钮和日期日历不属于输入目标。</summary>
internal static class EditorAdapters
{
    /// <summary>支持富文本文档内的 Run 和模板内的视觉子节点。</summary>
    internal static DependencyObject? Parent(DependencyObject child) => child switch
    {
        Visual or Visual3D => VisualTreeHelper.GetParent(child),
        FrameworkContentElement text => text.Parent,
        _ => LogicalTreeHelper.GetParent(child)
    };

    /// <summary>按实际编辑器所在行和字段生成快照，进入表格编辑后才会出现可用目标。</summary>
    internal static EditorDraft? Open(FrameworkElement editor, TouchInput input)
    {
        if (!editor.IsEnabled || !editor.IsVisible || Keyboard.GetLayout(editor) == KeyboardLayout.None) return null;
        if (editor is PasswordBox password) return Password(password);
        if (editor is TextBox text) return text.IsReadOnly ? null : Plain(text);
        if (editor is RichTextBox rich) return rich.IsReadOnly ? null : Rich(rich);
        return input.Adapters.Select(a => a.Open(editor)).FirstOrDefault(d => d is not null);
    }

    /// <summary>从宿主控件打开时解析其当前模板，保留原值和光标。</summary>
    internal static FrameworkElement Resolve(FrameworkElement owner)
    {
        if (owner is ComboBox { IsEditable: true } combo)
            return combo.Template?.FindName("PART_EditableTextBox", combo) as TextBox ?? owner;
        if (owner is DatePicker picker)
            return picker.Template?.FindName("PART_TextBox", picker) as TextBox ?? owner;
        return owner;
    }

    /// <summary>显式提交草稿，并用 SetCurrentValue 保留宿主绑定。</summary>
    private static EditorDraft Plain(TextBox field)
    {
        var text = field.Text;
        var binding = field.GetBindingExpression(TextBox.TextProperty);
        void Commit(string value)
        {
            field.SetCurrentValue(TextBox.TextProperty, value);
            field.CaretIndex = value.Length;
            if (binding?.ParentBinding.UpdateSourceTrigger != UpdateSourceTrigger.PropertyChanged)
                binding?.UpdateSource();
        }
        return new(text, field.SelectionStart, field.SelectionLength, Commit, field.MaxLength,
            field.AcceptsReturn, () => !field.IsReadOnly && field.Text == text);
    }

    /// <summary>只替换选区，保留其他段落的格式和文档对象。</summary>
    private static EditorDraft Rich(RichTextBox field)
    {
        var range = new TextRange(field.Selection.Start, field.Selection.End);
        var before = range.Text;
        var document = field.Document;
        return new(before, 0, before.Length, value => ReplaceRange(range, value),
            Multiline: true, IsCurrent: () => !field.IsReadOnly && field.Document == document && range.Text == before);
    }

    /// <summary>恢复原选区共有的字符样式，防止新文本被合并进左侧异色或粗体段落。</summary>
    private static void ReplaceRange(TextRange range, string value)
    {
        if (value == range.Text) return;
        DependencyProperty[] properties = [TextElement.FontFamilyProperty, TextElement.FontSizeProperty,
            TextElement.ForegroundProperty, TextElement.BackgroundProperty, TextElement.FontWeightProperty,
            TextElement.FontStyleProperty, TextElement.FontStretchProperty, Inline.TextDecorationsProperty];
        var style = properties.ToDictionary(p => p, range.GetPropertyValue);
        range.Text = value;
        if (value.Length == 0) return;
        foreach (var (key, setting) in style)
            if (setting != DependencyProperty.UnsetValue && setting != null
                && !Equals(setting, range.GetPropertyValue(key))) range.ApplyPropertyValue(key, setting);
    }

    /// <summary>密码本身经独立缓冲传递给密码框，不进入普通预览。</summary>
    private static EditorDraft Password(PasswordBox field) =>
        new("", 0, 0, value => field.Password = value, field.MaxLength);
}
