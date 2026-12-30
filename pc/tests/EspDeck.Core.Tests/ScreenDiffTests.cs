using EspDeck.Core.Web;
using SkiaSharp;

namespace EspDeck.Core.Tests;

public sealed class ScreenDiffTests
{
    /// <summary>Une longue page dont chaque ligne est différente, vue à partir de la ligne <paramref name="top"/>, avec un bandeau fixe en haut.</summary>
    private static Screen View(int top, int header = 0, int width = 480, int height = 480)
    {
        var bitmap = new SKBitmap(width, height);
        for (int y = 0; y < height; y++)
        {
            int line = y < header ? -1 - y : top + y;
            for (int x = 0; x < width; x++)
            {
                byte v = (byte)((line * 31 + x * 7 + (line * x % 13)) & 0xFF);
                bitmap.SetPixel(x, y, new SKColor(v, (byte)(line & 0xFF), (byte)(line >> 8)));
            }
        }
        return new Screen(bitmap);
    }

    [Fact]
    public void FirstImageIsSentWhole()
    {
        using var next = View(0);
        Assert.True(ScreenDiff.Compute(null, next).Full);
    }

    [Fact]
    public void ScrollingSendsOnlyTheNewStrip()
    {
        using var before = View(100);
        using var after = View(140); // la page est descendue de 40 lignes
        var update = ScreenDiff.Compute(before, after);
        Assert.False(update.Full);
        Assert.Equal(40, update.Shift);
        Assert.Equal([(432, 48)], update.Bands); // les 40 dernières lignes, alignées sur 16
    }

    [Fact]
    public void ScrollingUpSendsTheTop()
    {
        using var before = View(200);
        using var after = View(170);
        var update = ScreenDiff.Compute(before, after);
        Assert.Equal(-30, update.Shift);
        Assert.Equal([(0, 32)], update.Bands);
    }

    [Fact]
    public void FixedHeaderIsRepainted()
    {
        using var before = View(300, header: 56);
        using var after = View(340, header: 56);
        var update = ScreenDiff.Compute(before, after);
        Assert.Equal(40, update.Shift);
        Assert.Equal(2, update.Bands.Count);
        Assert.Equal((0, 64), update.Bands[0]);   // le bandeau, remis à sa place
        Assert.Equal((432, 48), update.Bands[1]); // le bas, nouveau
    }

    [Fact]
    public void SameImageSendsNothing_AndAJumpSendsEverything()
    {
        using var a = View(0);
        using var b = View(0);
        Assert.True(ScreenDiff.Compute(a, b).IsEmpty);
        using var far = View(5000);
        Assert.True(ScreenDiff.Compute(a, far).Full);
    }

    [Fact]
    public void TheMessageDecodesBackToTheBands()
    {
        using var before = View(100);
        using var after = View(140);
        var update = ScreenDiff.Compute(before, after);
        var message = ScreenDiff.Encode(after, update, 70);
        Assert.Equal((byte)'W', message[0]);
        Assert.Equal((byte)'2', message[1]);
        Assert.Equal(40, BitConverter.ToInt16(message, 2));
        Assert.Equal(1, message[4]);
        Assert.Equal(432, BitConverter.ToUInt16(message, 5));
        Assert.Equal(48, BitConverter.ToUInt16(message, 7));
        var length = BitConverter.ToInt32(message, 9);
        Assert.Equal(message.Length - 13, length);
        using var strip = SKBitmap.Decode(message.AsSpan(13).ToArray());
        Assert.Equal(480, strip.Width);
        Assert.Equal(48, strip.Height);
        Assert.Equal(0xFF, ScreenDiff.Encode(after, new ScreenUpdate(true, 0, []), 70)[0]); // image complète : un JPEG
    }
}
