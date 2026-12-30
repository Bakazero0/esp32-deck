using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using EspDeck.Core.Profiles;

namespace EspDeck.App;

public partial class MainWindow : Window
{
    private const double DragThreshold = 6;

    // Objet transporté : LibraryItem (bibliothèque) ou TileViewModel (touche déplacée)
    internal static readonly DataFormat<object> DragFormat = DataFormat.CreateInProcessFormat<object>("espdeck-item");

    private PointerPressedEventArgs? _pressed;
    private Point _pressedAt;
    private Control? _dropTarget;

    private MainViewModel? ViewModel => DataContext as MainViewModel;
    private EditorViewModel? Editor => ViewModel?.Editor;

    public MainWindow()
    {
        InitializeComponent();
        DragDrop.AddDragOverHandler(TileGrid, OnDragOver);
        DragDrop.AddDragLeaveHandler(TileGrid, (_, _) => SetDropTarget(null));
        DragDrop.AddDropHandler(TileGrid, OnDrop);
        DragDrop.AddDragOverHandler(PageList, OnPageDragOver);
        DragDrop.AddDragLeaveHandler(PageList, (_, _) => SetPageDropLine(null, false));
        DragDrop.AddDropHandler(PageList, OnPageDrop);
    }

    // La croix réduit dans la zone de notification ; on quitte par le menu de l'icône
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (e.CloseReason != WindowCloseReason.WindowClosing) return;
        e.Cancel = true;
        Hide();
    }

    // --- Glisser-déposer ---

    private void OnDragSourcePressed(object? sender, PointerPressedEventArgs e)
    {
        _pressed = e.GetCurrentPoint(this).Properties.IsLeftButtonPressed ? e : null;
        _pressedAt = e.GetPosition(this);
    }

    private async void OnDragSourceMoved(object? sender, PointerEventArgs e)
    {
        if (_pressed is not { } pressed || sender is not Control { DataContext: { } item }) return;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            _pressed = null;
            return;
        }
        var move = e.GetPosition(this) - _pressedAt;
        if (Math.Abs(move.X) < DragThreshold && Math.Abs(move.Y) < DragThreshold) return;
        _pressed = null;
        if (item is TileViewModel { HasButton: false }) return;

        var data = new DataTransfer();
        data.Add(DataTransferItem.Create(DragFormat, item));
        await DragDrop.DoDragDropAsync(pressed, data, DragDropEffects.Copy | DragDropEffects.Move);
        SetDropTarget(null);
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        var item = e.DataTransfer.TryGetValue(DragFormat);
        var target = item is LibraryItem or TileViewModel ? TileAt(e.Source) : null;
        e.DragEffects = target is null ? DragDropEffects.None
            : item is TileViewModel ? DragDropEffects.Move : DragDropEffects.Copy;
        SetDropTarget(target);
        e.Handled = true;
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
        var target = TileAt(e.Source)?.DataContext as TileViewModel;
        SetDropTarget(null);
        e.Handled = true;
        if (target is null || Editor is not { } editor) return;
        switch (e.DataTransfer.TryGetValue(DragFormat))
        {
            case LibraryItem item:
                editor.Place(item, target.Pos);
                break;
            case TileViewModel tile:
                editor.MoveTile(tile.Pos, target.Pos);
                break;
        }
    }

    /// <summary>Touche sous le pointeur, sauf la touche retour qui ne bouge pas.</summary>
    private static Control? TileAt(object? source)
    {
        for (var c = source as StyledElement; c is not null; c = c.Parent)
            if (c is Border { DataContext: TileViewModel { IsBack: false } } border && border.Classes.Contains("tile"))
                return border;
        return null;
    }

    private void SetDropTarget(Control? target)
    {
        if (_dropTarget == target) return;
        _dropTarget?.Classes.Remove("drop");
        _dropTarget = target;
        target?.Classes.Add("drop");
    }

    // --- Ordre des pages ---

    private ListBoxItem? _pageDropLine;

    /// <summary>Où poser la page glissée : la ligne de même niveau visée, et avant ou après elle.</summary>
    private (PageItem Anchor, bool After)? PageDropAt(DragEventArgs e)
    {
        if (Editor is not { } editor || e.DataTransfer.TryGetValue(DragFormat) is not PageItem dragged) return null;
        for (var c = e.Source as StyledElement; c is not null; c = c.Parent)
        {
            if (c is not ListBoxItem { DataContext: PageItem over } row) continue;
            if (editor.DropAnchor(dragged, over) is not { } anchor) return null;
            // Sur une sous-page d'une page sœur, on se pose après cette page sœur
            bool after = anchor != over || e.GetPosition(row).Y > row.Bounds.Height / 2;
            return (anchor, after);
        }
        return null;
    }

    private void OnPageDragOver(object? sender, DragEventArgs e)
    {
        var drop = PageDropAt(e);
        e.DragEffects = drop is null ? DragDropEffects.None : DragDropEffects.Move;
        if (drop is { } d && Editor is { } editor)
            SetPageDropLine(PageList.ContainerFromItem(d.After ? editor.LastRowOf(d.Anchor) : d.Anchor) as ListBoxItem, d.After);
        else SetPageDropLine(null, false);
        e.Handled = true;
    }

    private void OnPageDrop(object? sender, DragEventArgs e)
    {
        var drop = PageDropAt(e);
        SetPageDropLine(null, false);
        e.Handled = true;
        if (drop is { } d && e.DataTransfer.TryGetValue(DragFormat) is PageItem dragged) Editor?.DropPage(dragged, d.Anchor, d.After);
    }

    private void SetPageDropLine(ListBoxItem? row, bool after)
    {
        _pageDropLine?.Classes.Remove("dropBefore");
        _pageDropLine?.Classes.Remove("dropAfter");
        _pageDropLine = row;
        row?.Classes.Add(after ? "dropAfter" : "dropBefore");
    }

    // --- Touches ---

    private void OnLibraryItemReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_pressed is null) return; // c'était un glisser-déposer
        _pressed = null;
        if (sender is Control { DataContext: LibraryItem item } && Editor?.AddToFreeSlot(item) == false)
            ViewModel?.AddLog("Page pleine : glissez l'action sur une touche pour la remplacer");
    }

    private void OnTilePressed(object? sender, PointerPressedEventArgs e)
    {
        OnDragSourcePressed(sender, e);
        if (sender is not Control { DataContext: TileViewModel tile } control) return;
        control.Focus();
        if (tile.IsBack) tile.Editor.ShowParentPage();
        else tile.Editor.SelectedTile = tile;
    }

    private void OnTileDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (sender is Control { DataContext: TileViewModel { IsFolder: true, Def: { } def } tile }) tile.Editor.ShowPage(def.Nav);
    }

    private void OnTileKeyDown(object? sender, KeyEventArgs e)
    {
        if (sender is not Control { DataContext: TileViewModel tile }) return;
        switch (e.Key)
        {
            case Key.Delete when tile.HasButton:
                tile.Editor.SelectedTile = tile;
                tile.Editor.RemoveButtonCommand.Execute(null);
                break;
            case Key.Enter or Key.Space when tile.IsBack:
                tile.Editor.ShowParentPage();
                break;
            case Key.Enter or Key.Space:
                tile.Editor.SelectedTile = tile;
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    // --- Pages et profil ---

    private void OnObsSettings(object? sender, RoutedEventArgs e) => new ObsWindow { DataContext = ViewModel }.ShowDialog(this);

    private void OnInstall(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm) new InstallWindow { DataContext = vm.Installer }.ShowDialog(this);
    }

    private void OnDiagnostic(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm) new DiagnosticWindow { DataContext = vm.CreateDiagnostic() }.ShowDialog(this);
    }

    private void OnFeedback(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm) new FeedbackWindow { DataContext = vm.CreateFeedback() }.ShowDialog(this);
    }

    private void OnTwitchSettings(object? sender, RoutedEventArgs e) => new TwitchWindow { DataContext = ViewModel }.ShowDialog(this);

    private void OnAutoPage(object? sender, RoutedEventArgs e)
    {
        if (Editor is { } editor) new AutoPageWindow { DataContext = editor }.ShowDialog(this);
    }

    private void OnSleepSettings(object? sender, RoutedEventArgs e) => new SleepWindow { DataContext = ViewModel }.ShowDialog(this);

    private void OnTimerSettings(object? sender, RoutedEventArgs e) => new TimerWindow { DataContext = ViewModel }.ShowDialog(this);

    private void OnAddStatsPage(object? sender, RoutedEventArgs e) => Editor?.AddStatsPageCommand.Execute(null);

    private void OnAddWebPage(object? sender, RoutedEventArgs e) => Editor?.AddWebPageCommand.Execute(null);

    /// <summary>Fenêtre d'Edge sur la page, le temps de s'y connecter : les pages de l'appareil attendent.</summary>
    private async void OnWebLogin(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm || Editor?.WebAddress is not { } url) return;
        var done = new TaskCompletionSource();
        var login = vm.WebLoginAsync(url, done.Task);
        await MessageDialog.ShowAsync(this, "Se connecter au site",
            "Une fenêtre de Microsoft Edge s'ouvre sur la page. Connectez-vous au site, ou acceptez ses cookies, puis cliquez sur « Terminé » : " +
            "la fenêtre se fermera et la page reviendra sur l'appareil, connectée.", "Terminé");
        done.TrySetResult();
        await login;
    }

    private void OnAddPage(object? sender, RoutedEventArgs e)
    {
        Editor?.AddPageCommand.Execute(null);
        PageTitle.Focus();
        PageTitle.SelectAll();
    }

    private async void OnRemovePage(object? sender, RoutedEventArgs e)
    {
        if (Editor is not { } editor) return;
        if (!editor.RemovePageCommand.CanExecute(null))
        {
            ViewModel?.AddLog("Il faut garder au moins une page");
            return;
        }
        if (editor.ButtonCount > 0)
        {
            int answer = await MessageDialog.ShowAsync(this, "Supprimer la page",
                $"Supprimer la page « {editor.PageName} » et ses touches ({editor.ButtonCount}) ?", "Supprimer", "Annuler");
            if (answer != 0) return;
        }
        editor.RemovePageCommand.Execute(null);
    }

    private async void OnRevert(object? sender, RoutedEventArgs e)
    {
        if (await ConfirmLosingChanges()) Editor?.Revert();
    }

    private async void OnReloadProfile(object? sender, RoutedEventArgs e)
    {
        if (Editor?.IsDirty != true || await ConfirmLosingChanges()) ViewModel?.ReloadProfileCommand.Execute(null);
    }

    private static readonly FilePickerFileType ProfileFiles = new("Profil ESP32 Deck") { Patterns = ["*" + ProfilePackage.Extension] };

    private async void OnExportProfile(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { Editor: { } editor } vm) return;
        var name = string.Concat(editor.ProfileName.Split(Path.GetInvalidFileNameChars())).Trim();
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Exporter le profil",
            SuggestedFileName = (name.Length > 0 ? name : "profil") + ProfilePackage.Extension,
            DefaultExtension = ProfilePackage.Extension.TrimStart('.'), FileTypeChoices = [ProfileFiles],
        });
        if (file?.TryGetLocalPath() is { } path) vm.ExportProfile(path);
    }

    private async void OnImportProfile(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm) return;
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Importer un profil", FileTypeFilter = [ProfileFiles] });
        if (files.Count == 0 || files[0].TryGetLocalPath() is not { } path) return;
        if (await MessageDialog.ShowAsync(this, "Importer un profil",
                "Remplacer le profil actuel par celui de ce fichier ? L'ancien profil est gardé dans le dossier du profil."
                + (vm.Editor?.IsDirty == true ? " Les modifications non enregistrées seront perdues." : ""),
                "Remplacer", "Annuler") != 0) return;

        if (vm.ImportProfile(path) is not { } missing)
        {
            await MessageDialog.ShowAsync(this, "Importer un profil", vm.LastLog ?? "Import impossible", "OK");
            return;
        }
        if (missing.Count > 0)
            await MessageDialog.ShowAsync(this, "Programmes à revoir",
                "Ces touches lancent un programme qui n'est pas installé au même endroit sur cet ordinateur : "
                + string.Join(", ", missing.Select(m => $"« {m} »")) + ". Choisissez de nouveau le programme pour chacune.", "OK");
    }

    private async Task<bool> ConfirmLosingChanges() =>
        await MessageDialog.ShowAsync(this, "Annuler les modifications",
            "Revenir au dernier profil enregistré ? Les modifications en cours seront perdues.",
            "Abandonner les modifications", "Continuer l'édition") == 0;
}
