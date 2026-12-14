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
        new("OBS",
        [
            Obs("Changer de scène", "monitor", "Scène", ObsCommand.Scene),
            Obs("Couper une source audio", "mic", "Source", ObsCommand.Mute),
            Obs("Enregistrement", "rec", "Rec", ObsCommand.Record),
            Obs("Pause de l'enregistrement", "pause", "Pause", ObsCommand.RecordPause),
            Obs("Direct", "live", "Live", ObsCommand.Stream),
            Obs("Caméra virtuelle", "camera", "Caméra", ObsCommand.VirtualCam),
        ]),
        new("Navigation", [new("Dossier", "builtin:folder", ProfileEditing.DefaultFolderName, null, IsFolder: true)]),
    ];

    private static LibraryItem Obs(string name, string icon, string label, ObsCommand command) =>
        new(name, "builtin:" + icon, label, new ObsAction(command));

    private static LibraryItem Media(string name, string icon, string label, MediaCommand command) =>
        new(name, "builtin:" + icon, label, new MediaAction(command));
}
