using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using EspDeck.Core.Profiles;
using EspDeck.Core.Timers;

namespace EspDeck.App;

/// <summary>Réglages du minuteur affiché dans OBS ; ils s'appliquent tout de suite.</summary>
public partial class TimerWindow : Window
{
    private static readonly TimeSpan Example = new(1, 5, 30);

    private bool _filling;

    private MainViewModel? ViewModel => DataContext as MainViewModel;

    public TimerWindow()
    {
        InitializeComponent();
        Opened += (_, _) => Fill(ViewModel?.Timer.Settings ?? new TimerSettings());
    }

    private void Fill(TimerSettings settings)
    {
        _filling = true;
        FormatBox.Text = settings.Format;
        EndTextBox.Text = settings.EndText;
        AutoStartBox.IsChecked = settings.AutoStart;
        _filling = false;
        ShowPreview(settings);
    }

    private TimerSettings Read() => new(
        string.IsNullOrWhiteSpace(FormatBox.Text) ? TimerSettings.DefaultFormat : FormatBox.Text,
        EndTextBox.Text ?? "", AutoStartBox.IsChecked == true);

    private void ShowPreview(TimerSettings settings) =>
        Preview.Text = $"Aperçu pour 1 h 5 min 30 s : {CountdownTimer.Format(Example, settings.Format)}";

    private void OnSettingsChanged(object? sender, RoutedEventArgs e)
    {
        if (_filling || ViewModel is null) return;
        var settings = Read();
        ShowPreview(settings);
        ViewModel.ApplyTimerSettings(settings);
    }

    private void OnPreset(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Content: string format }) FormatBox.Text = format;
    }

    private void OnAdd(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag } && int.TryParse(tag, out int minutes)) ViewModel?.RunTimer(TimerCommand.Add, minutes);
    }

    private void OnStartPause(object? sender, RoutedEventArgs e) => ViewModel?.RunTimer(TimerCommand.StartPause);

    private void OnReset(object? sender, RoutedEventArgs e) => ViewModel?.RunTimer(TimerCommand.Reset);

    private async void OnCopy(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is null || Clipboard is not { } clipboard) return;
        await clipboard.SetTextAsync(ViewModel.TimerFilePath);
        CopyButton.Content = "Copié";
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close();
}
