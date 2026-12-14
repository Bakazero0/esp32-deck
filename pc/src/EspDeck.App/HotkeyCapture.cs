using Avalonia.Input;

namespace EspDeck.App;

/// <summary>Traduit une frappe en texte lisible par <see cref="Core.Actions.Hotkey.Parse"/>.</summary>
public static class HotkeyCapture
{
    private static readonly Dictionary<Key, string> NamedKeys = new()
    {
        [Key.Space] = "Space", [Key.Enter] = "Enter", [Key.Tab] = "Tab", [Key.Escape] = "Esc", [Key.Back] = "Backspace",
        [Key.Delete] = "Delete", [Key.Insert] = "Insert", [Key.Home] = "Home", [Key.End] = "End",
        [Key.PageUp] = "PageUp", [Key.PageDown] = "PageDown", [Key.Up] = "Up", [Key.Down] = "Down",
        [Key.Left] = "Left", [Key.Right] = "Right", [Key.PrintScreen] = "PrintScreen", [Key.Pause] = "Pause",
    };

    public static bool IsModifier(Key key) => key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift
        or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin;

    /// <summary>Null si la touche n'est pas prise en charge.</summary>
    public static string? ToText(Key key, KeyModifiers modifiers)
    {
        string? name = key switch
        {
            >= Key.A and <= Key.Z => key.ToString(),
            >= Key.D0 and <= Key.D9 => ((char)('0' + (key - Key.D0))).ToString(),
            >= Key.NumPad0 and <= Key.NumPad9 => ((char)('0' + (key - Key.NumPad0))).ToString(),
            >= Key.F1 and <= Key.F24 => key.ToString(),
            _ => NamedKeys.GetValueOrDefault(key),
        };
        return name is null ? null : Prefix(modifiers) + name;
    }

    public static string Prefix(KeyModifiers modifiers)
    {
        var text = "";
        if (modifiers.HasFlag(KeyModifiers.Control)) text += "Ctrl+";
        if (modifiers.HasFlag(KeyModifiers.Shift)) text += "Shift+";
        if (modifiers.HasFlag(KeyModifiers.Alt)) text += "Alt+";
        if (modifiers.HasFlag(KeyModifiers.Meta)) text += "Win+";
        return text;
    }
}
