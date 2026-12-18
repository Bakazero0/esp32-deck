using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using EspDeck.Core.Actions;
using EspDeck.Core.Icons;
using EspDeck.Core.Platform;
using EspDeck.Core.Profiles;

namespace EspDeck.App;

public sealed record IconOption(string Ref, string Name)
{
    public Bitmap? Image => IconImages.Get(Ref);
}

/// <summary>Emplacement de la grille : touche, emplacement vide ou touche retour d'une sous-page.</summary>
public sealed partial class TileViewModel(EditorViewModel editor, int pos, ButtonDef? def, bool isBack) : ObservableObject
{
    /// <summary>Types d'action de l'appui normal.</summary>
    public static IReadOnlyList<KindOption> Kinds => ActionSlot.MainKinds;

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

    // --- Actions ---

    /// <summary>Appui normal ; null pour un emplacement vide ou la touche retour.</summary>
    public ActionSlot? Action => def is null ? null : _action ??= ActionSlot.Main(editor, def, Changed);
    private ActionSlot? _action;

    /// <summary>Appui long ; sans action, il fait comme l'appui normal.</summary>
    public ActionSlot? LongPress => def is null ? null : _longPress ??= ActionSlot.Long(editor, def, Changed);
    private ActionSlot? _longPress;

    public ActionKind Kind => Action?.Kind ?? ActionKind.None;

    public KindOption? SelectedKind
    {
        get => Action?.SelectedKind;
        set { if (Action is { } a) a.SelectedKind = value; }
    }

    public bool IsFolder => Kind == ActionKind.Folder;

    public string Keys
    {
        get => Action?.Keys ?? "";
        set { if (Action is { } a) a.Keys = value; }
    }

    public string Url
    {
        get => Action?.Url ?? "";
        set { if (Action is { } a) a.Url = value; }
    }

    public string ProgramPath => Action?.ProgramPath ?? "";
    public void SetProgram(string path) => Action?.SetProgram(path);
    public void SetApp(InstalledApp app, string? iconPath) => Action?.SetApp(app, iconPath);

    public IReadOnlyList<string> ObsTargets => Action?.ObsTargets ?? [];

    public string? ObsTarget
    {
        get => Action?.ObsTarget;
        set { if (Action is { } a) a.ObsTarget = value; }
    }

    public IReadOnlyList<PageItem> NavTargets => editor.NavTargets;

    public PageItem? NavTarget
    {
        get => Action?.NavTarget;
        set { if (Action is { } a) a.NavTarget = value; }
    }

    public bool HasNavTarget => Action?.HasNavTarget == true;

    /// <summary>Ce qui manque pour que la touche fonctionne (appui normal, puis appui long), ou null.</summary>
    public string? ActionError =>
        Action?.ActionError ?? (LongPress?.ActionError is { } e ? $"Appui long : {char.ToLower(e[0])}{e[1..]}" : null);

    public bool HasActionError => ActionError is not null;
    public bool CanTest => def?.Action is not null && Action?.ActionError is null;
    public bool CanTestLong => def?.LongAction is not null && LongPress?.ActionError is null;

    private void Changed()
    {
        Refresh();
        editor.Touch();
    }

    /// <summary>Toutes les propriétés sont relues par l'interface, celles des actions aussi.</summary>
    public void Refresh()
    {
        OnPropertyChanged(string.Empty);
        _action?.Refresh();
        _longPress?.Refresh();
    }
}
