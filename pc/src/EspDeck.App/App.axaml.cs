using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using Avalonia.Threading;

namespace EspDeck.App;

public partial class App : Application
{
    private IClassicDesktopStyleApplicationLifetime? _desktop;
    private MainViewModel? _viewModel;
    private MainWindow? _window;
    private bool _quitting;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            _desktop = desktop;
            _viewModel = new MainViewModel();
            _window = new MainWindow { DataContext = _viewModel };
            desktop.MainWindow = _window;
            // Hors du thread d'interface : l'arrêt attend la fin de la boucle de connexion
            desktop.Exit += (_, _) => Task.Run(async () => await _viewModel.DisposeAsync()).Wait(TimeSpan.FromSeconds(3));

            CreateTrayIcon(_viewModel);
            Program.Instance?.Listen(() => Dispatcher.UIThread.Post(ShowWindow));
            _viewModel.Start();
        }
        base.OnFrameworkInitializationCompleted();
    }

    // Zone de notification : la fenêtre s'y réduit à la fermeture et le deck continue de fonctionner
    private void CreateTrayIcon(MainViewModel viewModel)
    {
        var online = LoadIcon("icon.ico");
        var offline = LoadIcon("icon-off.ico");

        var status = new NativeMenuItem { IsEnabled = false };
        var open = new NativeMenuItem("Ouvrir ESP32 Deck");
        open.Click += (_, _) => ShowWindow();
        var quit = new NativeMenuItem("Quitter");
        quit.Click += async (_, _) => await QuitAsync();

        var tray = new TrayIcon { Menu = new NativeMenu { status, new NativeMenuItemSeparator(), open, quit } };
        tray.Clicked += (_, _) => ShowWindow();

        void Refresh()
        {
            tray.Icon = viewModel.IsConnected ? online : offline;
            tray.ToolTipText = $"ESP32 Deck · {viewModel.StatusText}";
            status.Header = viewModel.StatusText;
        }
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(MainViewModel.IsConnected) or nameof(MainViewModel.StatusText)) Refresh();
        };
        Refresh();
        TrayIcon.SetIcons(this, [tray]);
    }

    private static WindowIcon LoadIcon(string name)
    {
        using var stream = AssetLoader.Open(new Uri($"avares://EspDeck/Assets/{name}"));
        return new WindowIcon(stream);
    }

    private void ShowWindow()
    {
        if (_window is null) return;
        _window.Show();
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate();
    }

    private async Task QuitAsync()
    {
        if (_quitting) return;
        _quitting = true;
        try
        {
            if (_viewModel?.Editor?.IsDirty == true)
            {
                ShowWindow();
                int answer = await MessageDialog.ShowAsync(_window!, "Modifications non enregistrées",
                    "Le profil a été modifié. L'enregistrer avant de quitter ?",
                    "Enregistrer et quitter", "Quitter sans enregistrer", "Annuler");
                if (answer is not (0 or 1)) return;
                if (answer == 0 && !_viewModel.TryCommit()) return;
            }
            _desktop?.Shutdown();
        }
        finally
        {
            _quitting = false;
        }
    }
}
