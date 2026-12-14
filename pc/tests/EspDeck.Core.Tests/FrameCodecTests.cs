using System.Text;
using EspDeck.Core.Protocol;

namespace EspDeck.Core.Tests;

public class FrameCodecTests
{
    [Fact]
    public void Crc16_MatchesCcittFalseCheckValue()
    {
        Assert.Equal(0x29B1, FrameCodec.Crc16("123456789"u8));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(253)]
    [InlineData(254)]
    [InlineData(255)]
    [InlineData(4004)]
    public void Cobs_RoundTripsAndNeverContainsZero(int length)
    {
        var data = new byte[length];
        new Random(length).NextBytes(data);
        for (int i = 0; i < length; i += 7) data[i] = 0;

        var encoded = FrameCodec.CobsEncode(data);

        Assert.DoesNotContain((byte)0, encoded);
        Assert.Equal(data, FrameCodec.CobsDecode(encoded));
    }

    [Fact]
    public void Frame_RoundTrips()
    {
        var payload = Encoding.UTF8.GetBytes("{\"btn\":\"mic\",\"label\":\"Micro coupé\"}");

        var encoded = FrameCodec.Encode(FrameType.SetState, 42, payload);
        var frame = FrameCodec.Decode(encoded.AsSpan(0, encoded.Length - 1));

        Assert.Equal(0, encoded[^1]);
        Assert.NotNull(frame);
        Assert.Equal(FrameType.SetState, frame.Value.Type);
        Assert.Equal(42, frame.Value.Seq);
        Assert.Equal(payload, frame.Value.Payload);
    }

    [Fact]
    public void Decode_RejectsCorruptedFrame()
    {
        var encoded = FrameCodec.Encode(FrameType.Ping, 1, []);
        encoded[2] ^= 0x10;

        Assert.Null(FrameCodec.Decode(encoded.AsSpan(0, encoded.Length - 1)));
    }
}
