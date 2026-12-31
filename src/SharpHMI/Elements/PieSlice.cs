using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace Mugu.SharpHMI.Wpf;

/// <summary>图例名称和非负份额保持同一对象，不按大小重新排序。</summary>
public sealed record PieSlice(string Label, double Value);

/// <summary>为每个扇区分别构造顶面、底面、侧面和径向截面。</summary>
internal static class PieMesh
{
    private static readonly Brush[] Palette =
    [
        Drawing.Teal, Drawing.Blue, Drawing.Orange, Drawing.Paint("#7458B9"), Drawing.Paint("#5AAB58"),
        Drawing.Paint("#5EACC6"), Drawing.Paint("#AD627C"), Drawing.Paint("#93733D")
    ];

    /// <summary>超过一组预设色后仍保留独立索引。</summary>
    internal static Brush ColorFor(int index) => Palette[index % Palette.Length];

    /// <summary>离散角度只影响表面平滑度，终点按原占比精确计算。</summary>
    internal static GeometryModel3D Build(int index, double start, double sweep, bool selected)
    {
        var mesh = new MeshGeometry3D();
        var parts = Math.Max(1, (int)Math.Ceiling(sweep * 32));
        for (int i = 0; i < parts; i++)
        {
            var a = start + sweep * i / parts;
            var b = start + sweep * (i + 1) / parts;
            Triangle(mesh, new(0, .24, 0), Edge(b, .24), Edge(a, .24));
            Triangle(mesh, new(), Edge(a, 0), Edge(b, 0));
            Quad(mesh, Edge(a, 0), Edge(a, .24), Edge(b, .24), Edge(b, 0));
        }
        Quad(mesh, new(), new(0, .24, 0), Edge(start, .24), Edge(start, 0));
        Quad(mesh, new(), Edge(start + sweep, 0), Edge(start + sweep, .24), new(0, .24, 0));
        mesh.Freeze();
        var paint = new DiffuseMaterial(ColorFor(index));
        var model = new GeometryModel3D(mesh, paint) { BackMaterial = paint };
        if (selected)
            model.Transform = new TranslateTransform3D(.09 * Math.Cos(start + sweep / 2), .09,
                .09 * Math.Sin(start + sweep / 2));
        return model;
    }

    /// <summary>圆心位于 XZ 平面，用 Y 表示高度。</summary>
    private static Point3D Edge(double angle, double y) => new(Math.Cos(angle), y, Math.Sin(angle));

    /// <summary>分开各面顶点，让光照产生真实侧面明暗。</summary>
    private static void Triangle(MeshGeometry3D mesh, Point3D a, Point3D b, Point3D c)
    {
        mesh.Positions.Add(a);
        mesh.Positions.Add(b);
        mesh.Positions.Add(c);
    }

    /// <summary>每个四边形由两个绕序一致的三角面构成。</summary>
    private static void Quad(MeshGeometry3D mesh, Point3D a, Point3D b, Point3D c, Point3D d)
    {
        Triangle(mesh, a, b, c);
        Triangle(mesh, a, c, d);
    }
}
