using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using EspDeck.Core.Icons;
using SkiaSharp;

namespace EspDeck.App;

/// <summary>Icônes du profil sous forme d'images Avalonia, gardées en mémoire.</summary>
public static class IconImages
{
    private static readonly Dictionary<(string, string?, DateTime), Bitmap?> Cache = [];

    /// <summary>Image de l'icône, ou null si elle est absente ou illisible.</summary>
    public static Bitmap? Get(string? iconRef, string? color = null)
    {
        if (string.IsNullOrWhiteSpace(iconRef)) return null;
        bool builtin = iconRef.StartsWith(IconRenderer.BuiltinPrefix, StringComparison.Ordinal);
        var key = (iconRef, builtin ? color : null, builtin ? default : File.GetLastWriteTimeUtc(iconRef));
        if (!Cache.TryGetValue(key, out var image)) Cache[key] = image = Create(iconRef, color);
        return image;
    }

    public static Bitmap ToImage(SKBitmap source) => new(
        source.ColorType == SKColorType.Bgra8888 ? PixelFormat.Bgra8888 : PixelFormat.Rgba8888, AlphaFormat.Premul,
        source.GetPixels(), new PixelSize(source.Width, source.Height), new Vector(96, 96), source.RowBytes);

    private static Bitmap? Create(string iconRef, string? color)
    {
        try
        {
            // Deux fois la taille sur l'appareil : net sur un écran haute densité
            using var source = IconRenderer.Render(iconRef, 160, color);
            return ToImage(source);
        }
        catch (Exception e) when (e is ArgumentException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
