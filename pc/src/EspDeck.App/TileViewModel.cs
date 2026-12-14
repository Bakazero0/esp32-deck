using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using EspDeck.Core.Actions;
using EspDeck.Core.Icons;
using EspDeck.Core.Platform;
using EspDeck.Core.Profiles;

namespace EspDeck.App;

public enum ActionKind { None, Hotkey, Media, Launch, Url, Obs, Folder }

public sealed record KindOption(ActionKind Kind, string Text);

public sealed record MediaOption(MediaCommand Command, string Text);

public sealed record ObsOption(ObsCommand Command, string Text);

public sealed record IconOption(string Ref, string Name)
{
    public Bitmap? Image => IconImages.Get(Ref);
}

/// <summary>Emplacement de la grille : touche, emplacement vide ou touche retour d'une sous-page.</summary>
public sealed partial class TileViewModel(EditorViewModel editor, int pos, ButtonDef? def, bool isBack) : ObservableObject
{
    public static IReadOnlyList<KindOption> Kinds { get; } =
    [
        new(ActionKind.None, "Aucune"),
        new(ActionKind.Hotkey, "Raccourci clavier"),
        new(ActionKind.Media, "Commande multimédia"),
        new(ActionKind.Launch, "Lancer un programme"),
        new(ActionKind.Url, "Ouvrir une adresse"),
        new(ActionKind.Obs, "Commande OBS"),
        new(ActionKind.Folder, "Ouvrir une page du deck"),
    ];

    public static IReadOnlyList<MediaOption> MediaCommands { get; } =
    [
        new(MediaCommand.PlayPause, "Lecture / pause"),
        new(MediaCommand.Next, "Morceau suivant"),
        new(MediaCommand.Previous, "Morceau précédent"),
        new(MediaCommand.VolumeUp, "Volume +"),
        new(MediaCommand.VolumeDown, "Volume −"),
        new(MediaCommand.Mute, "Couper le son"),
    ];

    public static IReadOnlyList<ObsOption> ObsCommands { get; } =
    [
        new(ObsCommand.Scene, "Changer de scène"),
        new(ObsCommand.Mute, "Couper ou rétablir une source audio"),
        new(ObsCommand.Record, "Démarrer ou arrêter l'enregistrement"),
        new(ObsCommand.RecordPause, "Mettre l'enregistrement en pause"),
        new(ObsCommand.Stream, "Démarrer ou arrêter le direct"),
        new(ObsCommand.VirtualCam, "Caméra virtuelle"),
    ];

    public static IReadOnlyList<IconOption> BuiltinIconOptions { get; } =
        BuiltinIcons.Names.Select(n => new IconOption(IconRenderer.BuiltinPrefix + n, n)).ToList();

    public static IReadOnlyList<string> Swatches { get; } =
        [IconRenderer.DefaultColor, "#3b82f6", "#22d3ee", "#22c55e", "#fbbf24", "#f87171", "#f472b6", "#a78bfa"];

    [ObservableProperty] private bool _isSelected;

    public EditorViewModel Editor => editor;
    public int Pos => pos;
    public ButtonDef? Def => def;
    public bool IsBack => isBack;
    public bool HasButton => def is not null;
    public bool IsEmpty => def is null && !isBack;

    // --- Apparence ---

    public string Label
    {
        get => def?.Label ?? "";
        set
        {
            if (def is null || value is null || value == def.Label) return;
            editor.RenameButton(def, value);
            Changed();
        }
    }

    public Bitmap? Image => IconImages.Get(def?.Icon, def?.IconColor);
    public bool IconMissing => !string.IsNullOrWhiteSpace(def?.Icon) && Image is null;
    public bool HasIcon => !string.IsNullOrWhiteSpace(def?.Icon);
    public bool HasBuiltinIcon => def?.Icon?.StartsWith(IconRenderer.BuiltinPrefix, StringComparison.Ordinal) == true;
    public double LabelSize => editor.Columns == 3 ? 16 : 14;
    public double IconSize => IconRenderer.SizeForGrid(editor.Columns);

    public void SetColor(string color)
    {
        if (def is null) return;
        def.IconColor = color == IconRenderer.DefaultColor ? null : color;
        Changed();
    }

    public void SetIcon(string? iconRef)
    {
        if (def is null) return;
        def.Icon = iconRef;
        Changed();
    }

    // --- Action ---

    public ActionKind Kind => def switch
    {
        null => ActionKind.None,
        { Nav: not null } => ActionKind.Folder,
        { Action: HotkeyAction } => ActionKind.Hotkey,
        { Action: MediaAction } => ActionKind.Media,
        { Action: LaunchAction } => ActionKind.Launch,
        { Action: OpenUrlAction } => ActionKind.Url,
        { Action: ObsAction } => ActionKind.Obs,
        _ => ActionKind.None,
    };

    // Les listes déroulantes écrivent null quand leur contenu change : on l'ignore
    public KindOption? SelectedKind
    {
        get => Kinds.First(k => k.Kind == Kind);
        set
        {
            if (def is null || value is null || value.Kind == Kind) return;
            def.Nav = value.Kind == ActionKind.Folder ? "" : null;
            def.Action = value.Kind switch
            {
                ActionKind.Hotkey => new HotkeyAction(""),
                ActionKind.Media => new MediaAction(MediaCommand.PlayPause),
                ActionKind.Launch => new LaunchAction("", FocusIfRunning: true),
                ActionKind.Url => new OpenUrlAction(""),
                ActionKind.Obs => new ObsAction(ObsCommand.Scene),
                _ => null,
            };
            Changed();
        }
    }

    public bool IsHotkey => Kind == ActionKind.Hotkey;
    public bool IsMedia => Kind == ActionKind.Media;
    public bool IsLaunch => Kind == ActionKind.Launch;
    public bool IsUrl => Kind == ActionKind.Url;
    public bool IsObs => Kind == ActionKind.Obs;
    public bool IsFolder => Kind == ActionKind.Folder;
    public bool CanTest => def?.Action is not null && ActionError is null;

    public string Keys
    {
        get => (def?.Action as HotkeyAction)?.Keys ?? "";
        set => SetAction<HotkeyAction>(a => a with { Keys = value ?? "" });
    }

    public MediaOption? Media
    {
        get => def?.Action is MediaAction a ? MediaCommands.First(m => m.Command == a.Command) : null;
        set { if (value is not null) SetAction<MediaAction>(a => a with { Command = value.Command }); }
    }

    public string ProgramPath
    {
        get => (def?.Action as LaunchAction)?.Path ?? "";
        set => SetAction<LaunchAction>(a => a with { Path = value ?? "" });
    }

    /// <summary>Programme choisi dans l'explorateur ; nomme la touche si elle a encore son libellé d'origine.</summary>
    public void SetProgram(string path)
    {
        if (def is null) return;
        if (def.Label is "" or "Programme") def.Label = Path.GetFileNameWithoutExtension(path);
        ProgramPath = path;
    }

    /// <summary>Application choisie dans la liste : nom et icône d'origine sont remplacés par les siens.</summary>
    public void SetApp(InstalledApp app, string? iconPath)
    {
        if (def?.Action is not LaunchAction action) return;
        if (def.Label is "" or "Programme") def.Label = app.Name;
        if (iconPath is not null && (def.Icon is null or "" or "builtin:launch")) def.Icon = iconPath;
        def.Action = action with { Path = app.Path, Arguments = app.Arguments };
        Changed();
    }

    public string ProgramArguments
    {
        get => (def?.Action as LaunchAction)?.Arguments ?? "";
        set => SetAction<LaunchAction>(a => a with { Arguments = string.IsNullOrEmpty(value) ? null : value });
    }

    public bool FocusIfRunning
    {
        get => (def?.Action as LaunchAction)?.FocusIfRunning ?? false;
        set => SetAction<LaunchAction>(a => a with { FocusIfRunning = value });
    }

    public string Url
    {
        get => (def?.Action as OpenUrlAction)?.Url ?? "";
        set => SetAction<OpenUrlAction>(a => a with { Url = value ?? "" });
    }

    public ObsOption? ObsCommandChoice
    {
        get => def?.Action is ObsAction a ? ObsCommands.First(o => o.Command == a.Command) : null;
        set { if (value is not null) SetAction<ObsAction>(a => a.Command == value.Command ? a : new ObsAction(value.Command)); }
    }

    public bool NeedsObsTarget => def?.Action is ObsAction { NeedsTarget: true };
    public string ObsTargetPrompt => def?.Action is ObsAction { Command: ObsCommand.Mute } ? "Source audio" : "Scène";
    public bool ObsOffline => NeedsObsTarget && !editor.Obs.IsConnected;

    private IReadOnlyList<string> _obsTargets = [];

    /// <summary>Scènes ou sources connues d'OBS, plus celle déjà choisie. Même liste tant qu'elle ne change pas.</summary>
    public IReadOnlyList<string> ObsTargets
    {
        get
        {
            if (def?.Action is not ObsAction { NeedsTarget: true } a) return _obsTargets = [];
            var names = (a.Command == ObsCommand.Mute ? editor.Obs.AudioInputs : editor.Obs.Scenes).ToList();
            if (a.Target is not null && !names.Contains(a.Target)) names.Add(a.Target);
            return _obsTargets.SequenceEqual(names) ? _obsTargets : _obsTargets = names;
        }
    }

    public string? ObsTarget
    {
        get => (def?.Action as ObsAction)?.Target;
        set
        {
            if (value is null || value == ObsTarget || def?.Action is not ObsAction { NeedsTarget: true }) return;
            // La touche prend le nom choisi si elle a encore son libellé d'origine ou celui du choix précédent
            if (def.Label is "" or "Scène" or "Source" || def.Label == ObsTarget) def.Label = value;
            SetAction<ObsAction>(a => a with { Target = value });
        }
    }

    private string? ObsError(ObsAction action)
    {
        if (!action.NeedsTarget) return null;
        if (string.IsNullOrEmpty(action.Target))
            return action.Command == ObsCommand.Mute ? "Choisissez une source audio." : "Choisissez une scène.";
        var known = action.Command == ObsCommand.Mute ? editor.Obs.AudioInputs : editor.Obs.Scenes;
        return editor.Obs.IsConnected && !known.Contains(action.Target) ? $"« {action.Target} » n'existe pas dans OBS." : null;
    }

    public IReadOnlyList<PageItem> NavTargets => editor.NavTargets;

    public PageItem? NavTarget
    {
        get => NavTargets.FirstOrDefault(p => p.Page.Id == def?.Nav);
        set
        {
            if (def?.Nav is null || value is null || value.Page.Id == def.Nav) return;
            def.Nav = value.Page.Id;
            Changed();
        }
    }

    public bool HasNavTarget => NavTarget is not null;

    /// <summary>Ce qui manque pour que la touche fonctionne, ou null.</summary>
    public string? ActionError => Kind switch
    {
        ActionKind.Hotkey => HotkeyError(Keys),
        ActionKind.Launch when string.IsNullOrWhiteSpace(ProgramPath) => "Choisissez un programme.",
        ActionKind.Url when string.IsNullOrWhiteSpace(Url) => "Saisissez une adresse.",
        ActionKind.Obs => ObsError((ObsAction)def!.Action!),
        ActionKind.Folder when !HasNavTarget => "Choisissez la page à ouvrir.",
        _ => null,
    };

    public bool HasActionError => ActionError is not null;

    private static string? HotkeyError(string keys)
    {
        if (string.IsNullOrWhiteSpace(keys)) return "Capturez ou saisissez un raccourci.";
        try
        {
            Hotkey.Parse(keys);
            return null;
        }
        catch (FormatException e)
        {
            return $"Raccourci non valide : {e.Message}.";
        }
    }

    private void SetAction<T>(Func<T, T> change) where T : DeckAction
    {
        if (def?.Action is not T action) return;
        var changed = change(action);
        if (changed == action) return;
        def.Action = changed;
        Changed();
    }

    private void Changed()
    {
        Refresh();
        editor.Touch();
    }

    /// <summary>Toutes les propriétés sont relues par l'interface.</summary>
    public void Refresh() => OnPropertyChanged(string.Empty);
}
