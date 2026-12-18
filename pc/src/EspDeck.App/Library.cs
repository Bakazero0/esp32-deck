using Avalonia.Media.Imaging;
using EspDeck.Core.Profiles;

namespace EspDeck.App;

/// <summary>Modèle de touche proposé dans la bibliothèque d'actions.</summary>
public sealed record LibraryItem(string Name, string Icon, string Label, DeckAction? Action, bool IsFolder = false)
{
    public Bitmap? Image => IconImages.Get(Icon);
}

public sealed record LibraryGroup(string Name, IReadOnlyList<LibraryItem> Items);

public static class Library
{
    public static IReadOnlyList<LibraryGroup> Groups { get; } =
    [
        new("Système",
        [
            new("Raccourci clavier", "builtin:keyboard", "Raccourci", new HotkeyAction("")),
            new("Lancer un programme", "builtin:launch", "Programme", new LaunchAction("", FocusIfRunning: true)),
            new("Ouvrir une adresse", "builtin:globe", "Site web", new OpenUrlAction("")),
            new("Plusieurs actions", "builtin:bolt", "Macro", new MultiAction([])),
        ]),
        new("Multimédia",
        [
            Media("Lecture / pause", "play", "Lecture", MediaCommand.PlayPause),
            Media("Morceau suivant", "next", "Suivant", MediaCommand.Next),
            Media("Morceau précédent", "previous", "Précédent", MediaCommand.Previous),
            Media("Volume +", "volume-up", "Vol +", MediaCommand.VolumeUp),
            Media("Volume −", "volume-down", "Vol −", MediaCommand.VolumeDown),
            Media("Couper le son", "volume-mute", "Muet", MediaCommand.Mute),
        ]),
        new("Volume d'une application",
        [
            new("Monter le volume", "builtin:volume-up", "Appli +", new AppVolumeAction(VolumeCommand.Up, "")),
            new("Baisser le volume", "builtin:volume-down", "Appli −", new AppVolumeAction(VolumeCommand.Down, "")),
            new("Couper le son de l'appli", "builtin:volume-mute", "Appli", new AppVolumeAction(VolumeCommand.Mute, "")),
        ]),
        new("OBS",
        [
            Obs("Changer de scène", "monitor", "Scène", ObsCommand.Scene),
            Obs("Couper une source audio", "mic", "Source", ObsCommand.Mute),
            Obs("Enregistrement", "rec", "Rec", ObsCommand.Record),
            Obs("Pause de l'enregistrement", "pause", "Pause", ObsCommand.RecordPause),
            Obs("Direct", "live", "Live", ObsCommand.Stream),
            Obs("Caméra virtuelle", "camera", "Caméra", ObsCommand.VirtualCam),
        ]),
        new("Twitch",
        [
            new("Marqueur", "builtin:bookmark", "Marqueur", new TwitchAction(TwitchCommand.Marker)),
            new("Clip", "builtin:clip", "Clip", new TwitchAction(TwitchCommand.Clip)),
            new("Message dans le chat", "builtin:chat", "Chat", new TwitchAction(TwitchCommand.Chat)),
            new("Pub", "builtin:megaphone", "Pub", new TwitchAction(TwitchCommand.Ad, Seconds: 60)),
            new("Titre et catégorie", "builtin:pencil", "Titre", new TwitchAction(TwitchCommand.Channel)),
        ]),
        new("Minuteur",
        [
            Timer("Démarrer / pause", "timer", TimerCommand.StartPause),
            Timer("Ajouter 5 min", "plus", TimerCommand.Add, 5),
            Timer("Ajouter 10 min", "plus", TimerCommand.Add, 10),
            Timer("Ajouter 15 min", "plus", TimerCommand.Add, 15),
            Timer("Ajouter 30 min", "plus", TimerCommand.Add, 30),
            Timer("Régler à 5 min", "timer", TimerCommand.Set, 5),
            Timer("Remettre à zéro", "reset", TimerCommand.Reset),
        ]),
        new("Navigation", [new("Dossier", "builtin:folder", ProfileEditing.DefaultFolderName, null, IsFolder: true)]),
    ];

    private static LibraryItem Obs(string name, string icon, string label, ObsCommand command) =>
        new(name, "builtin:" + icon, label, new ObsAction(command));

    private static LibraryItem Timer(string name, string icon, TimerCommand command, int minutes = 0)
    {
        var action = new TimerAction(command, minutes);
        return new(name, "builtin:" + icon, ActionSlot.TimerLabel(action), action);
    }

    private static LibraryItem Media(string name, string icon, string label, MediaCommand command) =>
        new(name, "builtin:" + icon, label, new MediaAction(command));
}
