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

    /// <summary>Page web recopiée sur l'écran (firmware 0.7.0 et suivants). Une page web n'a pas de touches.</summary>
    public WebPageSettings? Web { get; set; }

    [JsonIgnore] public bool IsWeb => Web is not null;

    /// <summary>Page faite de touches (ni statistiques, ni page web).</summary>
    [JsonIgnore] public bool HasButtons => !IsStats && !IsWeb;

    /// <summary>
    /// Programmes (nom du processus, sans ".exe") qui affichent cette page sur l'appareil quand leur fenêtre
    /// passe au premier plan.
    /// </summary>
    public List<string>? Apps { get; set; }

    public bool OpensWith(string app) => Apps?.Contains(app, StringComparer.OrdinalIgnoreCase) == true;
}

/// <summary>Adresse de la page et agrandissement (1 = 100 %).</summary>
public sealed class WebPageSettings
{
    public const double MinZoom = 0.75;
    public const double MaxZoom = 1.5;

    public string Url { get; set; } = "";
    public double Zoom { get; set; } = 1;

    /// <summary>Adresse complétée (https:// si absent), ou null si elle n'est pas utilisable.</summary>
    public static string? Normalize(string? url)
    {
        var text = url?.Trim() ?? "";
        if (text.Length == 0) return null;
        if (!text.Contains("://")) text = "https://" + text;
        return Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && uri.Host.Length > 0
            ? uri.AbsoluteUri : null;
    }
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

    /// <summary>Action de l'appui long ; sans elle, un appui long fait l'action normale.</summary>
    public DeckAction? LongAction { get; set; }

    /// <summary>Toutes les actions simples de la touche, y compris les étapes des multi-actions.</summary>
    public IEnumerable<DeckAction> AllActions() =>
        new[] { Action, LongAction }.OfType<DeckAction>().SelectMany(a => a is MultiAction m ? m.Steps : [a]);
}

[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(HotkeyAction), "hotkey")]
[JsonDerivedType(typeof(MediaAction), "media")]
[JsonDerivedType(typeof(LaunchAction), "launch")]
[JsonDerivedType(typeof(OpenUrlAction), "url")]
[JsonDerivedType(typeof(ObsAction), "obs")]
[JsonDerivedType(typeof(MultiAction), "multi")]
[JsonDerivedType(typeof(DelayAction), "delay")]
[JsonDerivedType(typeof(TimerAction), "timer")]
[JsonDerivedType(typeof(TwitchAction), "twitch")]
[JsonDerivedType(typeof(AppVolumeAction), "appVolume")]
public abstract record DeckAction;

/// <summary>Plusieurs actions à la suite, dans l'ordre ; les pauses sont des <see cref="DelayAction"/>.</summary>
public sealed record MultiAction(IReadOnlyList<DeckAction> Steps) : DeckAction
{
    public const int MaxSteps = 20;

    // L'égalité par défaut compare la liste par référence : on compare son contenu
    public bool Equals(MultiAction? other) => other is not null && Steps.SequenceEqual(other.Steps);

    public override int GetHashCode() => Steps.Count;
}

/// <summary>Pause entre deux étapes d'une multi-action.</summary>
public sealed record DelayAction(int Milliseconds) : DeckAction
{
    public const int MaxMilliseconds = 60_000;
}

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

public enum TimerCommand { Add, Subtract, Set, StartPause, Reset }

/// <summary>Commande du minuteur affiché dans OBS. <paramref name="Minutes"/> : pour ajouter, retirer ou régler.</summary>
public sealed record TimerAction(TimerCommand Command, int Minutes = 0) : DeckAction
{
    public const int MaxMinutes = 600;

    [JsonIgnore] public bool NeedsMinutes => Command is TimerCommand.Add or TimerCommand.Subtract or TimerCommand.Set;
}

public enum TwitchCommand { Marker, Clip, Chat, Ad, Channel }

/// <summary>
/// Action sur la chaîne Twitch reliée. <paramref name="Text"/> : description du marqueur, message du chat ou titre ;
/// <paramref name="Category"/> : nom de la catégorie (Channel) ; <paramref name="Seconds"/> : durée de la pub.
/// </summary>
public sealed record TwitchAction(TwitchCommand Command, string? Text = null, string? Category = null, int Seconds = 0) : DeckAction
{
    public const int MaxChat = 500;
    public const int MaxTitle = 140;
    public const int MaxMarker = 140;

    public static IReadOnlyList<int> AdLengths { get; } = [30, 60, 90, 120, 150, 180];
}

public enum VolumeCommand { Up, Down, Mute }

/// <summary>Volume d'une application. <paramref name="App"/> : nom du programme sans « .exe » (« Discord ») ; <paramref name="Step"/> : en points sur 100.</summary>
public sealed record AppVolumeAction(VolumeCommand Command, string App, int Step = 10) : DeckAction
{
    public const int MaxStep = 50;
}
