using System.Windows.Controls;

namespace TankDemo;

/// <summary>本地表格和日期字段用于演示原生编辑器，不关联设备写入。</summary>
public partial class ControlsPage : UserControl
{
    public static DateTime Today => DateTime.Today;
    public static int[] Hours => Enumerable.Range(0, 24).ToArray();
    public static int[] Minutes => Enumerable.Range(0, 60).ToArray();
    public Note[] Notes { get; } = [new() { Memo = "A-01" }, new() { Memo = "B-02" }];

    /// <summary>所有设备操作均由 XAML 命令完成。</summary>
    public ControlsPage() => InitializeComponent();

    /// <summary>只用于测试虚拟化编辑器的草稿隔离。</summary>
    public sealed class Note { public string Memo { get; set; } = ""; }
}
