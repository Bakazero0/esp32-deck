using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EspDeck.Core.Obs;
using EspDeck.Core.Platform;
using EspDeck.Core.Twitch;
using EspDeck.Core.Profiles;
using EspDeck.Core.Protocol;
using EspDeck.Core.Sync;

namespace EspDeck.App;

/// <summary>Ligne de la liste des pages.</summary>
public sealed partial class PageItem(PageDef page, int depth) : ObservableObject
{
    public PageDef Page => page;
    public string Name => page.Name.Length == 0 ? "(sans nom)" : page.Name;
    public int Depth => depth;
    public Avalonia.Thickness Indent => new(depth * 18, 0, 0, 0);
    public bool IsChild => depth > 0;

    [ObservableProperty] private bool _isStart;
    [ObservableProperty] private bool _isUnreachable;

    public void RefreshName() => OnPropertyChanged(nameof(Name));
}

/// <summary>Case de l'aperçu d'une page de statistiques.</summary>
public sealed partial class StatCard(string id, string name) : ObservableObject
{
    public string Id => id;
    public string Name => name;

    [ObservableProperty] private string _value = "—";
    [ObservableProperty] private string _style = "muted";

    /// <summary>Comme sur l'appareil : plus petit, sur deux ou trois lignes, quand la valeur ne tient pas en grand.</summary>
    public double ValueSize => Value.Length switch { > 18 => 16, > 11 => 22, _ => 30 };

    partial void OnValueChanged(string value) => OnPropertyChanged(nameof(ValueSize));

    public string Foreground => Style switch { "alert" => "#fecaca", "muted" => "#8a919c", _ => "#e6e8eb" };
    public string Background => Style switch { "alert" => "#3a1416", "accent" => "#13243f", _ => "#1c2027" };
    public string Border => Style switch { "alert" => "#ef4444", "accent" => "#3b82f6", _ => "#2a2f38" };

    partial void OnStyleChanged(string value)
    {
        OnPropertyChanged(nameof(Foreground));
        OnPropertyChanged(nameof(Background));
        OnPropertyChanged(nameof(Border));
    }
}

/// <summary>Point de pagination en bas de l'écran : un par page principale.</summary>
public sealed record PageDot(bool Active)
{
    public double Width => Active ? 18 : 6;
    public string Color => Active ? "#3b82f6" : "#343a44";
}

/// <summary>
/// Édite une copie de travail du profil. Rien n'est enregistré ni envoyé avant <see cref="Commit"/>.
/// </summary>
public sealed partial class EditorViewModel : ObservableObject
{
    private Profile _work;
    private string _savedJson;
    private PageDef _page;
    private bool _rebuilding;

    [ObservableProperty] private bool _isDirty;
    [ObservableProperty] private TileViewModel? _selectedTile;

    public ObservableCollection<PageItem> Pages { get; } = [];
    public ObservableCollection<TileViewModel> Tiles { get; } = [];
    public ObservableCollection<StatCard> StatCards { get; } = [];
    private IReadOnlyDictionary<string, StatItem> _stats = new Dictionary<string, StatItem>();

    /// <summary>Dernières valeurs des statistiques, pour l'aperçu.</summary>
    public void ShowStats(IReadOnlyDictionary<string, StatItem> stats)
    {
        _stats = stats;
        foreach (var card in StatCards)
            if (stats.TryGetValue(card.Id, out var item)) (card.Value, card.Style) = (item.Value, item.Style);
    }
    public IReadOnlyList<PageItem> NavTargets { get; private set; } = [];
    public IReadOnlyList<LibraryGroup> LibraryGroups => Library.Groups;

    /// <summary>Applications qui ont du son ouvert, proposées pour les touches de volume.</summary>
    public IReadOnlyList<AudioApp> AudioApps { get; private set; } = [];

    public void ShowAudioApps(IReadOnlyList<AudioApp> apps)
    {
        // Les niveaux changent souvent : on ne rafraîchit que si la liste des applications change
        bool changed = !AudioApps.Select(a => (a.Name, a.Title)).SequenceEqual(apps.Select(a => (a.Name, a.Title)));
        AudioApps = apps;
        if (changed) foreach (var tile in Tiles) tile.Refresh();
    }

    /// <summary>Dernier état connu de Twitch : les touches Twitch signalent une liaison absente ou à refaire.</summary>
    public TwitchState Twitch { get; private set; } = new();

    /// <summary>Recherche de catégories Twitch, fournie par l'application.</summary>
    public Func<string, CancellationToken, Task<IEnumerable<object>>>? SearchCategories { get; set; }

    public void ShowTwitch(TwitchState state)
    {
        var old = Twitch;
        Twitch = state;
        if (old.Status != state.Status || old.NeedsRelink != state.NeedsRelink)
            foreach (var tile in Tiles) tile.Refresh();
    }

    /// <summary>Dernier état connu d'OBS : scènes et sources proposées pour les touches.</summary>
    public ObsState Obs { get; private set; } = new();

    public void ShowObs(ObsState state)
    {
        var old = Obs;
        Obs = state;
        if (old.IsConnected != state.IsConnected || !old.Scenes.SequenceEqual(state.Scenes)
                                                 || !old.AudioInputs.SequenceEqual(state.AudioInputs))
            foreach (var tile in Tiles) tile.Refresh();
    }

    /// <summary>La luminosité s'applique tout de suite à l'appareil.</summary>
    public event Action<int>? BrightnessChanged;

    public EditorViewModel(Profile profile)
    {
        _savedJson = ProfileStore.Serialize(profile);
        _work = ProfileStore.Deserialize(_savedJson);
        _page = _work.FindPage(_work.StartPage)!;
        Rebuild();
    }

    // --- Profil ---

    public string ProfileName
    {
        get => _work.Name;
        set
        {
            if (value is null || value == _work.Name) return;
            _work.Name = value;
            Touch();
        }
    }

    public int Columns => _work.Columns;

    public bool Is4x3
    {
        get => Columns == 4;
        set { if (value) SetGrid("4x3"); }
    }

    public bool Is3x3
    {
        get => Columns == 3;
        set { if (value) SetGrid("3x3"); }
    }

    public double TileSpacing => Columns == 3 ? 14 : 10;

    private void SetGrid(string grid)
    {
        if (_work.Grid == grid) return;
        _work.Grid = grid;
        Rebuild();
        Touch();
    }

    public int Brightness
    {
        get => _work.Brightness;
        set
        {
            if (value == _work.Brightness) return;
            _work.Brightness = value;
            OnPropertyChanged();
            BrightnessChanged?.Invoke(value);
            Touch();
        }
    }

    /// <summary>À appeler après chaque modification de la copie de travail.</summary>
    public void Touch()
    {
        IsDirty = ProfileStore.Serialize(_work) != _savedJson;
        OnPropertyChanged(nameof(PageInfo));
        RefreshPageLinks();
    }

    /// <summary>Copie figée du profil en cours d'édition.</summary>
    public Profile Snapshot() => ProfileStore.Deserialize(ProfileStore.Serialize(_work));

    /// <summary>Le profil en cours devient la référence (après enregistrement).</summary>
    public void MarkSaved()
    {
        _savedJson = ProfileStore.Serialize(_work);
        IsDirty = false;
    }

    /// <summary>Abandonne les modifications depuis le dernier enregistrement.</summary>
    public void Revert()
    {
        int brightness = _work.Brightness;
        _work = ProfileStore.Deserialize(_savedJson);
        _page = _work.FindPage(_page.Id) ?? _work.FindPage(_work.StartPage)!;
        Rebuild();
        Touch();
        OnPropertyChanged(string.Empty);
        if (_work.Brightness != brightness) BrightnessChanged?.Invoke(_work.Brightness);
    }

    // --- Page ouverte avec un programme ---

    /// <summary>Programmes qui ont une fenêtre ouverte ; null si ce n'est pas pris en charge.</summary>
    public Func<IReadOnlyList<RunningApp>>? ListRunningApps { get; set; }

    // Noms lisibles des programmes déjà vus : un programme fermé garde le sien
    private readonly Dictionary<string, string> _appTitles = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<RunningApp> RunningApps { get; private set; } = [];

    /// <summary>Relit les programmes ouverts (à l'ouverture de la liste).</summary>
    public void RefreshRunningApps()
    {
        try
        {
            RunningApps = ListRunningApps?.Invoke() ?? [];
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            RunningApps = [];
        }
        foreach (var app in RunningApps) _appTitles[app.Name] = app.Title;
        OnPropertyChanged(nameof(RunningApps));
        OnPropertyChanged(nameof(HasNoRunningApps));
    }

    public bool HasNoRunningApps => RunningApps.Count == 0;

    public string TitleOf(string app) => _appTitles.GetValueOrDefault(app, app);

    /// <summary>Programmes qui ouvrent la page affichée, avec leur nom lisible.</summary>
    public IReadOnlyList<RunningApp> PageApps => (_page.Apps ?? []).Select(a => new RunningApp(a, TitleOf(a))).ToList();

    public bool HasPageApps => _page.Apps is { Count: > 0 };

    public string PageAppsText => HasPageApps ? "S'ouvre avec " + string.Join(", ", PageApps.Select(a => a.Title)) : "";

    /// <summary>Lie un programme à la page affichée ; il quitte la page qui l'avait.</summary>
    public void AddPageApp(RunningApp app)
    {
        _appTitles[app.Name] = app.Title;
        if (_page.OpensWith(app.Name)) return;
        foreach (var page in _work.Pages.Where(p => p.OpensWith(app.Name)))
        {
            page.Apps!.RemoveAll(a => string.Equals(a, app.Name, StringComparison.OrdinalIgnoreCase));
            if (page.Apps.Count == 0) page.Apps = null;
        }
        (_page.Apps ??= []).Add(app.Name);
        ShowPageApps();
    }

    public void RemovePageApp(string app)
    {
        if (_page.Apps is null) return;
        _page.Apps.RemoveAll(a => string.Equals(a, app, StringComparison.OrdinalIgnoreCase));
        if (_page.Apps.Count == 0) _page.Apps = null;
        ShowPageApps();
    }

    /// <summary>Page qu'un programme ouvre déjà, s'il en a une autre que celle affichée.</summary>
    public string? OtherPageOf(string app) => _work.Pages.FirstOrDefault(p => p != _page && p.OpensWith(app))?.Name;

    private void ShowPageApps()
    {
        OnPropertyChanged(nameof(PageApps));
        OnPropertyChanged(nameof(HasPageApps));
        OnPropertyChanged(nameof(PageAppsText));
        Touch();
    }

    // --- Pages ---

    public PageItem? SelectedPage
    {
        get => Pages.FirstOrDefault(p => p.Page == _page);
        set { if (!_rebuilding && value is not null) ShowPage(value.Page); }
    }

    public string PageName
    {
        get => _page.Name;
        set
        {
            if (value is null || value == _page.Name) return;
            _page.Name = value;
            OnPropertyChanged();
            SelectedPage?.RefreshName();
            Touch();
        }
    }

    public bool IsChildPage => _page.Parent is not null;
    public bool IsStatsPage => _page.IsStats;
    public bool IsWebPage => _page.IsWeb;
    public bool IsButtonPage => _page.HasButtons;

    // --- Page web ---

    /// <summary>Agrandissements proposés, en pour cent.</summary>
    public static IReadOnlyList<int> WebZooms { get; } = [75, 90, 100, 110, 125, 150];

    public string WebUrl
    {
        get => _page.Web?.Url ?? "";
        set
        {
            if (_page.Web is not { } web || value == web.Url) return;
            web.Url = value.Trim();
            OnPropertyChanged();
            OnPropertyChanged(nameof(WebUrlError));
            OnPropertyChanged(nameof(HasWebUrlError));
            OnPropertyChanged(nameof(CanLoginWeb));
            Touch();
        }
    }

    public string? WebUrlError => _page.Web is { } web && WebPageSettings.Normalize(web.Url) is null
        ? (web.Url.Length == 0 ? "Indiquez l'adresse de la page." : "Cette adresse n'est pas reconnue.") : null;

    public bool HasWebUrlError => WebUrlError is not null;

    public bool CanLoginWeb => _page.Web is { } web && WebPageSettings.Normalize(web.Url) is not null;

    public int WebZoom
    {
        get => (int)Math.Round((_page.Web?.Zoom ?? 1) * 100);
        set
        {
            if (_page.Web is not { } web || value == WebZoom) return;
            web.Zoom = Math.Clamp(value / 100.0, WebPageSettings.MinZoom, WebPageSettings.MaxZoom);
            OnPropertyChanged();
            Touch();
        }
    }

    /// <summary>Adresse complète de la page affichée, pour s'y connecter dans Edge.</summary>
    public string? WebAddress => WebPageSettings.Normalize(_page.Web?.Url);
    public bool IsStartPage => _work.StartPage == _page.Id;

    /// <summary>"8 touches sur 12", et les touches que la grille 3×3 ne montre pas.</summary>
    public string PageInfo
    {
        get
        {
            if (_page.IsStats) return "Statistiques d'OBS et de Twitch, mises à jour en direct";
            if (_page.IsWeb) return "Page web recopiée sur l'écran de l'appareil";
            int slots = Columns * _work.Rows;
            int first = IsChildPage ? 1 : 0;
            int used = _page.Buttons.Count(b => b.Pos >= first && b.Pos < slots);
            int hidden = _page.Buttons.Count(b => b.Pos >= slots);
            var text = $"{used} touche{(used > 1 ? "s" : "")} sur {slots - first}";
            return hidden == 0 ? text : $"{text} · {hidden} masquée{(hidden > 1 ? "s" : "")} (visible{(hidden > 1 ? "s" : "")} en 4×3)";
        }
    }

    public IReadOnlyList<PageDot> PageDots
    {
        get
        {
            var root = _page;
            while (_work.FindPage(root.Parent) is { } parent) root = parent;
            return _work.Pages.Where(p => p.Parent is null).Select(p => new PageDot(p == root)).ToList();
        }
    }

    public void ShowPage(PageDef page)
    {
        if (page == _page) return;
        _page = page;
        SelectedTile = null;
        Rebuild();
    }

    public void ShowPage(string? id)
    {
        if (_work.FindPage(id) is { } page) ShowPage(page);
    }

    public void ShowParentPage() => ShowPage(_page.Parent);

    [RelayCommand]
    private void AddPage()
    {
        ShowPage(_work.AddPage("Nouvelle page"));
        Touch();
    }

    /// <summary>Ajoute une page de statistiques, en page principale : on y arrive en glissant le doigt.</summary>
    [RelayCommand]
    private void AddStatsPage()
    {
        var page = _work.AddPage("Statistiques");
        page.Stats = StatsBoard.DefaultIds();
        ShowPage(page);
        Touch();
    }

    /// <summary>Ajoute une page web, en page principale : on y arrive en glissant le doigt, ou avec un programme.</summary>
    [RelayCommand]
    private void AddWebPage()
    {
        var page = _work.AddPage("Page web");
        page.Web = new WebPageSettings();
        ShowPage(page);
        Touch();
    }

    /// <summary>Crée une page web ouverte par la touche dossier sélectionnée ; un appui long sur la page y ramène.</summary>
    [RelayCommand]
    private void AddChildWebPage()
    {
        if (SelectedTile?.Def is not { Nav: not null } button) return;
        var page = _work.AddPage(button.Label.Length > 0 ? button.Label : "Page web", _page.Id);
        page.Web = new WebPageSettings();
        button.Nav = page.Id;
        Rebuild();
        Touch();
    }

    /// <summary>Crée une sous-page et y relie la touche sélectionnée.</summary>
    [RelayCommand]
    private void AddChildPage()
    {
        if (SelectedTile?.Def is not { Nav: not null } button) return;
        button.Nav = _work.AddPage(button.Label.Length > 0 ? button.Label : ProfileEditing.DefaultFolderName, _page.Id).Id;
        Rebuild();
        Touch();
    }

    [RelayCommand(CanExecute = nameof(CanRemovePage))]
    private void RemovePage()
    {
        var next = _work.FindPage(_page.Parent) ?? _work.Sibling(_page, -1) ?? _work.Sibling(_page, 1);
        _work.RemovePage(_page);
        _page = next ?? _work.FindPage(_work.StartPage)!;
        SelectedTile = null;
        Rebuild();
        Touch();
    }

    private bool CanRemovePage() => _work.Pages.Count > 1;

    /// <summary>Nombre de touches perdues si la page est supprimée.</summary>
    public int ButtonCount => _page.Buttons.Count;

    [RelayCommand(CanExecute = nameof(CanMovePageUp))]
    private void MovePageUp() => MovePage(-1);

    [RelayCommand(CanExecute = nameof(CanMovePageDown))]
    private void MovePageDown() => MovePage(1);

    private bool CanMovePageUp() => _work.Sibling(_page, -1) is not null;
    private bool CanMovePageDown() => _work.Sibling(_page, 1) is not null;

    private void MovePage(int offset)
    {
        _work.MovePage(_page, offset);
        Rebuild();
        Touch();
    }

    /// <summary>Ligne près de laquelle la page glissée se poserait, ou null si elle ne peut pas aller là.</summary>
    public PageItem? DropAnchor(PageItem dragged, PageItem over) =>
        _work.DropAnchor(dragged.Page, over.Page) is { } anchor ? Pages.FirstOrDefault(p => p.Page == anchor) : null;

    /// <summary>Dernière ligne occupée par une page et ses sous-pages : c'est sous elle qu'arrive une page posée après.</summary>
    public PageItem LastRowOf(PageItem item)
    {
        int i = Pages.IndexOf(item);
        while (i + 1 < Pages.Count && Pages[i + 1].Depth > item.Depth) i++;
        return Pages[i];
    }

    /// <summary>Glisser-déposer dans la liste : la page se place avant ou après la ligne visée.</summary>
    public void DropPage(PageItem dragged, PageItem anchor, bool after)
    {
        if (!_work.MovePageNear(dragged.Page, anchor.Page, after)) return;
        _page = dragged.Page;
        Rebuild();
        Touch();
    }

    [RelayCommand(CanExecute = nameof(CanMakeStartPage))]
    private void MakeStartPage()
    {
        _work.StartPage = _page.Id;
        Rebuild();
        Touch();
    }

    private bool CanMakeStartPage() => !IsStartPage;

    [RelayCommand(CanExecute = nameof(IsChildPage))]
    private void MakeRootPage()
    {
        _page.Parent = null;
        Rebuild();
        Touch();
    }

    // --- Touches ---

    partial void OnSelectedTileChanged(TileViewModel? oldValue, TileViewModel? newValue)
    {
        if (oldValue is not null) oldValue.IsSelected = false;
        if (newValue is not null) newValue.IsSelected = true;
    }

    /// <summary>Change le libellé d'une touche, et le nom de la sous-page qu'elle ouvre.</summary>
    public void RenameButton(ButtonDef button, string label)
    {
        if (_work.RenameButton(_page, button, label) is { } renamed) Pages.FirstOrDefault(p => p.Page == renamed)?.RefreshName();
    }

    /// <summary>Clic dans la bibliothèque : emplacement vide sélectionné, sinon le premier libre.</summary>
    /// <returns>False si la page est pleine.</returns>
    public bool AddToFreeSlot(LibraryItem item)
    {
        var tile = SelectedTile is { IsEmpty: true } ? SelectedTile : Tiles.FirstOrDefault(t => t.IsEmpty);
        if (tile is null) return false;
        Place(item, tile.Pos);
        return true;
    }

    /// <summary>Pose une touche neuve ; remplace celle qui s'y trouve.</summary>
    public void Place(LibraryItem item, int pos)
    {
        if (IsReserved(pos)) return;
        var button = new ButtonDef
        {
            Pos = pos, Id = ProfileEditing.NewId("t"), Label = item.Label, Icon = item.Icon, Action = item.Action,
        };
        if (item.IsFolder) button.Nav = _work.AddPage(item.Label, _page.Id).Id;
        _page.Buttons.RemoveAll(b => b.Pos == pos);
        _page.Buttons.Add(button);
        Rebuild(selectPos: pos);
        Touch();
    }

    public void MoveTile(int from, int to)
    {
        if (from == to || IsReserved(from) || IsReserved(to)) return;
        _page.MoveButton(from, to);
        Rebuild(selectPos: to);
        Touch();
    }

    [RelayCommand]
    private void RemoveButton()
    {
        if (SelectedTile?.Def is not { } button) return;
        _page.Buttons.Remove(button);
        Rebuild();
        Touch();
    }

    // La première case d'une sous-page est occupée par la touche retour
    private bool IsReserved(int pos) => IsChildPage && pos == 0;

    // --- Affichage ---

    private void Rebuild(int? selectPos = null)
    {
        int? selected = selectPos ?? SelectedTile?.Pos;

        _rebuilding = true;
        Pages.Clear();
        foreach (var (page, depth) in _work.PageTree()) Pages.Add(new PageItem(page, depth));
        NavTargets = Pages.Where(p => p.Page != _page).ToList();
        _rebuilding = false;
        RefreshPageLinks();

        SelectedTile = null;
        Tiles.Clear();
        StatCards.Clear();
        foreach (var id in _page.Stats ?? [])
        {
            var card = new StatCard(id, StatsBoard.NameOf(id));
            if (_stats.TryGetValue(id, out var item)) (card.Value, card.Style) = (item.Value, item.Style);
            StatCards.Add(card);
        }
        for (int pos = 0; pos < (_page.HasButtons ? Columns * _work.Rows : 0); pos++)
        {
            bool back = IsReserved(pos);
            Tiles.Add(new TileViewModel(this, pos, back ? null : _page.Buttons.FirstOrDefault(b => b.Pos == pos), back));
        }
        SelectedTile = Tiles.FirstOrDefault(t => t.Pos == selected && !t.IsBack);

        OnPropertyChanged(string.Empty);
        foreach (var command in new IRelayCommand[]
                 { RemovePageCommand, MovePageUpCommand, MovePageDownCommand, MakeStartPageCommand, MakeRootPageCommand })
            command.NotifyCanExecuteChanged();
    }

    /// <summary>Signale la page de démarrage et les sous-pages qu'aucune touche n'ouvre.</summary>
    private void RefreshPageLinks()
    {
        var linked = _work.Pages.SelectMany(p => p.Buttons).Select(b => b.Nav).ToHashSet();
        foreach (var item in Pages)
        {
            item.IsStart = item.Page.Id == _work.StartPage;
            item.IsUnreachable = item.IsChild && !linked.Contains(item.Page.Id);
        }
    }
}
