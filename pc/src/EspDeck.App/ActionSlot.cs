using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using EspDeck.Core.Actions;
using EspDeck.Core.Platform;
using EspDeck.Core.Profiles;

namespace EspDeck.App;

public enum ActionKind { None, Hotkey, Media, Launch, Url, Obs, Timer, Multi, Delay, Folder }

public sealed record KindOption(ActionKind Kind, string Text);

public sealed record MediaOption(MediaCommand Command, string Text);

public sealed record ObsOption(ObsCommand Command, string Text);

public sealed record TimerOption(TimerCommand Command, string Text);

/// <summary>Place d'une action : l'appui normal d'une touche, son appui long, ou une étape de multi-action.</summary>
public enum SlotRole { Main, Long, Step }

/// <summary>
/// Édition d'une action. Le même éditeur sert à l'appui normal, à l'appui long et à chaque étape
/// d'une multi-action ; seule la liste des types proposés change.
/// </summary>
public sealed partial class ActionSlot : ObservableObject
{
    public static IReadOnlyList<KindOption> MainKinds { get; } =
    [
        new(ActionKind.None, "Aucune"),
        new(ActionKind.Hotkey, "Raccourci clavier"),
        new(ActionKind.Media, "Commande multimédia"),
        new(ActionKind.Launch, "Lancer un programme"),
        new(ActionKind.Url, "Ouvrir une adresse"),
        new(ActionKind.Obs, "Commande OBS"),
        new(ActionKind.Timer, "Minuteur"),
        new(ActionKind.Multi, "Plusieurs actions à la suite"),
        new(ActionKind.Folder, "Ouvrir une page du deck"),
    ];

    public static IReadOnlyList<KindOption> LongKinds { get; } =
        [new(ActionKind.None, "Comme l'appui normal"), .. MainKinds.Where(k => k.Kind is not (ActionKind.None or ActionKind.Folder))];

    public static IReadOnlyList<KindOption> StepKinds { get; } =
        [.. MainKinds.Where(k => k.Kind is not (ActionKind.None or ActionKind.Multi or ActionKind.Folder)), new(ActionKind.Delay, "Attendre")];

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

    public static IReadOnlyList<TimerOption> TimerCommands { get; } =
    [
        new(TimerCommand.Add, "Ajouter du temps"),
        new(TimerCommand.Subtract, "Retirer du temps"),
        new(TimerCommand.Set, "Régler la durée"),
        new(TimerCommand.StartPause, "Démarrer ou mettre en pause"),
        new(TimerCommand.Reset, "Remettre à zéro"),
    ];

    private readonly EditorViewModel _editor;
    private readonly ButtonDef _button;
    private readonly Func<DeckAction?> _get;
    private readonly Action<DeckAction?> _set;
    private readonly Action _changed;

    private ActionSlot(EditorViewModel editor, ButtonDef button, SlotRole role, int index,
                       Func<DeckAction?> get, Action<DeckAction?> set, Action changed, ActionSlot? parent = null)
    {
        (_editor, _button, Role, Index, _get, _set, _changed, Parent) = (editor, button, role, index, get, set, changed, parent);
        RebuildSteps();
    }

    public static ActionSlot Main(EditorViewModel editor, ButtonDef button, Action changed) =>
        new(editor, button, SlotRole.Main, 0, () => button.Action, a => button.Action = a, changed);

    public static ActionSlot Long(EditorViewModel editor, ButtonDef button, Action changed) =>
        new(editor, button, SlotRole.Long, 0, () => button.LongAction, a => button.LongAction = a, changed);

    public SlotRole Role { get; }

    public EditorViewModel Editor => _editor;

    /// <summary>Multi-action dont c'est une étape, ou null.</summary>
    public ActionSlot? Parent { get; }

    /// <summary>Rang de l'étape, à partir de 0.</summary>
    public int Index { get; }

    public string StepTitle => $"Étape {Index + 1}";
    public bool IsStep => Role == SlotRole.Step;

    private DeckAction? Value => _get();

    public IReadOnlyList<KindOption> Kinds => Role switch
    {
        SlotRole.Long => LongKinds,
        SlotRole.Step => StepKinds,
        _ => MainKinds,
    };

    public ActionKind Kind => Role == SlotRole.Main && _button.Nav is not null ? ActionKind.Folder : Value switch
    {
        HotkeyAction => ActionKind.Hotkey,
        MediaAction => ActionKind.Media,
        LaunchAction => ActionKind.Launch,
        OpenUrlAction => ActionKind.Url,
        ObsAction => ActionKind.Obs,
        TimerAction => ActionKind.Timer,
        MultiAction => ActionKind.Multi,
        DelayAction => ActionKind.Delay,
        _ => ActionKind.None,
    };

    // Les listes déroulantes écrivent null quand leur contenu change : on l'ignore
    public KindOption? SelectedKind
    {
        get => Kinds.FirstOrDefault(k => k.Kind == Kind);
        set
        {
            if (value is null || value.Kind == Kind) return;
            if (Role == SlotRole.Main) _button.Nav = value.Kind == ActionKind.Folder ? "" : null;
            _set(NewAction(value.Kind));
            RebuildSteps();
            Changed();
        }
    }

    private static DeckAction? NewAction(ActionKind kind) => kind switch
    {
        ActionKind.Hotkey => new HotkeyAction(""),
        ActionKind.Media => new MediaAction(MediaCommand.PlayPause),
        ActionKind.Launch => new LaunchAction("", FocusIfRunning: true),
        ActionKind.Url => new OpenUrlAction(""),
        ActionKind.Obs => new ObsAction(ObsCommand.Scene),
        ActionKind.Timer => new TimerAction(TimerCommand.StartPause),
        ActionKind.Multi => new MultiAction([]),
        ActionKind.Delay => new DelayAction(500),
        _ => null,
    };

    public bool IsHotkey => Kind == ActionKind.Hotkey;
    public bool IsMedia => Kind == ActionKind.Media;
    public bool IsLaunch => Kind == ActionKind.Launch;
    public bool IsUrl => Kind == ActionKind.Url;
    public bool IsObs => Kind == ActionKind.Obs;
    public bool IsTimer => Kind == ActionKind.Timer;
    public bool IsMulti => Kind == ActionKind.Multi;
    public bool IsDelay => Kind == ActionKind.Delay;
    public bool IsFolder => Kind == ActionKind.Folder;
    public bool HasAction => Value is not null;

    // --- Raccourci, multimédia, programme, adresse ---

    public string Keys
    {
        get => (Value as HotkeyAction)?.Keys ?? "";
        set => Change<HotkeyAction>(a => a with { Keys = value ?? "" });
    }

    public MediaOption? Media
    {
        get => Value is MediaAction a ? MediaCommands.First(m => m.Command == a.Command) : null;
        set { if (value is not null) Change<MediaAction>(a => a with { Command = value.Command }); }
    }

    public string ProgramPath
    {
        get => (Value as LaunchAction)?.Path ?? "";
        set => Change<LaunchAction>(a => a with { Path = value ?? "" });
    }

    /// <summary>La touche prend le nom choisi si elle a encore un libellé par défaut, sauf pour une étape.</summary>
    private void NameButton(string name, params string[] defaults)
    {
        if (Role != SlotRole.Main) return;
        if (_button.Label.Length == 0 || defaults.Contains(_button.Label)) _button.Label = name;
    }

    /// <summary>Programme choisi dans l'explorateur ; nomme la touche si elle a encore son libellé d'origine.</summary>
    public void SetProgram(string path)
    {
        NameButton(Path.GetFileNameWithoutExtension(path), "Programme");
        ProgramPath = path;
        Changed();
    }

    /// <summary>Application choisie dans la liste : nom et icône d'origine sont remplacés par les siens.</summary>
    public void SetApp(InstalledApp app, string? iconPath)
    {
        if (Value is not LaunchAction action) return;
        NameButton(app.Name, "Programme");
        if (Role == SlotRole.Main && iconPath is not null && (_button.Icon is null or "" or "builtin:launch")) _button.Icon = iconPath;
        _set(action with { Path = app.Path, Arguments = app.Arguments });
        Changed();
    }

    public string ProgramArguments
    {
        get => (Value as LaunchAction)?.Arguments ?? "";
        set => Change<LaunchAction>(a => a with { Arguments = string.IsNullOrEmpty(value) ? null : value });
    }

    public bool FocusIfRunning
    {
        get => (Value as LaunchAction)?.FocusIfRunning ?? false;
        set => Change<LaunchAction>(a => a with { FocusIfRunning = value });
    }

    public string Url
    {
        get => (Value as OpenUrlAction)?.Url ?? "";
        set => Change<OpenUrlAction>(a => a with { Url = value ?? "" });
    }

    // --- OBS ---

    public ObsOption? ObsCommandChoice
    {
        get => Value is ObsAction a ? ObsCommands.First(o => o.Command == a.Command) : null;
        set { if (value is not null) Change<ObsAction>(a => a.Command == value.Command ? a : new ObsAction(value.Command)); }
    }

    public bool NeedsObsTarget => Value is ObsAction { NeedsTarget: true };
    public string ObsTargetPrompt => Value is ObsAction { Command: ObsCommand.Mute } ? "Source audio" : "Scène";
    public bool ObsOffline => NeedsObsTarget && !_editor.Obs.IsConnected;

    private IReadOnlyList<string> _obsTargets = [];

    /// <summary>Scènes ou sources connues d'OBS, plus celle déjà choisie. Même liste tant qu'elle ne change pas.</summary>
    public IReadOnlyList<string> ObsTargets
    {
        get
        {
            if (Value is not ObsAction { NeedsTarget: true } a) return _obsTargets = [];
            var names = (a.Command == ObsCommand.Mute ? _editor.Obs.AudioInputs : _editor.Obs.Scenes).ToList();
            if (a.Target is not null && !names.Contains(a.Target)) names.Add(a.Target);
            return _obsTargets.SequenceEqual(names) ? _obsTargets : _obsTargets = names;
        }
    }

    public string? ObsTarget
    {
        get => (Value as ObsAction)?.Target;
        set
        {
            if (value is null || value == ObsTarget || Value is not ObsAction { NeedsTarget: true }) return;
            // La touche prend le nom choisi si elle a encore son libellé d'origine ou celui du choix précédent
            NameButton(value, "Scène", "Source", ObsTarget ?? "");
            Change<ObsAction>(a => a with { Target = value });
        }
    }

    private string? ObsError(ObsAction action)
    {
        if (!action.NeedsTarget) return null;
        if (string.IsNullOrEmpty(action.Target))
            return action.Command == ObsCommand.Mute ? "Choisissez une source audio." : "Choisissez une scène.";
        var known = action.Command == ObsCommand.Mute ? _editor.Obs.AudioInputs : _editor.Obs.Scenes;
        return _editor.Obs.IsConnected && !known.Contains(action.Target) ? $"« {action.Target} » n'existe pas dans OBS." : null;
    }

    // --- Minuteur ---

    public TimerOption? TimerCommandChoice
    {
        get => Value is TimerAction a ? TimerCommands.First(o => o.Command == a.Command) : null;
        set
        {
            if (value is null || Value is not TimerAction a || a.Command == value.Command) return;
            var changed = new TimerAction(value.Command, value.Command is TimerCommand.StartPause or TimerCommand.Reset ? 0 : Math.Max(a.Minutes, 5));
            NameButton(TimerLabel(changed), TimerLabel(a), "Minuteur");
            _set(changed);
            Changed();
        }
    }

    public bool NeedsTimerMinutes => Value is TimerAction { NeedsMinutes: true };

    public decimal? TimerMinutes
    {
        get => Value is TimerAction a ? a.Minutes : null;
        set
        {
            if (value is not { } minutes || Value is not TimerAction a) return;
            var changed = a with { Minutes = (int)Math.Clamp(Math.Round(minutes), 1, TimerAction.MaxMinutes) };
            if (changed == a) return;
            NameButton(TimerLabel(changed), TimerLabel(a));
            _set(changed);
            Changed();
        }
    }

    public static decimal MaxTimerMinutes => TimerAction.MaxMinutes;

    /// <summary>Libellé proposé pour la touche : « +5 min », « 10 min », « Minuteur »…</summary>
    public static string TimerLabel(TimerAction a) => a.Command switch
    {
        TimerCommand.Add => $"+{a.Minutes} min",
        TimerCommand.Subtract => $"−{a.Minutes} min",
        TimerCommand.Set => $"{a.Minutes} min",
        TimerCommand.Reset => "Zéro",
        _ => "Minuteur",
    };

    // --- Attente ---

    /// <summary>Durée de l'attente, en secondes.</summary>
    public decimal? DelaySeconds
    {
        get => Value is DelayAction a ? a.Milliseconds / 1000m : null;
        set
        {
            if (value is not { } seconds) return;
            int ms = (int)Math.Round(Math.Clamp(seconds, 0, DelayAction.MaxMilliseconds / 1000m) * 1000);
            Change<DelayAction>(a => a with { Milliseconds = ms });
        }
    }

    public static decimal MaxDelaySeconds => DelayAction.MaxMilliseconds / 1000m;

    // --- Multi-action ---

    public ObservableCollection<ActionSlot> Steps { get; } = [];

    public bool CanAddStep => Value is MultiAction m && m.Steps.Count < MultiAction.MaxSteps;

    private IReadOnlyList<DeckAction> StepList => (Value as MultiAction)?.Steps ?? [];

    private void SetSteps(IEnumerable<DeckAction> steps)
    {
        _set(new MultiAction(steps.ToList()));
        RebuildSteps();
        Changed();
    }

    private void RebuildSteps()
    {
        Steps.Clear();
        for (int i = 0; i < StepList.Count; i++)
        {
            int index = i;
            Steps.Add(new ActionSlot(_editor, _button, SlotRole.Step, index,
                () => StepList.ElementAtOrDefault(index),
                a =>
                {
                    if (a is null || Value is not MultiAction m || index >= m.Steps.Count) return;
                    var steps = m.Steps.ToList();
                    steps[index] = a;
                    _set(new MultiAction(steps));
                },
                Changed, this));
        }
    }

    /// <summary>Ajoute une étape à la fin ; une attente si on le demande, sinon un raccourci clavier.</summary>
    public void AddStep(ActionKind kind = ActionKind.Hotkey)
    {
        if (!CanAddStep || NewAction(kind) is not { } action) return;
        SetSteps([.. StepList, action]);
    }

    public void RemoveStep(ActionSlot step) => SetSteps(StepList.Where((_, i) => i != step.Index));

    public void MoveStep(ActionSlot step, int offset)
    {
        int to = step.Index + offset;
        if (to < 0 || to >= StepList.Count) return;
        var steps = StepList.ToList();
        (steps[step.Index], steps[to]) = (steps[to], steps[step.Index]);
        SetSteps(steps);
    }

    // --- Page du deck ---

    public IReadOnlyList<PageItem> NavTargets => _editor.NavTargets;

    public PageItem? NavTarget
    {
        get => NavTargets.FirstOrDefault(p => p.Page.Id == _button.Nav);
        set
        {
            if (Role != SlotRole.Main || _button.Nav is null || value is null || value.Page.Id == _button.Nav) return;
            _button.Nav = value.Page.Id;
            Changed();
        }
    }

    public bool HasNavTarget => NavTarget is not null;

    // --- Validation ---

    /// <summary>Ce qui manque pour que l'action fonctionne, ou null.</summary>
    public string? ActionError => Kind switch
    {
        ActionKind.Hotkey => HotkeyError(Keys),
        ActionKind.Launch when string.IsNullOrWhiteSpace(ProgramPath) => "Choisissez un programme.",
        ActionKind.Url when string.IsNullOrWhiteSpace(Url) => "Saisissez une adresse.",
        ActionKind.Obs => ObsError((ObsAction)Value!),
        ActionKind.Timer when Value is TimerAction { NeedsMinutes: true, Minutes: <= 0 } => "Indiquez un nombre de minutes.",
        ActionKind.Multi when Steps.Count == 0 => "Ajoutez au moins une étape.",
        ActionKind.Multi => Steps.Select(s => s.ActionError is { } e ? $"{s.StepTitle} : {char.ToLower(e[0])}{e[1..]}" : null)
                                 .FirstOrDefault(e => e is not null),
        ActionKind.Folder when !HasNavTarget => "Choisissez la page à ouvrir.",
        _ => null,
    };

    public bool HasActionError => ActionError is not null;

    /// <summary>Erreur propre à cette action, sans celles des étapes (elles s'affichent sous chaque étape).</summary>
    public string? OwnError => IsMulti && Steps.Count > 0 ? null : ActionError;

    public bool HasOwnError => OwnError is not null;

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

    private void Change<T>(Func<T, T> change) where T : DeckAction
    {
        if (Value is not T action) return;
        var changed = change(action);
        if (changed == action) return;
        _set(changed);
        Changed();
    }

    private void Changed()
    {
        Refresh();
        _changed();
    }

    /// <summary>Toutes les propriétés sont relues par l'interface, celles des étapes aussi.</summary>
    public void Refresh()
    {
        if (Steps.Count != StepList.Count) RebuildSteps();
        OnPropertyChanged(string.Empty);
        foreach (var step in Steps) step.Refresh();
    }
}
