using System.Globalization;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using EspDeck.Core.Platform;

namespace EspDeck.App;

public sealed partial class AppItem(InstalledApp app) : ObservableObject
{
    public InstalledApp App => app;
    [ObservableProperty] private Bitmap? _image;
}

/// <summary>Liste des applications installées ; renvoie celle choisie, ou null.</summary>
public partial class AppPicker : Window
{
    private readonly IAppCatalog? _catalog;
    private readonly CancellationTokenSource _closed = new();
    private IReadOnlyList<AppItem> _items = [];
    private volatile IReadOnlyList<AppItem> _found = [];

    public AppPicker() => InitializeComponent(); // pour le concepteur XAML

    public AppPicker(IAppCatalog catalog) : this()
    {
        _catalog = catalog;
        Search.TextChanged += (_, _) => Filter();
        // Les flèches parcourent la liste sans quitter la recherche
        Search.AddHandler(KeyDownEvent, OnSearchKeyDown, RoutingStrategies.Tunnel);
        Opened += async (_, _) => await LoadAsync();
        Closed += (_, _) => _closed.Cancel();
    }

    private async Task LoadAsync()
    {
        Search.Focus();
        try
        {
            _items = (await _catalog!.ListAsync()).Select(a => new AppItem(a)).ToList();
            Filter();
            var byApp = _items.ToDictionary(i => i.App);
            await _catalog.LoadIconsAsync(VisibleFirst(), 48, (app, bitmap) =>
            {
                if (bitmap is null) return;
                using (bitmap)
                {
                    var image = IconImages.ToImage(bitmap);
                    Dispatcher.UIThread.Post(() => byApp[app].Image = image);
                }
            }, _closed.Token);
        }
        catch (Exception e)
        {
            Info.Text = $"Liste indisponible : {e.Message}";
        }
    }

    /// <summary>Ordre de chargement des icônes (hors du thread d'interface) : d'abord les résultats de la recherche en cours.</summary>
    private IEnumerable<InstalledApp> VisibleFirst()
    {
        var done = new HashSet<AppItem>();
        while ((_found.FirstOrDefault(i => !done.Contains(i)) ?? _items.FirstOrDefault(i => !done.Contains(i))) is { } next)
        {
            done.Add(next);
            yield return next.App;
        }
    }

    private void Filter()
    {
        var text = Search.Text?.Trim() ?? "";
        var compare = CultureInfo.CurrentCulture.CompareInfo;
        var found = _items.Where(i => compare.IndexOf(i.App.Name, text,
            CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0).ToList();
        List.ItemsSource = _found = found;
        if (text.Length > 0) List.SelectedIndex = found.Count > 0 ? 0 : -1;
        Info.Text = found.Count switch
        {
            0 => "Aucune application trouvée",
            1 => "1 application",
            _ => $"{found.Count} applications",
        };
    }

    private void OnSearchKeyDown(object? sender, KeyEventArgs e)
    {
        int step = e.Key switch { Key.Down => 1, Key.Up => -1, _ => 0 };
        if (step == 0 || List.ItemCount == 0) return;
        List.SelectedIndex = Math.Clamp(List.SelectedIndex + step, 0, List.ItemCount - 1);
        e.Handled = true;
    }

    private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e) => Choose.IsEnabled = List.SelectedItem is not null;

    private void OnDoubleTapped(object? sender, TappedEventArgs e) => OnChoose(sender, e);

    private void OnChoose(object? sender, RoutedEventArgs e)
    {
        if (List.SelectedItem is AppItem item) Close(item.App);
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(null);
}
