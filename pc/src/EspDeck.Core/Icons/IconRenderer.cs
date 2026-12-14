using System.Buffers.Binary;
using SkiaSharp;

namespace EspDeck.Core.Icons;

/// <summary>Dessine les icônes et les convertit au format DKI1 de l'appareil (RGB565 + alpha).</summary>
public static class IconRenderer
{
    public const string BuiltinPrefix = "builtin:";
    public const string DefaultColor = "#e6e8eb";

    /// <summary>Taille des icônes sur l'appareil selon la grille.</summary>
    public static int SizeForGrid(int columns) => columns == 3 ? 80 : 64;

    public static byte[] RenderDki(string iconRef, int size, string? color = null)
    {
        using var bitmap = Render(iconRef, size, color);
        return ToDki(bitmap);
    }

    public static SKBitmap Render(string iconRef, int size, string? color = null)
    {
        var bitmap = new SKBitmap(new SKImageInfo(size, size, SKColorType.Rgba8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Transparent);

        if (iconRef.StartsWith(BuiltinPrefix, StringComparison.Ordinal))
            DrawBuiltin(canvas, iconRef[BuiltinPrefix.Length..], size, SKColor.Parse(color ?? DefaultColor));
        else
            DrawImageFile(canvas, iconRef, size);

        return bitmap;
    }

    /// <summary>
    /// Recadre une icône faite d'un petit logo sur un grand fond uni (applications du Microsoft Store)
    /// et en arrondit les coins. Renvoie null si l'icône n'est pas de ce type.
    /// </summary>
    public static SKBitmap? CropPlate(SKBitmap icon)
    {
        int w = icon.Width, h = icon.Height;
        var plate = icon.GetPixel(0, 0);
        if (plate.Alpha < 255 || icon.GetPixel(w - 1, 0) != plate || icon.GetPixel(0, h - 1) != plate
            || icon.GetPixel(w - 1, h - 1) != plate) return null;

        int left = w, top = h, right = -1, bottom = -1;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                if (icon.GetPixel(x, y) == plate) continue;
                (left, right) = (Math.Min(left, x), Math.Max(right, x));
                (top, bottom) = (Math.Min(top, y), Math.Max(bottom, y));
            }
        if (right < 0) return null;

        // Logo aux deux tiers de la largeur, sans jamais dépasser l'icône d'origine
        float logo = Math.Max(right - left, bottom - top) + 1;
        float side = Math.Min(logo * 1.5f, Math.Min(w, h));
        float x0 = Math.Clamp((left + right + 1 - side) / 2, 0, w - side);
        float y0 = Math.Clamp((top + bottom + 1 - side) / 2, 0, h - side);

        const int size = 256;
        var result = new SKBitmap(new SKImageInfo(size, size, SKColorType.Rgba8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(result);
        canvas.Clear(SKColors.Transparent);
        using var clip = new SKRoundRect(SKRect.Create(0, 0, size, size), size * 0.2f);
        canvas.ClipRoundRect(clip, antialias: true);
        using var image = SKImage.FromBitmap(icon);
        canvas.DrawImage(image, SKRect.Create(x0, y0, side, side), SKRect.Create(0, 0, size, size),
            new SKSamplingOptions(SKCubicResampler.Mitchell));
        return result;
    }

    private static void DrawBuiltin(SKCanvas canvas, string name, int size, SKColor color)
    {
        var pen = BuiltinIcons.Draw(name) ?? throw new ArgumentException($"icône inconnue : {name}");
        using (pen.Stroke)
        using (pen.Fill)
        {
            float glyph = size * 0.66f;
            canvas.Translate((size - glyph) / 2, (size - glyph) / 2);
            canvas.Scale(glyph / 24f);

            using var stroke = new SKPaint
            {
                IsAntialias = true, Color = color, Style = SKPaintStyle.Stroke,
                StrokeWidth = 1.8f, StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round,
            };
            using var fill = new SKPaint { IsAntialias = true, Color = color, Style = SKPaintStyle.Fill };
            canvas.DrawPath(pen.Stroke, stroke);
            canvas.DrawPath(pen.Fill, fill);
        }
    }

    private static void DrawImageFile(SKCanvas canvas, string path, int size)
    {
        using var source = SKBitmap.Decode(path) ?? throw new InvalidDataException($"image illisible : {path}");
        float scale = Math.Min((float)size / source.Width, (float)size / source.Height);
        float w = source.Width * scale, h = source.Height * scale;
        var dest = SKRect.Create((size - w) / 2, (size - h) / 2, w, h);
        using var image = SKImage.FromBitmap(source);
        canvas.DrawImage(image, dest, new SKSamplingOptions(SKCubicResampler.Mitchell));
    }

    /// <summary>En-tête "DKI1", largeur, hauteur, format 1, puis RGB565 LE + alpha par pixel.</summary>
    public static byte[] ToDki(SKBitmap bitmap)
    {
        if (bitmap.ColorType != SKColorType.Rgba8888) throw new ArgumentException("bitmap RGBA 8888 attendu");
        int w = bitmap.Width, h = bitmap.Height;
        var output = new byte[12 + w * h * 3];
        "DKI1"u8.CopyTo(output);
        BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(4), (ushort)w);
        BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(6), (ushort)h);
        output[8] = 1;

        var pixels = bitmap.GetPixelSpan();
        bool premultiplied = bitmap.AlphaType == SKAlphaType.Premul;
        int o = 12;
        for (int i = 0; i < pixels.Length; i += 4)
        {
            int r = pixels[i], g = pixels[i + 1], b = pixels[i + 2], a = pixels[i + 3];
            if (premultiplied && a is > 0 and < 255)
            {
                r = Math.Min(255, r * 255 / a);
                g = Math.Min(255, g * 255 / a);
                b = Math.Min(255, b * 255 / a);
            }
            ushort rgb565 = (ushort)((r >> 3) << 11 | (g >> 2) << 5 | b >> 3);
            output[o++] = (byte)rgb565;
            output[o++] = (byte)(rgb565 >> 8);
            output[o++] = (byte)a;
        }
        return output;
    }
}
