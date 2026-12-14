using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using EspDeck.Core.Actions;
using EspDeck.Core.Profiles;

namespace EspDeck.Core.Platform;

/// <summary>Clavier simulé avec SendInput.</summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsInputSimulator : IInputSimulator
{
    private const uint InputKeyboard = 1;
    private const uint KeyEventExtendedKey = 0x0001;
    private const uint KeyEventKeyUp = 0x0002;

    private const ushort VkShift = 0x10, VkControl = 0x11, VkMenu = 0x12, VkLWin = 0x5B;

    private static readonly Dictionary<string, ushort> NamedKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Space"] = 0x20, ["Enter"] = 0x0D, ["Tab"] = 0x09, ["Esc"] = 0x1B, ["Backspace"] = 0x08,
        ["Delete"] = 0x2E, ["Insert"] = 0x2D, ["Home"] = 0x24, ["End"] = 0x23,
        ["PageUp"] = 0x21, ["PageDown"] = 0x22, ["Up"] = 0x26, ["Down"] = 0x28,
        ["Left"] = 0x25, ["Right"] = 0x27, ["PrintScreen"] = 0x2C, ["Pause"] = 0x13,
    };

    // Touches du pavé de navigation : il faut le drapeau "touche étendue"
    private static readonly HashSet<ushort> ExtendedKeys = [0x2E, 0x2D, 0x24, 0x23, 0x21, 0x22, 0x26, 0x28, 0x25, 0x27, 0x2C, VkLWin];

    public void SendHotkey(Hotkey hotkey)
    {
        var modifiers = new List<ushort>();
        if (hotkey.Modifiers.HasFlag(KeyModifiers.Ctrl)) modifiers.Add(VkControl);
        if (hotkey.Modifiers.HasFlag(KeyModifiers.Shift)) modifiers.Add(VkShift);
        if (hotkey.Modifiers.HasFlag(KeyModifiers.Alt)) modifiers.Add(VkMenu);
        if (hotkey.Modifiers.HasFlag(KeyModifiers.Meta)) modifiers.Add(VkLWin);
        ushort key = KeyCode(hotkey.Key);

        var inputs = new List<Input>();
        foreach (var vk in modifiers) inputs.Add(Key(vk, up: false));
        inputs.Add(Key(key, up: false));
        inputs.Add(Key(key, up: true));
        for (int i = modifiers.Count - 1; i >= 0; i--) inputs.Add(Key(modifiers[i], up: true));
        Send(inputs);
    }

    public void SendMedia(MediaCommand command)
    {
        ushort vk = command switch
        {
            MediaCommand.PlayPause => 0xB3,
            MediaCommand.Next => 0xB0,
            MediaCommand.Previous => 0xB1,
            MediaCommand.VolumeUp => 0xAF,
            MediaCommand.VolumeDown => 0xAE,
            MediaCommand.Mute => 0xAD,
            _ => throw new ArgumentOutOfRangeException(nameof(command)),
        };
        Send([Key(vk, up: false), Key(vk, up: true)]);
    }

    /// <summary>Entrée sans effet : Windows autorise alors notre processus à changer la fenêtre active.</summary>
    internal static void SendNoOp() => Send([new Input()]);

    private static ushort KeyCode(string key)
    {
        if (key.Length == 1) return char.ToUpperInvariant(key[0]); // A-Z et 0-9 = code ASCII
        if (Hotkey.IsFunctionKey(key)) return (ushort)(0x70 + int.Parse(key[1..]) - 1);
        return NamedKeys.TryGetValue(key, out var vk) ? vk : throw new FormatException($"touche inconnue : {key}");
    }

    private static Input Key(ushort vk, bool up) => new()
    {
        Type = InputKeyboard,
        Data = new InputUnion
        {
            Keyboard = new KeyboardInput
            {
                VirtualKey = vk,
                Flags = (up ? KeyEventKeyUp : 0) | (ExtendedKeys.Contains(vk) ? KeyEventExtendedKey : 0),
            },
        },
    };

    private static void Send(List<Input> inputs)
    {
        var array = inputs.ToArray();
        uint sent = SendInput((uint)array.Length, array, Marshal.SizeOf<Input>());
        if (sent != array.Length)
            throw new InvalidOperationException($"SendInput a échoué (erreur {Marshal.GetLastPInvokeError()})");
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, Input[] inputs, int size);

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public InputUnion Data;
    }

    // L'union doit avoir la taille de MOUSEINPUT, sinon SendInput refuse la structure
    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MouseInput Mouse;
        [FieldOffset(0)] public KeyboardInput Keyboard;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int X, Y;
        public uint MouseData, Flags, Time;
        public IntPtr ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput
    {
        public ushort VirtualKey, ScanCode;
        public uint Flags, Time;
        public IntPtr ExtraInfo;
    }
}
