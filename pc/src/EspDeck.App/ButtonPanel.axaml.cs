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
    public static readonly IValueConverter ToBrush =
        new FuncValueConverter<string?, IBrush?>(c => c is null ? null : new SolidColorBrush(Color.Parse(c)));

    private static readonly FilePickerFileType Images =
        new("Images") { Patterns = ["*.png", "*.jpg", "*.jpeg", "*.webp", "*.bmp", "*.gif", "*.ico"], MimeTypes = ["image/*"] };

    private MainViewModel? ViewModel => DataContext as MainViewModel;
    private TileViewModel? Tile => ViewModel?.Editor?.SelectedTile;

    public ButtonPanel() => InitializeComponent();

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

    private void OnTest(object? sender, RoutedEventArgs e) => ViewModel?.TestButtonCommand.Execute(null);

    private void OnTestLong(object? sender, RoutedEventArgs e) => ViewModel?.TestLongPressCommand.Execute(null);

    private async Task<string?> PickFileAsync(string title, params FilePickerFileType[] types)
    {
        if (TopLevel.GetTopLevel(this) is not { } top) return null;
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = title, FileTypeFilter = types });
        return files.Count == 0 ? null : files[0].TryGetLocalPath();
    }
}
