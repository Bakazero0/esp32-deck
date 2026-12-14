namespace EspDeck.Core.Profiles;

/// <summary>Profil créé au premier lancement, repris de la maquette.</summary>
public static class DefaultProfile
{
    public static Profile Create() => new()
    {
        Name = "Stream",
        Grid = "4x3",
        StartPage = "stream",
        Pages =
        [
            new PageDef
            {
                Id = "stream", Name = "Stream",
                Buttons =
                [
                    // Scènes et micro : à remplacer par des commandes OBS, une fois OBS connecté
                    Button(0, "jeu", "Jeu", "game", new HotkeyAction("Ctrl+Shift+F1")),
                    Button(1, "cam", "Caméra", "camera", new HotkeyAction("Ctrl+Shift+F2")),
                    Button(2, "pause", "Pause", "pause", new HotkeyAction("Ctrl+Shift+F3")),
                    Button(3, "mic", "Micro", "mic", new HotkeyAction("Ctrl+Shift+M")),
                    Button(4, "rec", "Rec", "rec", new ObsAction(ObsCommand.Record)),
                    Button(5, "live", "Live", "live", new ObsAction(ObsCommand.Stream)),
                    Button(6, "discord", "Discord", "chat",
                        new LaunchAction(@"%LOCALAPPDATA%\Discord\Discord.exe", FocusIfRunning: true)),
                    Button(7, "music", "Musique", "music", new MediaAction(MediaCommand.PlayPause)),
                    Button(8, "voldown", "Vol −", "volume-down", new MediaAction(MediaCommand.VolumeDown)),
                    Button(9, "volup", "Vol +", "volume-up", new MediaAction(MediaCommand.VolumeUp)),
                    Button(10, "vcam", "Cam virtuelle", "camera", new ObsAction(ObsCommand.VirtualCam)),
                    new ButtonDef { Pos = 11, Id = "apps", Label = "Apps", Icon = "builtin:folder", Nav = "apps" },
                ],
            },
            new PageDef
            {
                Id = "apps", Name = "Apps", Parent = "stream",
                Buttons =
                [
                    Button(1, "browser", "Navigateur", "globe", new OpenUrlAction("https://www.google.com")),
                    Button(2, "explorer", "Explorateur", "folder", new LaunchAction("explorer.exe")),
                    Button(3, "calc", "Calculatrice", "calculator", new LaunchAction("calc.exe")),
                    Button(4, "settings", "Paramètres", "sliders", new OpenUrlAction("ms-settings:")),
                ],
            },
            new PageDef
            {
                Id = "bureau", Name = "Bureau",
                Buttons =
                [
                    Button(0, "lock", "Verrouiller", "lock",
                        new LaunchAction("rundll32.exe", "user32.dll,LockWorkStation")),
                    Button(1, "capture", "Capture", "camera-photo", new HotkeyAction("Win+Shift+S")),
                    Button(2, "desktop", "Bureau", "monitor", new HotkeyAction("Win+D")),
                    Button(3, "mute", "Muet", "volume-mute", new MediaAction(MediaCommand.Mute)),
                ],
            },
        ],
    };

    private static ButtonDef Button(int pos, string id, string label, string icon, DeckAction? action) =>
        new() { Pos = pos, Id = id, Label = label, Icon = "builtin:" + icon, Action = action };
}
