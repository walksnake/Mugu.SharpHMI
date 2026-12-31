using System.Windows;
using Mugu.SharpHMI;

namespace TankDemo;

/// <summary>触屏确认与输入完成分开，关闭弹窗视为取消。</summary>
public partial class ConfirmDialog : Window
{
    /// <summary>数值动作同时给出便于核对的工程量和编码值。</summary>
    public ConfirmDialog(WriteTicket ticket, bool en)
    {
        InitializeComponent();
        Title = en ? "Review write" : "写入确认";
        Target.Text = ticket.Target;
        Info.Text = $"{(en ? "Device values" : "设备原始值")}    {ticket.Original}   →   {ticket.Value}";
        if (ticket.Action == "ApplyHighLimit")
            Info.Text += $"\n\n{(en ? "New upper limit" : "新液位上限")}    {Convert.ToDecimal(ticket.Value) / 10}%";
        Cancel.Content = en ? "Cancel" : "取消";
        Apply.Content = en ? "Confirm write" : "确认写入";
    }

    /// <summary>只有明确点击确认才能进入服务校验。</summary>
    private void Accept(object sender, RoutedEventArgs e) => DialogResult = true;
}
