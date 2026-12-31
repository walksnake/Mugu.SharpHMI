namespace Mugu.SharpHMI.Wpf.Declarations;

/// <summary>给 WPF 标记编译器提供本程序集入口，保持纯契约不引用 WPF。</summary>
public sealed class Device : SharpHMI.Device;
/// <summary>点表配置与非桌面宿主共享同一声明。</summary>
public sealed class Tag : SharpHMI.Tag;
/// <summary>在统一命名空间声明可冻结的协议选项。</summary>
public sealed class Option : DriverOption;
/// <summary>将计算点映射到统一的 XAML 命名空间。</summary>
public sealed class ComputedTag : SharpHMI.ComputedTag;
/// <summary>用户通过标记声明变换与确认策略。</summary>
public sealed class PointAction : SharpHMI.PointAction;
