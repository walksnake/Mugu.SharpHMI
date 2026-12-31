using System.Windows.Controls;

namespace TankDemo;

/// <summary>原生矢量模板与按需的专用元素共用点表。</summary>
public partial class Gallery : UserControl
{
    /// <summary>模板只依赖应用点表。</summary>
    public Gallery() => InitializeComponent();
}
