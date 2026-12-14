using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace EspDeck.App;

/// <summary>Installation du firmware sur une nouvelle carte, ou retour à une sauvegarde.</summary>
public partial class InstallWindow : Window
{
    private static readonly FilePickerFileType Images = new("Sauvegarde de la carte") { Patterns = ["*.bin"] };

    private InstallViewModel? ViewModel => DataContext as InstallViewModel;

    public InstallWindow()
    {
        InitializeComponent();
        Opened += (_, _) => ViewModel?.RefreshPorts();
    }

    // Pas de fermeture en pleine opération : la carte resterait à moitié écrite
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (ViewModel?.IsRunning == true) e.Cancel = true;
    }

    private void OnRefresh(object? sender, RoutedEventArgs e) => ViewModel?.RefreshPorts();
    private void OnCancel(object? sender, RoutedEventArgs e) => ViewModel?.Cancel();
    private void OnClose(object? sender, RoutedEventArgs e) => Close();

    private async void OnChooseFile(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Sauvegarde à remettre sur la carte", FileTypeFilter = [Images] });
        if (files.Count > 0 && ViewModel is { } vm) vm.RestoreFile = files[0].TryGetLocalPath();
    }

    private async void OnStart(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm) return;
        string? backup = null;
        if (vm.BackupFirst)
        {
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Où enregistrer la sauvegarde de la carte ?",
                SuggestedFileName = $"carte-sauvegarde-{DateTime.Now:yyyy-MM-dd-HHmm}.bin",
                DefaultExtension = "bin", FileTypeChoices = [Images],
            });
            backup = file?.TryGetLocalPath();
            if (backup is null) return; // choix du fichier annulé : on ne continue pas sans sauvegarde
            if (!vm.InstallDeck && string.Equals(backup, vm.RestoreFile, StringComparison.OrdinalIgnoreCase))
            {
                await MessageDialog.ShowAsync(this, "Même fichier", "La nouvelle sauvegarde remplacerait celle à remettre sur la carte. Choisissez un autre nom.", "OK");
                return;
            }
        }
        await vm.RunAsync(backup);
    }
}
