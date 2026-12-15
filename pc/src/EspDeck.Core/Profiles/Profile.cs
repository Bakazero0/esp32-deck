using System.Text.Json.Serialization;

namespace EspDeck.Core.Profiles;

/// <summary>
/// Profil complet côté PC : apparence des touches (envoyée à l'appareil) et actions
/// (qui restent sur le PC).
/// </summary>
public sealed class Profile
{
    public string Name { get; set; } = "Profil";
    public string Grid { get; set; } = "4x3"; // "4x3" ou "3x3"
    public int Brightness { get; set; } = 70;
    public string StartPage { get; set; } = "";
    public List<PageDef> Pages { get; set; } = [];

    [JsonIgnore] public int Columns => Grid == "3x3" ? 3 : 4;
    [JsonIgnore] public int Rows => 3;

    public ButtonDef? FindButton(string pageId, string buttonId) =>
        Pages.FirstOrDefault(p => p.Id == pageId)?.Buttons.FirstOrDefault(b => b.Id == buttonId);
}

public sealed class PageDef
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Parent { get; set; }
    public List<ButtonDef> Buttons { get; set; } = [];

    /// <summary>Statistiques affichées, dans l'ordre (voir <c>StatsBoard</c>). Une page qui en a n'a pas de touches.</summary>
    public List<string>? Stats { get; set; }

    [JsonIgnore] public bool IsStats => Stats is not null;
}

public sealed class ButtonDef
{
    public int Pos { get; set; }
    public string Id { get; set; } = "";
    public string Label { get; set; } = "";

    /// <summary>"builtin:mic" ou chemin d'une image (PNG, JPG…).</summary>
    public string? Icon { get; set; }

    /// <summary>Couleur des icônes intégrées, "#rrggbb".</summary>
    public string? IconColor { get; set; }

    /// <summary>Page ouverte sur l'appareil (dossier) ; dans ce cas pas d'action PC.</summary>
    public string? Nav { get; set; }

    public DeckAction? Action { get; set; }
}

[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(HotkeyAction), "hotkey")]
[JsonDerivedType(typeof(MediaAction), "media")]
[JsonDerivedType(typeof(LaunchAction), "launch")]
[JsonDerivedType(typeof(OpenUrlAction), "url")]
[JsonDerivedType(typeof(ObsAction), "obs")]
public abstract record DeckAction;

/// <summary>Raccourci clavier, ex. "Ctrl+Shift+M".</summary>
public sealed record HotkeyAction(string Keys) : DeckAction;

public enum MediaCommand { PlayPause, Next, Previous, VolumeUp, VolumeDown, Mute }

public sealed record MediaAction(MediaCommand Command) : DeckAction;

/// <summary>
/// Programme à lancer ; les variables d'environnement (%LOCALAPPDATA%…) sont développées.
/// Avec <paramref name="FocusIfRunning"/>, s'il a déjà une fenêtre ouverte, on l'affiche au lieu de le relancer.
/// </summary>
public sealed record LaunchAction(string Path, string? Arguments = null, bool FocusIfRunning = false) : DeckAction;

/// <summary>Adresse ou URI ouvert par le système (site web, ms-settings:…).</summary>
public sealed record OpenUrlAction(string Url) : DeckAction;

public enum ObsCommand { Scene, Record, RecordPause, Stream, Mute, VirtualCam }

/// <summary>Commande OBS. <paramref name="Target"/> : nom de la scène (Scene) ou de la source audio (Mute).</summary>
public sealed record ObsAction(ObsCommand Command, string? Target = null) : DeckAction
{
    [JsonIgnore] public bool NeedsTarget => Command is ObsCommand.Scene or ObsCommand.Mute;
}
