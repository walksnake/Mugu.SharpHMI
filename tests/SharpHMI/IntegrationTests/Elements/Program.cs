using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Mugu.SharpHMI.Wpf;

namespace ElementsTests;

/// <summary>每条定向测试独立创建 UI 内容，失败返回非零退出码。</summary>
[AttributeUsage(AttributeTargets.Method)]
internal sealed class CaseAttribute : Attribute;

/// <summary>真实 STA 窗口，位于工作区外，不抢占用户交互。</summary>
internal static class Program
{
    internal static Window Host { get; private set; } = null!;
    private static string? evidence;

    /// <summary>只运行两个模块的定向用例，支持按用例名称筛选。</summary>
    [STAThread]
    private static int Main(string[] args)
    {
        CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("zh-CN");
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        Host = new Window
        {
            ShowInTaskbar = false, ShowActivated = false, Left = -20000, Top = -20000,
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, Width = 960, Height = 640
        };
        Host.Show();
        evidence = Environment.GetEnvironmentVariable("HMI_ELEMENTS_EVIDENCE");
        if (!string.IsNullOrEmpty(evidence)) Directory.CreateDirectory(evidence);
        int failed = 0, count = 0;
        foreach (var method in Cases(args))
        {
            count++;
            if (!Run(method)) failed++;
        }
        Host.Close();
        app.Shutdown();
        Console.WriteLine($"SharpHMI 触屏及图形模块，共 {count} 项，通过 {count - failed} 项，失败 {failed} 项。");
        return failed == 0 && count > 0 ? 0 : 1;
    }

    /// <summary>命令行筛选参数仅作用于已明确定义的本模块测试。</summary>
    private static IEnumerable<MethodInfo> Cases(string[] args) =>
        typeof(Program).Assembly.GetTypes().SelectMany(t => t.GetMethods(BindingFlags.Static | BindingFlags.NonPublic))
            .Where(m => m.IsDefined(typeof(CaseAttribute)) && (args.Length == 0 || args.Any(a => m.Name.Contains(a))));

    /// <summary>不忽略异常，给出失败断言和所在行号。</summary>
    private static bool Run(MethodInfo method)
    {
        var culture = CultureInfo.CurrentCulture;
        try
        {
            method.Invoke(null, null);
            Console.WriteLine($"通过 {method.Name}");
            return true;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"失败 {method.Name} {ex.GetBaseException()}");
            return false;
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
            Keyboard.Cancel();
            Host.Content = null;
            Flush();
        }
    }

    /// <summary>保证 Loaded 和布局都已执行，避免使用真实计时等待。</summary>
    internal static void Flush()
    {
        Host.UpdateLayout();
        Host.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
    }

    /// <summary>每条测试使用独立编辑器实例。</summary>
    internal static T Mount<T>(T content) where T : FrameworkElement
    {
        if (double.IsFinite(content.Width)) content.HorizontalAlignment = HorizontalAlignment.Left;
        if (double.IsFinite(content.Height)) content.VerticalAlignment = VerticalAlignment.Top;
        Host.Content = new Grid { Children = { content } };
        Flush();
        return content;
    }

    /// <summary>保存实际 WPF 渲染的像素，校验二维码、动图及版式。</summary>
    internal static RenderTargetBitmap Render(FrameworkElement visual, string? name = null)
    {
        Flush();
        var bmp = new RenderTargetBitmap((int)visual.ActualWidth, (int)visual.ActualHeight,
            96, 96, PixelFormats.Pbgra32);
        var surface = new DrawingVisual();
        using (var context = surface.RenderOpen())
        {
            var area = new Rect(visual.RenderSize);
            context.DrawRectangle(Brushes.White, null, area);
            context.DrawRectangle(new VisualBrush(visual) { Viewbox = area, ViewboxUnits = BrushMappingMode.Absolute },
                null, area);
        }
        bmp.Render(surface);
        if (!string.IsNullOrEmpty(evidence) && name != null)
        {
            using var output = File.Create(Path.Combine(evidence, name + ".png"));
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bmp));
            png.Save(output);
        }
        return bmp;
    }

    /// <summary>使用断言表达式定位问题，命令行输出不含现场凭据。</summary>
    internal static void Check(bool ok, [CallerArgumentExpression(nameof(ok))] string? expression = null)
    {
        if (!ok) throw new InvalidOperationException($"断言未满足 {expression}");
    }
}
