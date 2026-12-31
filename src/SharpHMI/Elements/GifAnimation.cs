using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Mugu.SharpHMI.Wpf;

/// <summary>一帧是合成后的完整画布，缓存时长与可见内容一起保存。</summary>
internal sealed record GifFrame(BitmapSource Image, TimeSpan Duration);

/// <summary>实现 GIF 局部图像叠加、透明像素、还原背景和还原前一画布。</summary>
internal sealed record GifAnimation(GifFrame[] Frames, int Repetitions)
{
    /// <summary>使用 WPF 解码器解析受信项目资源。关闭流后所有位图仍可独立播放。</summary>
    internal static GifAnimation Decode(Stream input)
    {
        var decoder = new GifBitmapDecoder(input, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var metadata = decoder.Metadata;
        int width = Number(metadata, "/logscrdesc/Width", decoder.Frames[0].PixelWidth);
        int height = Number(metadata, "/logscrdesc/Height", decoder.Frames[0].PixelHeight);
        if (width < 1 || height < 1 || (long)width * height * decoder.Frames.Count > 32_000_000)
            throw new InvalidDataException("动图解码尺寸超出允许范围");
        var pixels = new byte[width * height * 4];
        var frames = decoder.Frames.Select(f => Compose(f, width, height, pixels)).ToArray();
        return new(frames, Loops(metadata));
    }

    /// <summary>没有循环扩展时只播放一轮，0 表示连续播放。</summary>
    private static int Loops(BitmapMetadata? meta)
    {
        var bytes = meta?.GetQuery("/appext/Data") as byte[];
        if (bytes == null || bytes.Length < 4 || bytes[1] != 1) return 1;
        var loops = bytes[2] + bytes[3] * 256;
        return loops == 0 ? 0 : loops + 1;
    }

    /// <summary>适配 WIC 可能使用的不同整型元数据。</summary>
    private static int Number(BitmapMetadata? meta, string key, int fallback = 0) =>
        meta?.GetQuery(key) is object raw ? Convert.ToInt32(raw) : fallback;

    /// <summary>先展示当前可见帧，再为下一帧应用处置规则。</summary>
    private static GifFrame Compose(BitmapFrame frame, int width, int height, byte[] pixels)
    {
        var meta = frame.Metadata as BitmapMetadata;
        int x = Number(meta, "/imgdesc/Left");
        int y = Number(meta, "/imgdesc/Top");
        int disposal = Number(meta, "/grctlext/Disposal");
        int delay = Number(meta, "/grctlext/Delay", 10);
        var before = disposal == 3 ? (byte[])pixels.Clone() : null;
        if (x + frame.PixelWidth > width || y + frame.PixelHeight > height)
            throw new InvalidDataException("动图局部帧超出画布");
        Copy(frame, pixels, width, x, y);
        var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Pbgra32, null, pixels, width * 4);
        image.Freeze();
        if (before != null) before.CopyTo(pixels, 0);
        if (disposal == 2)
            for (int r = y; r < y + frame.PixelHeight; r++) Array.Clear(pixels, (r * width + x) * 4, frame.PixelWidth * 4);
        return new(image, TimeSpan.FromMilliseconds(delay > 0 ? delay * 10 : 100));
    }

    /// <summary>GIF 的透明索引意味着不修改目标像素。</summary>
    private static void Copy(BitmapFrame frame, byte[] target, int width, int x, int y)
    {
        var bgra = new FormatConvertedBitmap(frame, PixelFormats.Pbgra32, null, 0);
        var source = new byte[bgra.PixelWidth * bgra.PixelHeight * 4];
        bgra.CopyPixels(source, bgra.PixelWidth * 4, 0);
        for (int row = 0; row < bgra.PixelHeight; row++)
        {
            for (int col = 0; col < bgra.PixelWidth; col++)
            {
                var from = (row * bgra.PixelWidth + col) * 4;
                if (source[from + 3] != 0)
                    Buffer.BlockCopy(source, from, target, ((row + y) * width + col + x) * 4, 4);
            }
        }
    }
}
