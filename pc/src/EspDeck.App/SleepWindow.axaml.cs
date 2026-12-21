using Avalonia.Controls;
using Avalonia.Interactivity;
using EspDeck.Core.Platform;

namespace EspDeck.App;

/// <summary>Réglages de la mise en veille de l'écran de l'appareil ; ils s'appliquent tout de suite.</summary>
public partial class SleepWindow : Window
{
    private bool _filling;

    private MainViewModel? ViewModel => DataContext as MainViewModel;

    public SleepWindow()
    {
        InitializeComponent();
        IdleBox.ItemsSource = SleepSettings.IdleChoices.Select(m => m == 0 ? "Jamais" : $"{m} min").ToList();
        Opened += (_, _) =>
        {
            Unsupported.IsVisible = ViewModel?.IsSleepSupported == false;
            Fill(ViewModel?.SleepSettings ?? new SleepSettings());
        };
    }

    private void Fill(SleepSettings settings)
    {
        _filling = true;
        OnLockBox.IsChecked = settings.OnLock;
        int index = Array.IndexOf(SleepSettings.IdleChoices, settings.IdleMinutes);
        if (index < 0)
        {
            // Valeur écrite à la main dans les réglages : on la garde dans la liste
            IdleBox.ItemsSource = SleepSettings.IdleChoices.Append(settings.IdleMinutes)
                .Select(m => m == 0 ? "Jamais" : $"{m} min").ToList();
            index = SleepSettings.IdleChoices.Length;
        }
        IdleBox.SelectedIndex = index;
        OffBox.IsChecked = settings.Mode == SleepMode.Off;
        DimBox.IsChecked = settings.Mode == SleepMode.Dim;
        ClockBox.IsChecked = settings.Mode == SleepMode.Clock;
        _filling = false;
    }

    private SleepSettings Read()
    {
        int index = Math.Max(IdleBox.SelectedIndex, 0);
        int minutes = index < SleepSettings.IdleChoices.Length ? SleepSettings.IdleChoices[index]
            : ViewModel?.SleepSettings.IdleMinutes ?? 0;
        var mode = DimBox.IsChecked == true ? SleepMode.Dim : ClockBox.IsChecked == true ? SleepMode.Clock : SleepMode.Off;
        return new SleepSettings(OnLockBox.IsChecked == true, minutes, mode);
    }

    private void OnSettingsChanged(object? sender, RoutedEventArgs e)
    {
        if (_filling || ViewModel is null) return;
        ViewModel.ApplySleepSettings(Read());
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close();
}
