namespace EspDeck.Core.Protocol;

/// <summary>
/// Encodage des trames : [type][seq][payload][crc16 LE], encodé en COBS et terminé par 0x00.
/// </summary>
public static class FrameCodec
{
    public const int MaxChunk = 4000;

    public static byte[] Encode(FrameType type, byte seq, ReadOnlySpan<byte> payload)
    {
        var body = new byte[payload.Length + 4];
        body[0] = (byte)type;
        body[1] = seq;
        payload.CopyTo(body.AsSpan(2));
        ushort crc = Crc16(body.AsSpan(0, payload.Length + 2));
        body[^2] = (byte)crc;
        body[^1] = (byte)(crc >> 8);

        var encoded = CobsEncode(body);
        var frame = new byte[encoded.Length + 1];
        encoded.CopyTo(frame, 0);
        return frame; // dernier octet = 0x00
    }

    /// <summary>Décode une trame reçue (sans le 0x00 final). Renvoie null si elle est invalide.</summary>
    public static Frame? Decode(ReadOnlySpan<byte> raw)
    {
        var body = CobsDecode(raw);
        if (body is null || body.Length < 4) return null;
        ushort crc = (ushort)(body[^2] | body[^1] << 8);
        if (Crc16(body.AsSpan(0, body.Length - 2)) != crc) return null;
        return new Frame((FrameType)body[0], body[1], body[2..^2]);
    }

    /// <summary>CRC-16/CCITT-FALSE.</summary>
    public static ushort Crc16(ReadOnlySpan<byte> data)
    {
        ushort crc = 0xFFFF;
        foreach (byte b in data)
        {
            crc ^= (ushort)(b << 8);
            for (int i = 0; i < 8; i++)
                crc = (crc & 0x8000) != 0 ? (ushort)((crc << 1) ^ 0x1021) : (ushort)(crc << 1);
        }
        return crc;
    }

    public static byte[] CobsEncode(ReadOnlySpan<byte> data)
    {
        var output = new List<byte>(data.Length + data.Length / 254 + 2);
        int codeIndex = output.Count;
        output.Add(0);
        byte code = 1;
        foreach (byte b in data)
        {
            if (b == 0)
            {
                output[codeIndex] = code;
                codeIndex = output.Count;
                output.Add(0);
                code = 1;
                continue;
            }
            output.Add(b);
            if (++code == 0xFF)
            {
                output[codeIndex] = code;
                codeIndex = output.Count;
                output.Add(0);
                code = 1;
            }
        }
        output[codeIndex] = code;
        return output.ToArray();
    }

    public static byte[]? CobsDecode(ReadOnlySpan<byte> data)
    {
        var output = new List<byte>(data.Length);
        int i = 0;
        while (i < data.Length)
        {
            byte code = data[i++];
            if (code == 0) return null;
            for (int k = 1; k < code; k++)
            {
                if (i >= data.Length) return null;
                output.Add(data[i++]);
            }
            if (code != 0xFF && i < data.Length) output.Add(0);
        }
        return output.ToArray();
    }
}
