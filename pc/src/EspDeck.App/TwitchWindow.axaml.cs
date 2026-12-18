using System.ComponentModel;
using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Interactivity;
using EspDeck.Core.Twitch;

namespace EspDeck.App;

/// <summary>Liaison avec la chaîne Twitch, par un code à valider dans le navigateur.</summary>
public partial class TwitchWindow : Window
{
    public const string Permissions =
        "ESP32 Deck pourra lire vos followers et vos abonnés, et faire seulement ce que vos touches lui demandent : " +
        "marqueur, clip, message dans le chat, pub, titre et catégorie. Il ne voit jamais votre mot de passe.";

    private MainViewModel? _viewModel;
    private string? _openedCode;

    public TwitchWindow()
    {
        InitializeComponent();
        Opened += (_, _) =>
        {
            _viewModel = DataContext as MainViewModel;
            if (_viewModel is null) return;
            _viewModel.PropertyChanged += OnChanged;
            Show(_viewModel.TwitchState);
        };
        Closed += (_, _) =>
        {
            if (_viewModel is null) return;
            _viewModel.PropertyChanged -= OnChanged;
            // Fenêtre fermée pendant la saisie du code : on n'attend plus
            if (_viewModel.TwitchState.Status == TwitchStatus.Linking) _viewModel.CancelTwitchLink();
        };
    }

    private void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.TwitchState) && _viewModel is not null) Show(_viewModel.TwitchState);
    }

    private void Show(TwitchState state)
    {
        Unavailable.IsVisible = state.Status == TwitchStatus.Unavailable;
        NotLinked.IsVisible = state.Status == TwitchStatus.NotLinked;
        Linking.IsVisible = state.Status == TwitchStatus.Linking;
        Linked.IsVisible = state.Status is TwitchStatus.Linked or TwitchStatus.Connecting or TwitchStatus.Offline;
        Error.Text = state.Error;
        Error.IsVisible = state.Error is not null;
        Relink.IsVisible = state.NeedsRelink && state.Status == TwitchStatus.Linked;
        LinkedText.Text = state.Login is null ? "Chaîne reliée." : $"Chaîne reliée : {state.Login}.";
        Code.Text = state.Code?.UserCode;

        // Une seule ouverture du navigateur par code
        if (state.Code is { } code && code.UserCode != _openedCode)
        {
            _openedCode = code.UserCode;
            Open(code.VerificationUri);
        }
    }

    private void OnLink(object? sender, RoutedEventArgs e) => _viewModel?.LinkTwitch();

    private void OnCancelLink(object? sender, RoutedEventArgs e) => _viewModel?.CancelTwitchLink();

    private void OnOpenPage(object? sender, RoutedEventArgs e)
    {
        if (_viewModel?.TwitchState.Code is { } code) Open(code.VerificationUri);
    }

    private void OnUnlink(object? sender, RoutedEventArgs e) => _viewModel?.UnlinkTwitch();

    private static void Open(string url)
    {
        if (!url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return;
        try
        {
            Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true })?.Dispose();
        }
        catch (Win32Exception)
        {
            // pas de navigateur : le code reste affiché
        }
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close();
}
