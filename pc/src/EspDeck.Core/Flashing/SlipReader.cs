namespace EspDeck.Core.Flashing;

/// <summary>Trames SLIP : délimitées par 0xC0, avec 0xC0 et 0xDB remplacés à l'intérieur.</summary>
internal sealed class SlipReader(IFlashPort port)
{
    private const byte End = 0xC0, Escape = 0xDB, EscapedEnd = 0xDC, EscapedEscape = 0xDD;

    private readonly byte[] _buffer = new byte[65536];
    private readonly List<byte> _frame = new(8192);
    private int _position, _count;
    private bool _inside, _escaped;

    public static byte[] Encode(ReadOnlySpan<byte> data)
    {
        var output = new List<byte>(data.Length + 64) { End };
        foreach (byte b in data)
        {
            if (b == End) output.AddRange([Escape, EscapedEnd]);
            else if (b == Escape) output.AddRange([Escape, EscapedEscape]);
            else output.Add(b);
        }
        output.Add(End);
        return output.ToArray();
    }

    /// <summary>Trame suivante, ou null si elle n'arrive pas dans le délai.</summary>
    public byte[]? Read(int timeoutMs)
    {
        long deadline = Environment.TickCount64 + timeoutMs;
        while (true)
        {
            while (_position < _count)
            {
                byte b = _buffer[_position++];
                if (b == End)
                {
                    if (_inside && _frame.Count > 0)
                    {
                        var frame = _frame.ToArray();
                        _frame.Clear();
                        _inside = false;
                        return frame;
                    }
                    _inside = true;
                }
                else if (_inside)
                {
                    if (_escaped) b = b == EscapedEnd ? End : b == EscapedEscape ? Escape : b;
                    else if (b == Escape)
                    {
                        _escaped = true;
                        continue;
                    }
                    _escaped = false;
                    _frame.Add(b);
                }
            }
            long left = deadline - Environment.TickCount64;
            if (left <= 0) return null;
            _position = 0;
            _count = port.Read(_buffer, (int)left);
        }
    }

    public void Clear()
    {
        _position = _count = 0;
        _frame.Clear();
        _inside = _escaped = false;
    }
}
