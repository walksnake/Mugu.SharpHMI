using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using Mugu.SharpHMI.Wpf;
using ZXing;
using static ElementsTests.Program;

namespace ElementsTests;

/// <summary>将最终渲染的像素交给独立解码器，避免仅比较编码器内部矩阵。</summary>
internal static class MediaCases
{
    private static Uri Asset => new("pack://application:,,,/Mugu.SharpHMI.Elements;component/Assets/Fan.gif");

    /// <summary>QR、条码和 EAN 分别用对应的实际可显示尺寸。</summary>
    [Case]
    private static void Render_ValidCodes_DecodesOriginalContent()
    {
        VerifyCode("配方 A-1024", CodeFormat.Qr, 160, 160);
        VerifyCode("SHMI-1024", CodeFormat.Code128, 290, 120);
        VerifyCode("4006381333931", CodeFormat.Ean13, 296, 120);
    }

    /// <summary>解码只输入完整像素和宽高，不传原始内容和码制。</summary>
    private static void VerifyCode(string text, CodeFormat format, int width, int height)
    {
        var image = Mount(new CodeImage { Text = text, Format = format, Width = width, Height = height });
        var bitmap = Render(image, format.ToString());
        Check(image.Error == null);
        var bytes = new byte[width * height * 4];
        bitmap.CopyPixels(bytes, width * 4, 0);
        var reader = new BarcodeReaderGeneric();
        var result = reader.Decode(bytes, width, height, RGBLuminanceSource.BitmapFormat.BGRA32);
        Check(result?.Text == text);
    }

    /// <summary>面积不足与插件丢失都必须显式报错，禁止伪造可扫描码。</summary>
    [Case]
    private static void Render_InvalidCodes_ShowsError()
    {
        var image = Mount(new CodeImage { Text = "4006381333930", Format = CodeFormat.Ean13 });
        Render(image);
        Check(image.Error != null);
        image.Format = CodeFormat.Code128;
        image.Text = "中文";
        Render(image);
        Check(image.Error != null);
        image.Format = CodeFormat.Qr;
        image.Width = 10;
        Render(image);
        Check(image.Error != null);
        image.Width = 200;
        image.Encoder = null;
        Render(image);
        Check(image.Error == "缺少编码器");
    }

    /// <summary>用资源字节独立检查多帧元数据与循环策略。</summary>
    [Case]
    private static void Decode_AnimatedGif_UsesExplicitDurations()
    {
        using var input = Application.GetResourceStream(Asset).Stream;
        var animation = GifAnimation.Decode(input);
        Check(animation.Frames.Length == 16);
        Check(animation.Repetitions == 0);
        Check(animation.Frames.All(f => f.Duration == TimeSpan.FromMilliseconds(60)));
    }

    /// <summary>双像素画布先全黑，第二帧只覆盖右侧，之后按处置 3 恢复先前内容。</summary>
    [Case]
    private static void Decode_PartialFrames_CompositesPreviousPixels()
    {
        byte[] bytes = [
            71,73,70,56,57,97, 2,0,1,0,128,0,0, 0,0,0,255,255,255,
            33,249,4,4,7,0,0,0, 44,0,0,0,0,2,0,1,0,0, 2,2,4,10,0,
            33,249,4,12,8,0,0,0, 44,1,0,0,0,1,0,1,0,0, 2,2,76,1,0,
            33,249,4,4,9,0,0,0, 44,0,0,0,0,1,0,1,0,0, 2,2,76,1,0,59];
        using var stream = new MemoryStream(bytes);
        var animation = GifAnimation.Decode(stream);
        var data = new byte[8];
        animation.Frames[1].Image.CopyPixels(data, 8, 0);
        Check(data[0] == 0 && data[4] == 255);
        animation.Frames[2].Image.CopyPixels(data, 8, 0);
        Check(data[0] == 255 && data[4] == 0);
        Check(animation.Frames[2].Duration.TotalMilliseconds == 90);
    }

    /// <summary>离开页面后不再调度 DispatcherTimer。</summary>
    [Case]
    private static void Play_PauseHideAndUnload_ReleasesFrames()
    {
        var image = Mount(new AnimatedImage { Source = Asset, Width = 128, Height = 128 });
        Check(image.Error == null && image.Scheduled);
        var before = image.FrameIndex;
        image.Next();
        Check(image.FrameIndex != before);
        image.IsPlaying = false;
        before = image.FrameIndex;
        image.Next();
        Check(!image.Scheduled && image.FrameIndex == before);
        Render(image, "风扇");
        image.IsPlaying = true;
        Check(image.Scheduled);
        image.Visibility = Visibility.Hidden;
        Check(!image.Scheduled);
        image.Visibility = Visibility.Visible;
        Check(image.Scheduled);
        Mount(new Border());
        Check(!image.Scheduled && image.FrameIndex == 0);
    }
}
