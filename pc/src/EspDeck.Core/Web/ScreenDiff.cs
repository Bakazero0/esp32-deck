using System.Buffers.Binary;
using SkiaSharp;

namespace EspDeck.Core.Web;

/// <summary>Image de la page telle qu'elle est (ou sera) sur l'écran, avec une empreinte par ligne de pixels.</summary>
public sealed class Screen : IDisposable
{
    public SKBitmap Bitmap { get; }
    public ulong[] Rows { get; }

    public Screen(SKBitmap bitmap)
    {
        Bitmap = bitmap;
        Rows = new ulong[bitmap.Height];
        var bytes = bitmap.GetPixelSpan();
        int stride = bitmap.RowBytes;
        for (int y = 0; y < bitmap.Height; y++) Rows[y] = Hash(bytes.Slice(y * stride, bitmap.Width * bitmap.BytesPerPixel));
    }

    /// <summary>Image venue du navigateur (PNG ou JPEG).</summary>
    public static Screen? Decode(byte[] data)
    {
        var bitmap = SKBitmap.Decode(data);
        return bitmap is null ? null : new Screen(bitmap);
    }

    // FNV-1a sur des mots de 64 bits : assez rapide pour 480 lignes à chaque image
    private static ulong Hash(ReadOnlySpan<byte> row)
    {
        ulong h = 14695981039346656037;
        var words = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, ulong>(row);
        foreach (var w in words) h = (h ^ w) * 1099511628211;
        for (int i = words.Length * 8; i < row.Length; i++) h = (h ^ row[i]) * 1099511628211;
        return h;
    }

    public void Dispose() => Bitmap.Dispose();
}

/// <summary>Ce qu'il faut envoyer pour passer de l'image affichée à la nouvelle.</summary>
/// <param name="Shift">Lignes dont le contenu monte (positif : la page est descendue).</param>
/// <param name="Bands">Bandes à renvoyer (début, hauteur), en lignes de l'écran.</param>
public sealed record ScreenUpdate(bool Full, int Shift, IReadOnlyList<(int Y, int Height)> Bands)
{
    public bool IsEmpty => !Full && Shift == 0 && Bands.Count == 0;
    public int SentRows => Full ? int.MaxValue : Bands.Sum(b => b.Height);
}

public static class ScreenDiff
{
    /// <summary>Les bandes commencent et finissent sur un multiple de 16 lignes (blocs du JPEG).</summary>
    public const int Align = 16;

    /// <summary>Au-delà de cette part de l'écran à renvoyer, une image complète coûte à peu près autant.</summary>
    public const double FullAbove = 0.7;

    public const int MaxBands = 8;

    public static ScreenUpdate Compute(Screen? shown, Screen next)
    {
        int height = next.Rows.Length;
        if (shown is null || shown.Rows.Length != height || shown.Bitmap.Width != next.Bitmap.Width)
            return new ScreenUpdate(true, 0, []);

        int shift = FindShift(shown.Rows, next.Rows);
        var changed = new bool[height];
        for (int y = 0; y < height; y++)
        {
            int from = y + shift;
            changed[y] = from < 0 || from >= height || shown.Rows[from] != next.Rows[y];
        }

        var bands = new List<(int Y, int Height)>();
        int start = -1;
        for (int y = 0; y <= height; y++)
        {
            bool c = y < height && changed[y];
            if (c && start < 0) start = y;
            if (!c && start >= 0)
            {
                int y0 = start / Align * Align, y1 = Math.Min(height, (y + Align - 1) / Align * Align);
                // Bandes proches ou qui se touchent une fois alignées : une seule
                if (bands.Count > 0 && y0 <= bands[^1].Y + bands[^1].Height + Align)
                    bands[^1] = (bands[^1].Y, y1 - bands[^1].Y);
                else
                    bands.Add((y0, y1 - y0));
                start = -1;
            }
        }
        if (bands.Count > MaxBands || bands.Sum(b => b.Height) > height * FullAbove) return new ScreenUpdate(true, 0, []);
        return new ScreenUpdate(false, shift, bands);
    }

    /// <summary>
    /// Décalage vertical le plus probable : chaque ligne qui n'existe qu'une fois dans l'ancienne image
    /// « vote » pour l'écart entre sa place d'avant et sa place maintenant. Les lignes unies (fond) ne votent pas.
    /// </summary>
    public static int FindShift(ulong[] before, ulong[] after)
    {
        var where = new Dictionary<ulong, int>(before.Length);
        for (int y = 0; y < before.Length; y++) where[before[y]] = where.ContainsKey(before[y]) ? -1 : y;
        var votes = new Dictionary<int, int>();
        for (int y = 0; y < after.Length; y++)
        {
            if (!where.TryGetValue(after[y], out var old) || old < 0) continue;
            int shift = old - y;
            votes[shift] = votes.GetValueOrDefault(shift) + 1;
        }
        if (votes.Count == 0) return 0;
        var best = votes.MaxBy(v => (v.Value, v.Key == 0 ? 1 : 0)); // à égalité, pas de décalage
        return best.Value >= 16 ? best.Key : 0;
    }

    /// <summary>
    /// Message pour la carte : un JPEG si l'image est complète, sinon « W2 », le décalage, les bandes et leurs JPEG.
    /// </summary>
    public static byte[] Encode(Screen next, ScreenUpdate update, int quality)
    {
        if (update.Full) return Jpeg(next.Bitmap, new SKRectI(0, 0, next.Bitmap.Width, next.Bitmap.Height), quality);

        var parts = update.Bands.Select(b => Jpeg(next.Bitmap, new SKRectI(0, b.Y, next.Bitmap.Width, b.Y + b.Height), quality)).ToList();
        var message = new byte[5 + parts.Count * 8 + parts.Sum(p => p.Length)];
        message[0] = (byte)'W';
        message[1] = (byte)'2';
        BinaryPrimitives.WriteInt16LittleEndian(message.AsSpan(2), (short)update.Shift);
        message[4] = (byte)parts.Count;
        int pos = 5 + parts.Count * 8;
        for (int i = 0; i < parts.Count; i++)
        {
            var entry = message.AsSpan(5 + i * 8);
            BinaryPrimitives.WriteUInt16LittleEndian(entry, (ushort)update.Bands[i].Y);
            BinaryPrimitives.WriteUInt16LittleEndian(entry[2..], (ushort)update.Bands[i].Height);
            BinaryPrimitives.WriteUInt32LittleEndian(entry[4..], (uint)parts[i].Length);
            parts[i].CopyTo(message, pos);
            pos += parts[i].Length;
        }
        return message;
    }

    private static byte[] Jpeg(SKBitmap source, SKRectI area, int quality)
    {
        using var part = new SKBitmap();
        if (!source.ExtractSubset(part, area)) throw new InvalidOperationException("bande hors de l'image");
        using var image = SKImage.FromBitmap(part);
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, quality);
        return data.ToArray();
    }
}
