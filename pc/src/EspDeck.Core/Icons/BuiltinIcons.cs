using SkiaSharp;

namespace EspDeck.Core.Icons;

/// <summary>Tracé d'une icône dans une grille 24×24 (traits arrondis, comme la maquette).</summary>
public sealed class IconPen
{
    public SKPath Stroke { get; } = new();
    public SKPath Fill { get; } = new();

    public IconPen Path(string svg)
    {
        using var path = SKPath.ParseSvgPathData(svg);
        Stroke.AddPath(path);
        return this;
    }

    public IconPen Circle(float cx, float cy, float r)
    {
        Stroke.AddCircle(cx, cy, r);
        return this;
    }

    public IconPen Rect(float x, float y, float w, float h, float radius = 0)
    {
        Stroke.AddRoundRect(new SKRect(x, y, x + w, y + h), radius, radius);
        return this;
    }

    public IconPen Dot(float cx, float cy, float r)
    {
        Fill.AddCircle(cx, cy, r);
        return this;
    }
}

public static class BuiltinIcons
{
    private const string Speaker = "M11 5L6 9H2v6h4l5 4V5z";
    private const string Mic = "M5 10v1a7 7 0 0 0 14 0v-1M12 18v4M8 22h8";

    private static readonly Dictionary<string, Action<IconPen>> Icons = new()
    {
        ["game"] = p => p.Rect(2, 7, 20, 10, 5).Path("M7 10v4M5 12h4").Dot(16, 11, 1).Dot(18, 13.5f, 1),
        ["camera"] = p => p.Path("M23 7l-7 5 7 5V7z").Rect(1, 5, 15, 14, 2),
        ["camera-photo"] = p => p.Path("M23 19a2 2 0 0 1-2 2H3a2 2 0 0 1-2-2V8a2 2 0 0 1 2-2h4l2-3h6l2 3h4a2 2 0 0 1 2 2z").Circle(12, 13, 4),
        ["pause"] = p => p.Path("M17 8h1a4 4 0 0 1 0 8h-1M3 8h14v9a4 4 0 0 1-4 4H7a4 4 0 0 1-4-4V8zM6 2v3M10 2v3M14 2v3"),
        ["mic"] = p => p.Rect(9, 2, 6, 12, 3).Path(Mic),
        ["mic-off"] = p => p.Rect(9, 2, 6, 12, 3).Path(Mic).Path("M3 3l18 18"),
        ["rec"] = p => p.Circle(12, 12, 9).Dot(12, 12, 4),
        ["live"] = p => p.Circle(12, 12, 2).Path("M16.24 7.76a6 6 0 0 1 0 8.49M7.76 16.24a6 6 0 0 1 0-8.49M19.07 4.93a10 10 0 0 1 0 14.14M4.93 19.07a10 10 0 0 1 0-14.14"),
        ["chat"] = p => p.Path("M21 15a2 2 0 0 1-2 2H7l-4 4V5a2 2 0 0 1 2-2h14a2 2 0 0 1 2 2z").Dot(8, 10, 1).Dot(12, 10, 1).Dot(16, 10, 1),
        ["music"] = p => p.Path("M9 18V5l12-2v13").Circle(6, 18, 3).Circle(18, 16, 3),
        ["volume-down"] = p => p.Path(Speaker).Path("M15.54 8.46a5 5 0 0 1 0 7.07"),
        ["volume-up"] = p => p.Path(Speaker).Path("M15.54 8.46a5 5 0 0 1 0 7.07M19.07 4.93a10 10 0 0 1 0 14.14"),
        ["volume-mute"] = p => p.Path(Speaker).Path("M23 9l-6 6M17 9l6 6"),
        ["trophy"] = p => p.Path("M8 21h8M12 17v4M7 4h10v5a5 5 0 0 1-10 0V4zM17 5h3v2a3 3 0 0 1-3 3M7 5H4v2a3 3 0 0 0 3 3"),
        ["folder"] = p => p.Path("M22 19a2 2 0 0 1-2 2H4a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h5l2 3h9a2 2 0 0 1 2 2z"),
        ["globe"] = p => p.Circle(12, 12, 10).Path("M2 12h20M12 2a15.3 15.3 0 0 1 4 10 15.3 15.3 0 0 1-4 10 15.3 15.3 0 0 1-4-10 15.3 15.3 0 0 1 4-10z"),
        ["calculator"] = p => p.Rect(4, 2, 16, 20, 2).Path("M8 6h8").Dot(8, 11, 1).Dot(12, 11, 1).Dot(16, 11, 1)
            .Dot(8, 15, 1).Dot(12, 15, 1).Dot(16, 15, 1).Dot(8, 19, 1).Dot(12, 19, 1).Dot(16, 19, 1),
        ["sliders"] = p => p.Path("M4 21v-7M4 10V3M12 21v-9M12 8V3M20 21v-5M20 12V3M1 14h6M9 8h6M17 16h6"),
        ["lock"] = p => p.Rect(3, 11, 18, 11, 2).Path("M7 11V7a5 5 0 0 1 10 0v4"),
        ["monitor"] = p => p.Rect(2, 3, 20, 14, 2).Path("M8 21h8M12 17v4"),
        ["keyboard"] = p => p.Rect(2, 6, 20, 12, 2).Path("M7 14h10").Dot(6, 10, 1).Dot(10, 10, 1).Dot(14, 10, 1).Dot(18, 10, 1),
        ["launch"] = p => p.Path("M18 13v6a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V8a2 2 0 0 1 2-2h6M15 3h6v6M10 14L21 3"),
        ["play"] = p => p.Path("M6 4l14 8-14 8z"),
        ["next"] = p => p.Path("M5 4l10 8-10 8zM19 5v14"),
        ["previous"] = p => p.Path("M19 20L9 12l10-8zM5 19V5"),
        ["home"] = p => p.Path("M3 9l9-7 9 7v11a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2zM9 22V12h6v10"),
        ["plus"] = p => p.Path("M12 5v14M5 12h14"),
        ["bolt"] = p => p.Path("M13 2L3 14h9l-1 8 10-12h-9l1-8z"),
        ["bookmark"] = p => p.Path("M19 21l-7-5-7 5V5a2 2 0 0 1 2-2h10a2 2 0 0 1 2 2z"),
        ["clip"] = p => p.Rect(2, 4, 20, 16, 2).Path("M7 4v16M17 4v16M2 9h5M2 15h5M17 9h5M17 15h5"),
        ["megaphone"] = p => p.Path("M3 11v2a1 1 0 0 0 1 1h3l5 4V6L7 10H4a1 1 0 0 0-1 1zM16 8a5 5 0 0 1 0 8M19 5a9 9 0 0 1 0 14"),
        ["pencil"] = p => p.Path("M12 20h9M16.5 3.5a2.12 2.12 0 0 1 3 3L7 19l-4 1 1-4L16.5 3.5z"),
        ["timer"] = p => p.Circle(12, 13, 8).Path("M12 9v4l2.5 2.5M9 2h6M12 2v3M19 6l1.5-1.5"),
        ["reset"] = p => p.Path("M3 12a9 9 0 1 0 2.64-6.36L3 8.3M3 3v5.3h5.3"),
    };

    public static IReadOnlyCollection<string> Names => Icons.Keys;

    public static IconPen? Draw(string name)
    {
        if (!Icons.TryGetValue(name, out var draw)) return null;
        var pen = new IconPen();
        draw(pen);
        return pen;
    }
}
