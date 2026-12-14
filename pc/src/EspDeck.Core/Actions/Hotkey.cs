namespace EspDeck.Core.Actions;

[Flags]
public enum KeyModifiers { None = 0, Ctrl = 1, Shift = 2, Alt = 4, Meta = 8 }

/// <summary>Raccourci indépendant de la plateforme : modificateurs + une touche nommée.</summary>
public sealed record Hotkey(KeyModifiers Modifiers, string Key)
{
    private static readonly HashSet<string> NamedKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "Space", "Enter", "Tab", "Esc", "Backspace", "Delete", "Insert", "Home", "End",
        "PageUp", "PageDown", "Up", "Down", "Left", "Right", "PrintScreen", "Pause",
    };

    /// <summary>Lit "Ctrl+Shift+F1", "Win+D", "Alt+Tab"… ("Win" et "Cmd" désignent la même touche).</summary>
    public static Hotkey Parse(string text)
    {
        var parts = text.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) throw new FormatException("raccourci vide");

        var modifiers = KeyModifiers.None;
        foreach (var part in parts[..^1])
        {
            modifiers |= part.ToLowerInvariant() switch
            {
                "ctrl" or "control" => KeyModifiers.Ctrl,
                "shift" => KeyModifiers.Shift,
                "alt" or "option" => KeyModifiers.Alt,
                "win" or "cmd" or "meta" or "super" => KeyModifiers.Meta,
                _ => throw new FormatException($"modificateur inconnu : {part}"),
            };
        }

        var key = parts[^1];
        bool valid = key.Length == 1 && char.IsLetterOrDigit(key[0])
                     || IsFunctionKey(key)
                     || NamedKeys.Contains(key);
        if (!valid) throw new FormatException($"touche inconnue : {key}");
        return new Hotkey(modifiers, key.Length == 1 ? key.ToUpperInvariant() : key);
    }

    public static bool IsFunctionKey(string key) =>
        key.Length is 2 or 3 && (key[0] == 'F' || key[0] == 'f')
        && int.TryParse(key[1..], out int n) && n is >= 1 and <= 24;
}
