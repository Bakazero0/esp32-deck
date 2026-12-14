using Avalonia.Controls;
using Avalonia.Interactivity;
using EspDeck.Core.Obs;

namespace EspDeck.App;

/// <summary>Réglages de la connexion à OBS.</summary>
public partial class ObsWindow : Window
{
    private MainViewModel? ViewModel => DataContext as MainViewModel;

    public ObsWindow()
    {
        InitializeComponent();
        Opened += (_, _) => Fill(ViewModel?.ObsSettings ?? new ObsSettings());
    }

    private void Fill(ObsSettings settings)
    {
        Host.Text = settings.Host;
        Port.Value = settings.Port;
        Password.Text = settings.Password;
        Enabled.IsChecked = settings.Enabled;
    }

    private void OnImport(object? sender, RoutedEventArgs e)
    {
        if (ObsLocalConfig.Read() is not { } config)
        {
            ImportInfo.Text = "Réglages d'OBS introuvables : ouvrez une fois la fenêtre « Paramètres du serveur WebSocket » dans OBS.";
            return;
        }
        Fill(new ObsSettings { Enabled = true, Port = config.Port, Password = config.Password });
        Apply();
        ImportInfo.Text = config.ServerEnabled
            ? "Réglages repris."
            : "Réglages repris, mais le serveur est désactivé dans OBS : faites l'étape 1, la connexion se fera toute seule.";
    }

    private void OnApply(object? sender, RoutedEventArgs e) => Apply();

    private void Apply() => ViewModel?.ApplyObsSettings(new ObsSettings
    {
        Enabled = Enabled.IsChecked == true,
        Host = string.IsNullOrWhiteSpace(Host.Text) ? "127.0.0.1" : Host.Text.Trim(),
        Port = (int)(Port.Value ?? 4455),
        Password = Password.Text ?? "",
    });

    private void OnClose(object? sender, RoutedEventArgs e) => Close();
}
