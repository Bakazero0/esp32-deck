using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using EspDeck.Core.Platform;

namespace EspDeck.App;

/// <summary>Réglages de la touche sélectionnée.</summary>
public partial class ButtonPanel : UserControl
{
    private const string CapturePrompt = "Appuyez sur le raccourci…";

    public static readonly IValueConverter ToBrush =
        new FuncValueConverter<string?, IBrush?>(c => c is null ? null : new SolidColorBrush(Color.Parse(c)));

    private static readonly FilePickerFileType Images =
        new("Images") { Patterns = ["*.png", "*.jpg", "*.jpeg", "*.webp", "*.bmp", "*.gif", "*.ico"], MimeTypes = ["image/*"] };

    private static readonly FilePickerFileType Programs = new("Programmes") { Patterns = ["*.exe", "*.bat", "*.cmd", "*.lnk"] };

    private MainViewModel? ViewModel => DataContext as MainViewModel;
    private TileViewModel? Tile => ViewModel?.Editor?.SelectedTile;

    public ButtonPanel()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => AppsButton.IsVisible = ViewModel?.Apps is not null;
        // En descendant, pour que Tab, Espace ou Entrée soient capturés aussi
        CaptureButton.AddHandler(KeyDownEvent, OnCaptureKeyDown, RoutingStrategies.Tunnel);
        CaptureButton.LostFocus += (_, _) => CaptureButton.IsChecked = false;
        CaptureButton.IsCheckedChanged += (_, _) => CaptureHint.Text = CapturePrompt;
    }

    private void OnCaptureKeyDown(object? sender, KeyEventArgs e)
    {
        if (CaptureButton.IsChecked != true || Tile is not { } tile) return;
        e.Handled = true;
        if (HotkeyCapture.IsModifier(e.Key))
        {
            CaptureHint.Text = HotkeyCapture.Prefix(e.KeyModifiers) + "…";
            return;
        }
        if (HotkeyCapture.ToText(e.Key, e.KeyModifiers) is not { } keys)
        {
            CaptureHint.Text = "Cette touche n'est pas prise en charge, essayez-en une autre.";
            return;
        }
        tile.Keys = keys;
        CaptureButton.IsChecked = false;
    }

    private void OnPickIcon(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: IconOption option }) Tile?.SetIcon(option.Ref);
        IconButton.Flyout?.Hide();
    }

    private void OnClearIcon(object? sender, RoutedEventArgs e)
    {
        Tile?.SetIcon(null);
        IconButton.Flyout?.Hide();
    }

    private void OnPickColor(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: string color }) Tile?.SetColor(color);
    }

    private async void OnImportIcon(object? sender, RoutedEventArgs e)
    {
        if (Tile is { } tile && await PickFileAsync("Choisir une image", Images) is { } path) ViewModel?.ImportIcon(tile, path);
    }

    private async void OnPickApp(object? sender, RoutedEventArgs e)
    {
        if (Tile is not { } tile || ViewModel is not { Apps: { } catalog } vm || TopLevel.GetTopLevel(this) is not Window owner) return;
        if (await new AppPicker(catalog).ShowDialog<InstalledApp?>(owner) is { } app) await vm.UseAppAsync(tile, app);
    }

    private async void OnBrowseProgram(object? sender, RoutedEventArgs e)
    {
        if (Tile is { } tile && await PickFileAsync("Choisir un programme", Programs, FilePickerFileTypes.All) is { } path)
            tile.SetProgram(path);
    }

    private void OnOpenNavTarget(object? sender, RoutedEventArgs e)
    {
        if (Tile is { NavTarget: { } page } tile) tile.Editor.ShowPage(page.Page);
    }

    private void OnTest(object? sender, RoutedEventArgs e) => ViewModel?.TestButtonCommand.Execute(null);

    private async Task<string?> PickFileAsync(string title, params FilePickerFileType[] types)
    {
        if (TopLevel.GetTopLevel(this) is not { } top) return null;
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = title, FileTypeFilter = types });
        return files.Count == 0 ? null : files[0].TryGetLocalPath();
    }
}
