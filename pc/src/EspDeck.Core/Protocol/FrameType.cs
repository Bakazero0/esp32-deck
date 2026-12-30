namespace EspDeck.Core.Protocol;

/// <summary>Types de messages du protocole série v1 (voir docs/protocole.md).</summary>
public enum FrameType : byte
{
    // PC -> appareil
    Hello = 0x01,
    Ping = 0x02,
    Diag = 0x03,
    FileBegin = 0x10,
    FileChunk = 0x11,
    FileEnd = 0x12,
    FileDelete = 0x13,
    FileList = 0x14,
    Reload = 0x15,
    SetState = 0x20,
    SetBrightness = 0x21,
    ShowPage = 0x22,
    SetStats = 0x23,
    SetClock = 0x24,
    OtaBegin = 0x30,
    OtaChunk = 0x31,
    OtaEnd = 0x32,
    OtaAbort = 0x33,
    WebShow = 0x40,
    WebFrame = 0x41,

    // appareil -> PC
    Info = 0x81,
    Pong = 0x82,
    Ack = 0x83,
    Files = 0x84,
    DiagInfo = 0x85,
    Button = 0x90,
    Page = 0x91,
    WebEvent = 0x92,
    Log = 0x9F,
}

public readonly record struct Frame(FrameType Type, byte Seq, byte[] Payload)
{
    /// <summary>Messages envoyés spontanément par l'appareil (pas des réponses).</summary>
    public bool IsEvent => (byte)Type >= (byte)FrameType.Button;
}
