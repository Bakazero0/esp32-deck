using Avalonia.Controls;
using Avalonia.Interactivity;
using EspDeck.Core.Platform;

namespace EspDeck.App;

/// <summary>Programmes qui affichent la page en cours sur l'appareil quand on passe sur eux.</summary>
public partial class AutoPageWindow : Window
{
    private EditorViewModel? Editor => DataContext as EditorViewModel;

    public AutoPageWindow()
    {
        InitializeComponent();
        Opened += (_, _) =>
        {
            if (Editor is not { } editor) return;
            Intro.Text = $"Quand l'un de ces programmes passe au premier plan, l'appareil affiche la page « {editor.PageName} ». " +
                         "En le quittant, il revient à la page d'avant.";
            Unsupported.IsVisible = editor.ListRunningApps is null;
            editor.RefreshRunningApps();
        };
    }

    private void OnDropDownOpened(object? sender, EventArgs e) => Editor?.RefreshRunningApps();

    private void OnAppChosen(object? sender, SelectionChangedEventArgs e)
    {
        if (Editor is not { } editor || AppBox.SelectedItem is not RunningApp app) return;
        var other = editor.OtherPageOf(app.Name);
        editor.AddPageApp(app);
        Notice.Text = other is null ? "" : $"« {app.Title} » ouvrait la page « {other} » : il ouvre maintenant celle-ci.";
        Notice.IsVisible = other is not null;
        AppBox.SelectedItem = null;
    }

    private void OnRemove(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string name }) Editor?.RemovePageApp(name);
        Notice.IsVisible = false;
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close();
}
